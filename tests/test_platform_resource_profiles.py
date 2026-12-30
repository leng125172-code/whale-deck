"""Actual FD/private settings, immutable Git declarations and installer boundaries."""
import contextlib
import io
import sys
import copy
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('unified_resources', ROOT / 'deploy/install/resource-plan.py')
M = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(M)


class ResourcePlanTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='wd-resource-plan-')
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.database = self.root / 'repositories/database-platform'
        self.source = self.root / 'repositories/whale-deck'
        self.host, self.storage, self.cache, self.metadata = M.tools()

    def plan(self, profile=None, **options):
        return M.plan(self.database, self.source, profile, environment={}, **options)

    def hardware(self, processors):
        return dict(architecture='amd64', logicalProcessors=processors, cpuFlags={'avx'},
                    memoryTotalBytes=4*self.host.GIB, memoryAvailableBytes=self.host.GIB)

    def test_host_preview_matches_fresh_profiles_without_private_settings_or_exports(self):
        facts = self.hardware(8)
        with patch.dict(os.environ, {'MSSQL_CPU_LIMIT':'invalid', 'DOCKER_HOST':'tcp://invalid'}):
            report = M.fresh_host_report(self.host, self.metadata['profiles'], facts)
        for name, summary in report['profiles'].items():
            actual = self.host.check(facts, self.plan(name)['resources'])
            self.assertTrue(summary['cpuFits'])
            self.assertTrue(summary['memoryCeilingsExceedPhysical'])
            for key in ('largestConfiguredCpuLimit', 'configuredMemoryCeilingsBytes'):
                self.assertEqual(summary[key], actual[key])
        self.assertEqual(set(report['profiles']), {'compact', 'legacy'})
        for key in ('wholePlatformInstallationProven', 'dockerChecked', 'storageChecked', 'minimumMemoryEstablished'):
            self.assertFalse(report[key])

    def test_release_target_matches_package_metadata(self):
        for distro, version in [('ubuntu', '26.04'), ('debian', '13')]:
            raw = f"ID='{distro}'\nVERSION_ID=\"{version}\"\nNAME=ignored\n"
            with patch.object(Path, 'read_text', return_value=raw), patch.object(subprocess, 'run') as run:
                run.return_value.stdout = b'amd64\n'
                self.assertEqual(M.release_target('amd64'),
                                 dict(distribution=distro, version=version, architecture='amd64'))
                run.assert_called_once_with(['/usr/bin/dpkg', '--print-architecture'], check=True,
                                            capture_output=True, timeout=5, env={'LC_ALL': 'C'})

    def test_invalid_platform_stops_before_dpkg(self):
        for raw in ['ID=fedora\nVERSION_ID=43', 'ID=ubuntu', 'ID=debian\nVERSION_ID=13-beta',
                    'ID=ubuntu\nID=debian\nVERSION_ID=13', 'ID=ubuntu\nVERSION_ID=$(echo 26.04)',
                    'ID=ubuntu\nVERSION_ID=26.04\nVERSION_ID=24.04']:
            with patch.object(Path, 'read_text', return_value=raw), patch.object(subprocess, 'run') as run:
                with self.assertRaises(M.Rejected):
                    M.release_target('amd64')
                run.assert_not_called()

    def test_package_architecture_must_match_even_on_amd64_kernel(self):
        with patch.object(Path, 'read_text', return_value='ID=debian\nVERSION_ID=13'), \
                patch.object(subprocess, 'run') as run:
            run.return_value.stdout = b'i386\n'
            with self.assertRaisesRegex(M.Rejected, 'HOST_PACKAGE_ARCH_MISMATCH'):
                M.release_target('amd64')
            for failure in (FileNotFoundError(), subprocess.TimeoutExpired('dpkg', 5)):
                run.side_effect = failure
                with self.assertRaisesRegex(M.Rejected, 'HOST_PACKAGE_ARCH_UNAVAILABLE'):
                    M.release_target('amd64')

    def test_check_host_exits_unsuitable_only_if_neither_profile_fits(self):
        target = dict(distribution='ubuntu', version='26.04', architecture='amd64')
        for processors in (1, 2, 7, 8):
            output = io.StringIO()
            with self.subTest(processors=processors), patch.object(sys, 'argv', ['resource-plan.py', 'check-host']), \
                    patch.object(M, 'tools', return_value=(self.host, self.storage, self.cache, self.metadata)), \
                    patch.object(self.host, 'observe', return_value=self.hardware(processors)), \
                    patch.object(M, 'release_target', return_value=target), \
                    patch.object(self.host, 'docker_facts', side_effect=AssertionError), \
                    patch.object(M, 'read', side_effect=AssertionError), contextlib.redirect_stdout(output):
                if processors == 1:
                    with self.assertRaises(SystemExit) as stopped:
                        M.main()
                    self.assertEqual(stopped.exception.code, 1)
                else:
                    M.main()
                report = json.loads(output.getvalue())
                self.assertEqual(report['releaseTarget'], target)
                self.assertIn(report['defaultStorage']['status'], ('fits', 'insufficient', 'unknown'))
                self.assertEqual(report['defaultStorage']['usageLimitExclusive'], 85)
                results = report['profiles']
                self.assertEqual(results['compact']['cpuFits'], processors >= 2)
                self.assertEqual(results['legacy']['cpuFits'], processors >= 8)

    def test_check_host_rejects_missing_avx_and_wrong_architecture(self):
        for change, reason in [({'cpuFlags':set()}, 'HOST_AVX_REQUIRED'),
                               ({'architecture':'arm64'}, 'HOST_AMD64_REQUIRED')]:
            with self.assertRaisesRegex(self.host.Rejected, reason):
                M.fresh_host_report(self.host, self.metadata['profiles'], {**self.hardware(32), **change})

    def test_check_host_cannot_be_combined_with_an_installation(self):
        for options in (['--offline','absent.tar','--check-host'], ['--check-host','--prepare-only'],
                        ['--dry-run','--check-host'], ['--check-host','--check-host']):
            result = subprocess.run(['bash', str(ROOT/'install.sh'), *options],
                                    cwd=self.root, capture_output=True, text=True, timeout=10)
            self.assertEqual(result.returncode, 2)
            self.assertIn('Run --check-host on its own.', result.stderr)
            self.assertEqual(list(self.root.iterdir()), [])

    def write(self, path, text, mode=0o600):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text); path.chmod(mode)
        return path

    def private(self, kind, profile='legacy', changes=None, *, marker=True):
        values = dict(self.metadata['profiles'][profile][kind]); values.update(changes or {})
        relative = {'database':(self.database,'.env',M.DB_MARKER),
                    'identity':(self.database,'authentik/.env',M.DB_MARKER),
                    'core':(self.source,'.env',M.CORE_MARKER)}[kind]
        repository, name, key = relative
        text = ''.join(k + '=' + v + '\n' for k,v in values.items())
        if marker: text += key + '=' + profile + '\n'
        text += 'PRIVATE="synthetic-secret\nMSSQL_CPU_LIMIT=999\n"\n'
        p = self.write(repository / name, text)
        if kind == 'database':
            self.write(self.database / '.images.env', 'IMAGE=synthetic-image\n', 0o644)
            self.write(self.database / 'mariaDb/config/50-server.cnf', '[mysqld]\ninnodb_buffer_pool_size=8G\n', 0o644)
        return p

    def snapshot(self):
        return {str(p.relative_to(self.root)):(p.read_bytes(),p.stat().st_ino,p.stat().st_mtime_ns,p.stat().st_mode)
                for p in self.root.rglob('*') if p.is_file() and not p.is_symlink()}

    def test_future_legacy_plan_creates_nothing_and_reports_previous_defaults(self):
        before = self.snapshot(); report = self.plan()
        self.assertEqual('legacy', report['profile'])
        self.assertEqual({'DATABASE_PLATFORM_INSTALL_RESOURCE_PROFILE':'legacy','WHALEDECK_RESOURCE_PROFILE':'legacy'},report['environment'])
        self.assertEqual(8 * 1024**3,report['engineCaches']['engines']['mariaDb']['bufferPoolBytes'])
        self.assertEqual('bundled-legacy-option-file-default',report['engineCaches']['mariaConfigSource'])
        self.assertFalse(report['minimumHostMemoryEstablished'])
        self.assertFalse(report['wholePlatformInstallationProven'])
        self.assertFalse(self.database.exists()); self.assertEqual(before,self.snapshot())

    def test_future_compact_plans_all_eleven_services_and_can_run_cpu_inventory(self):
        report = self.plan('compact')
        self.assertEqual(11,len(report['resources']))
        self.assertEqual(256*1024**2,report['engineCaches']['engines']['mariaDb']['bufferPoolBytes'])
        self.assertEqual('explicit-setting',report['engineCaches']['mariaConfigSource'])
        self.assertEqual('128m',report['environment']['WHALEDECK_GATEWAY_MEMORY_LIMIT'])
        self.assertEqual('1536m',report['environment']['AUTHENTIK_SERVER_MEMORY_LIMIT'])
        facts = {'architecture':'amd64','logicalProcessors':4,'cpuFlags':{'avx'},
                 'memoryTotalBytes':8*1024**3,'memoryAvailableBytes':6*1024**3}
        inventory = self.host.check(facts,report['resources'])
        self.assertEqual('2',inventory['largestConfiguredCpuLimit'])
        self.assertFalse(inventory['minimumMemoryEstablished'])

    def test_legacy_maria_permissions_are_diagnosed_without_exposing_private_paths(self):
        self.private('database', marker=False)
        option = self.database / 'mariaDb/config/50-server.cnf'
        option.chmod(0o664)
        before = self.snapshot()
        result = subprocess.run(['python3', '-B', '-I', str(ROOT/'deploy/install/resource-plan.py'), 'environment',
                                 '--database-repository', str(self.database), '--source-repository', str(self.source)],
                                capture_output=True, text=True, timeout=15)
        self.assertEqual(1, result.returncode)
        self.assertEqual('', result.stdout)
        self.assertIn('INSTALL_RESOURCE_MARIADB_CONFIG_UNSAFE', result.stderr)
        self.assertIn('mariaDb/config/50-server.cnf', result.stderr)
        self.assertIn('0644', result.stderr)
        self.assertNotIn('synthetic', result.stderr)
        self.assertNotIn(str(self.root), result.stderr)
        self.assertEqual(before, self.snapshot())
        option.chmod(0o644)
        self.assertEqual('existing-option-file', self.plan()['engineCaches']['mariaConfigSource'])

    def test_old_private_files_and_custom_maria_option_file_remain_unchanged(self):
        private = self.private('database',marker=False)
        option = self.database / 'mariaDb/config/50-server.cnf'
        self.write(option,'[mysqld]\ninnodb_buffer_pool_size=4G # user tuning\n',0o644)
        self.write(self.source / '.env','PRIVATE=synthetic-not-output\n')
        before = self.snapshot(); report = self.plan()
        self.assertEqual('legacy',report['profile'])
        self.assertEqual(4*1024**3,report['engineCaches']['engines']['mariaDb']['bufferPoolBytes'])
        self.assertEqual(2*1024**3,report['resources']['api']['memoryLimitBytes'])
        self.assertNotIn('synthetic',json.dumps(report))
        self.assertEqual(before,self.snapshot())

    def test_existing_compact_reads_custom_values_without_reapplying_template(self):
        self.private('database','compact',{'POSTGRES_SHARED_BUFFERS':'128MB'})
        self.private('identity','compact',{'AUTHENTIK_SERVER_MEMORY_LIMIT':'2g'})
        self.private('core','compact',{'WHALEDECK_API_MEMORY_LIMIT':'1536m'})
        before = self.snapshot(); report = self.plan()
        self.assertEqual({'DATABASE_PLATFORM_INSTALL_RESOURCE_PROFILE':'compact'},report['environment'])
        self.assertEqual(128*1024**2,report['engineCaches']['engines']['postgres']['sharedBuffersBytes'])
        self.assertEqual(2*1024**3,report['resources']['AUTHENTIK_SERVER']['memoryLimitBytes'])
        self.assertEqual(1536*1024**2,report['resources']['api']['memoryLimitBytes'])
        self.assertEqual(before,self.snapshot())

    def test_explicit_existing_profile_conversion_is_refused_without_writes(self):
        self.private('database'); before = self.snapshot()
        with self.assertRaisesRegex(M.Rejected,'EXISTING_PROFILE_CONFLICT'): self.plan('compact')
        self.assertEqual(before,self.snapshot())
        self.private('database','compact'); before = self.snapshot()
        with self.assertRaisesRegex(M.Rejected,'EXISTING_PROFILE_CONFLICT'): self.plan('legacy')
        self.assertEqual(before,self.snapshot())

    def test_identity_and_core_markers_must_agree_with_selected_instance(self):
        self.private('identity')
        with self.assertRaisesRegex(M.Rejected,'COMPONENT_PROFILE_CONFLICT'): self.plan('compact')
        (self.database/'authentik/.env').unlink()
        self.private('core')
        with self.assertRaisesRegex(M.Rejected,'COMPONENT_PROFILE_CONFLICT'): self.plan('compact')
        # Dependency-only work neither reads nor adopts an unrelated core env.
        report = self.plan('compact',dependencies_only=True)
        self.assertEqual(8,len(report['resources']))
        self.assertNotIn('WHALEDECK_RESOURCE_PROFILE',report['environment'])

    def test_private_pair_loss_links_and_unsafe_mode_refuse(self):
        p = self.private('database'); images = self.database/'.images.env'
        images.unlink()
        with self.assertRaisesRegex(M.Rejected,'PRIVATE_PAIR_INCOMPLETE'): self.plan()
        self.write(images,'IMAGE=synthetic\n',0o644); p.chmod(0o644)
        with self.assertRaisesRegex(M.Rejected,'FILE_UNSAFE'): self.plan()
        p.chmod(0o600); os.link(p,self.root/'private-alias')
        with self.assertRaisesRegex(M.Rejected,'FILE_UNSAFE'): self.plan()
        p.unlink(); p.symlink_to(self.root/'absent')
        with self.assertRaisesRegex(M.Rejected,'FILE_UNSAFE'): self.plan()

    def test_incomplete_existing_database_limits_never_merge_new_public_defaults(self):
        self.private('database'); self.write(self.database/'.env','MSSQL_CPU_LIMIT=2\n')
        with self.assertRaisesRegex(M.Rejected,'SETTINGS_INCOMPLETE'): self.plan()

    def test_inner_cache_cannot_become_larger_than_configured_container(self):
        self.private('database','compact',{'POSTGRES_SHARED_BUFFERS':'2GB'})
        before = self.snapshot()
        with self.assertRaisesRegex(ValueError,'POSTGRES_MEMORY_EXCEEDS_CONTAINER'): self.plan()
        self.assertEqual(before,self.snapshot())

    def test_fresh_compact_conflicting_exports_and_selector_disagreement_refuse(self):
        for key,value in [('MSSQL_MEMORY_LIMIT','28g'),('AUTHENTIK_SERVER_MEMORY_LIMIT','2g'),
                          ('WHALEDECK_API_MEMORY_LIMIT','2g')]:
            with self.subTest(key=key),self.assertRaisesRegex(M.Rejected,'FRESH_EXPORT_CONFLICT'):
                M.plan(self.database,self.source,'compact',environment={key:value})
        with self.assertRaisesRegex(M.Rejected,'SELECTOR_CONFLICT'):
            M.plan(self.database,self.source,'compact',environment={M.DB_SELECTOR:'legacy'})
        self.assertFalse(self.database.exists())

    def test_identity_start_sources_private_limits_so_contrary_export_is_rejected(self):
        self.private('database','compact'); self.private('identity','compact')
        with self.assertRaisesRegex(M.Rejected,'IDENTITY_EXPORT_CONFLICT'):
            M.plan(self.database,self.source,environment={'AUTHENTIK_SERVER_MEMORY_LIMIT':'2g'})

    def test_fresh_legacy_exports_cannot_claim_values_its_generator_would_not_persist(self):
        with self.assertRaisesRegex(M.Rejected,'FRESH_EXPORT_CONFLICT'):
            M.plan(self.database,self.source,environment={'MSSQL_CPU_LIMIT':'2'})
        with self.assertRaisesRegex(M.Rejected,'IDENTITY_EXPORT_CONFLICT'):
            M.plan(self.database,self.source,environment={'AUTHENTIK_SERVER_MEMORY_LIMIT':'1g'})
        self.assertFalse(self.database.exists())

    def test_markers_and_resource_looking_lines_in_multiline_secrets_are_not_executed(self):
        self.private('database'); p = self.database/'.env'
        p.write_text(p.read_text() + M.DB_MARKER + '=compact\n')
        with self.assertRaisesRegex(ValueError,'CONFIGURATION_INVALID'): self.plan()
        self.private('database',marker=False)
        with (self.database/'.env').open('a') as stream:
            stream.write('PRIVATE2="start\n'+M.DB_MARKER+'=compact\nend"\n')
        self.assertEqual('legacy',self.plan()['profile'])

    def test_future_alias_cannot_hide_existing_private_file(self):
        alias = self.root/'alias'; alias.symlink_to(self.root,target_is_directory=True)
        with self.assertRaisesRegex(M.Rejected,'ALIAS'):
            M.plan(alias/'database',self.source,'compact',environment={})

    def test_plan_cli_and_shell_export_are_readonly_and_contain_only_public_typed_values(self):
        before = self.snapshot()
        result = subprocess.run(['python3','-B','-I',str(ROOT/'deploy/install/resource-plan.py'),'environment',
                                 '--database-repository',str(self.database),'--source-repository',str(self.source),
                                 '--profile','compact'],capture_output=True,text=True,timeout=15)
        self.assertEqual(0,result.returncode,result.stderr)
        actual = dict(line.split('\t') for line in result.stdout.splitlines())
        self.assertEqual(self.plan('compact')['environment'],actual)
        self.assertEqual(before,self.snapshot())

    def test_shell_rejects_bad_profile_before_external_write_boundary(self):
        script = self.root/'run.sh'
        script.write_text('''set -Eeuo pipefail
source "$1"
installer_root=$2; database_dir=$3; source_dir=$4
resource_profile=compact; dependencies_only=false; prepare_only=false
fail() { echo "$1" >&2; exit 2; }
resolve_install_resources
touch "$5"
''')
        self.private('database'); before = self.snapshot()
        result = subprocess.run(['bash',str(script),str(ROOT/'deploy/install/release-install.sh'),str(ROOT),
                                 str(self.database),str(self.source),str(self.root/'mutation')],
                                capture_output=True,text=True,timeout=15)
        self.assertEqual(2,result.returncode)
        self.assertIn('EXISTING_PROFILE_CONFLICT',result.stderr)
        self.assertEqual(before,self.snapshot())

    def test_actual_shell_exports_selected_compact_values_without_filesystem_mutation(self):
        script = self.root/'export.sh'
        script.write_text('''set -Eeuo pipefail
source "$1"
installer_root=$2; database_dir=$3; source_dir=$4
resource_profile=compact; dependencies_only=false; prepare_only=false
fail() { echo "$1" >&2; exit 2; }
resolve_install_resources
[[ $DATABASE_PLATFORM_INSTALL_RESOURCE_PROFILE == compact && $WHALEDECK_RESOURCE_PROFILE == compact ]]
[[ $MSSQL_CPU_LIMIT == 2 && $MSSQL_MEMORY_LIMIT == 3g && $MSSQL_MEMORY_LIMIT_MB == 2048 ]]
[[ $POSTGRES_SHARED_BUFFERS == 256MB && $MARIADB_INNODB_BUFFER_POOL_SIZE == 256M && $MONGODB_WIREDTIGER_CACHE_SIZE_GB == 0.25 ]]
[[ $AUTHENTIK_SERVER_MEMORY_LIMIT == 1536m && $WHALEDECK_API_MEMORY_LIMIT == 1g && $WHALEDECK_GATEWAY_MEMORY_LIMIT == 128m ]]
''')
        before = self.snapshot()
        result = subprocess.run(['bash',str(script),str(ROOT/'deploy/install/release-install.sh'),str(ROOT),
                                 str(self.database),str(self.source)],capture_output=True,text=True,timeout=15,
                                env={'PATH':os.environ['PATH'],'LANG':'C'})
        self.assertEqual(0,result.returncode,result.stderr)
        self.assertEqual(before,self.snapshot())

    def test_shell_keeps_resource_refusal_before_release_ledger_and_packages(self):
        self.source.mkdir(parents=True)
        release = self.root/'release'; release.mkdir()
        script = self.root/'boundary.sh'
        script.write_text('''set -Eeuo pipefail
source "$1"
installer_root=$2; database_dir=$3; source_dir=$4
resource_profile=compact; dependencies_only=false; prepare_only=false
release_directory=$5; release_source_revision=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
release_database_revision=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb
fail() { echo "$1" >&2; exit 2; }
check_resource_support release-check --release-root "$release_directory" --revision "$release_source_revision" --database-revision "$release_database_revision"
touch "$release_directory/ledger-write" "$release_directory/package-write"
''')
        result = subprocess.run(['bash',str(script),str(ROOT/'deploy/install/release-install.sh'),str(ROOT),
                                 str(self.database),str(self.source),str(release)],capture_output=True,text=True,timeout=15)
        self.assertEqual(2,result.returncode)
        self.assertIn('RELEASE_SUPPORT_REQUIRED',result.stderr)
        self.assertFalse((release/'ledger-write').exists()); self.assertFalse((release/'package-write').exists())


class ResourceContractTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='wd-resource-contract-')
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.repository = self.root/'repository'; self.repository.mkdir()
        self.git('init','-q','-b','main')
        self.git('-c','user.name=Resource QA','-c','user.email=qa@example.invalid','commit','--allow-empty','-qm','legacy')
        self.legacy = self.git('rev-parse','HEAD').strip()

    def git(self,*args):
        return subprocess.check_output(['git','-C',str(self.repository),*args],stderr=subprocess.DEVNULL,text=True)

    def commit(self,relative,raw):
        path = self.repository/relative; path.parent.mkdir(parents=True,exist_ok=True); path.write_bytes(raw)
        self.git('add',relative); self.git('-c','user.name=Resource QA','-c','user.email=qa@example.invalid','commit','-qm','resource contract')
        return self.git('rev-parse','HEAD').strip()

    def test_source_support_reads_immutable_git_without_executing_checkout(self):
        self.assertFalse(M.source_support(self.repository,self.legacy))
        current = self.commit(M.SOURCE_SUPPORT,b'{"schemaVersion":1,"resourceProfileVersions":[1]}\n')
        (self.repository/M.SOURCE_SUPPORT).write_text('invalid uncommitted bytes')
        self.assertTrue(M.source_support(self.repository,current))
        with self.assertRaises(M.Rejected): M.git_blob(self.repository,self.git('rev-parse','HEAD^{tree}').strip(),M.SOURCE_SUPPORT)
        self.assertEqual([],list(self.repository.rglob('__pycache__')))

    def test_database_support_compares_exact_immutable_file_bytes(self):
        relative = 'bootstrap/resource-tuning.py'; raw = b'raise RuntimeError("never execute selected source")\n'
        current = self.commit(relative,raw)
        host,storage,cache,metadata = M.tools(); metadata = copy.deepcopy(metadata)
        metadata['databaseFiles'] = {relative:hashlib.sha256(raw).hexdigest()}
        with patch.object(M,'tools',return_value=(host,storage,cache,metadata)):
            self.assertTrue(M.database_support(self.repository,current))
            changed = self.commit(relative,b'changed source\n')
            with self.assertRaisesRegex(M.Rejected,'DATABASE_CONTRACT_MISMATCH'): M.database_support(self.repository,changed)
            self.assertTrue(M.database_support(self.repository,current))

    def test_release_contract_binds_both_revisions_and_exact_database_contract(self):
        metadata = M.tools()[3]; source,database = 'a'*40,'b'*40
        value = {'schemaVersion':1,'resourceProfileVersions':[1],'sourceRevision':source,'databaseRevision':database,
                 'databaseContractSha256':hashlib.sha256(json.dumps(metadata['databaseFiles'],sort_keys=True,separators=(',',':')).encode()).hexdigest()}
        self.assertEqual(value,M.contract(json.dumps(value).encode(),source,database))
        for changes in [{'databaseRevision':'c'*40},{'sourceRevision':'d'*40},{'schemaVersion':True},
                        {'resourceProfileVersions':[True]},{'databaseContractSha256':'e'*64},{'extra':1}]:
            with self.subTest(changes=changes),self.assertRaises(M.Rejected):
                M.contract(json.dumps(value|changes).encode(),source,database)
        duplicate = json.dumps(value)[:-1]+',"schemaVersion":1}'
        with self.assertRaisesRegex(M.Rejected,'DUPLICATE_KEY'): M.contract(duplicate.encode(),source,database)

    def test_release_emitter_reads_actual_git_and_emits_all_three_revision_bound_contracts(self):
        spec = importlib.util.spec_from_file_location('resource_release',ROOT/'deploy/install/verify-release.py')
        verifier = importlib.util.module_from_spec(spec); spec.loader.exec_module(verifier)
        relative = 'bootstrap/resource-tuning.py'; raw = b'raise RuntimeError("never execute chosen checkout")\n'
        self.commit(relative,raw)
        self.commit('deploy/host/managed-layout.json',b'{"schemaVersion":1,"managedDataLayoutVersions":[1]}\n')
        self.commit('bootstrap/storage-layout-support.json',b'{"schemaVersion":1,"storageLayoutVersions":[1],"serviceMountNamespaceVersions":[1]}\n')
        current = self.commit(M.SOURCE_SUPPORT,b'{"schemaVersion":1,"resourceProfileVersions":[1]}\n')
        host,storage,cache,metadata = M.tools(); metadata = copy.deepcopy(metadata)
        metadata['databaseFiles'] = {relative:hashlib.sha256(raw).hexdigest()}
        staging = self.root/'staging'; staging.mkdir()
        for name in verifier.REQUIRED:
            path = staging/name; path.parent.mkdir(parents=True,exist_ok=True)
            if name.startswith('repositories/'):
                branch = 'main' if 'database-platform' in name else 'master'
                path.write_bytes(f'# v2 git bundle\n{current} refs/heads/{branch}\n\nPACK'.encode())
            else: path.write_bytes((name+'\n').encode())
        archive = self.root/'release.tar'
        with patch.object(M,'tools',return_value=(host,storage,cache,metadata)),patch.object(verifier,'resource_tools',return_value=M):
            digest = verifier.create_release(staging,archive,{'distribution':'ubuntu','version':'26.04','architecture':'amd64'},
                                             current,current,source_repository=self.repository,database_repository=self.repository)
            accepted = verifier.verify(archive,digest)
            self.assertIn(M.RELEASE_SUPPORT,accepted['files'])
            self.assertIn('capabilities/managed-layout.json',accepted['files'])
            self.assertIn('capabilities/database-storage-layout.json',accepted['files'])
        self.assertEqual([],list(self.root.rglob('__pycache__')))


if __name__ == '__main__':
    unittest.main()
