"""Real private files/FDs and Bash ordering; kernel mount facts are synthetic here."""
import copy
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('install_storage', ROOT / 'deploy/install/storage-plan.py')
M = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(M)
FACT = dict(mountPoint='/', filesystemUuid='11111111-1111-1111-1111-111111111111')


class ContainerMountChecks(unittest.TestCase):
    def inspect(self, items):
        return subprocess.run([sys.executable, '-BI', ROOT / 'deploy/install/storage-plan.py',
                               'check-mounts', '/srv/runtime', '/srv/backup'],
                              input=json.dumps(items), capture_output=True, text=True, timeout=10)

    def container(self, source, name='/helper', project='helper'):
        return {'Name': name, 'Config': {'Labels': {'com.docker.compose.project': project},
                                        'Env': ['TOKEN=secret-marker']},
                'Mounts': [{'Source': source, 'RW': False}]}

    def test_names_conflict_without_printing_paths_or_environment(self):
        for path, reason in [('/', 'host-root'), ('/srv', 'storage-overlap'),
                             ('/srv/runtime/private-marker', 'storage-overlap'),
                             ('/srv/backup', 'storage-overlap')]:
            with self.subTest(path=path):
                result = self.inspect([self.container('/srv/other'), self.container(path)])
                self.assertEqual(result.returncode, 2)
                self.assertIn('container=helper mount=' + reason, result.stderr)
                self.assertNotIn('marker', result.stderr)
                self.assertEqual('', result.stdout)

    def test_policy_checks_compose_identity_and_path_boundaries(self):
        owned = self.container('/srv/runtime/db', '/database-platform-postgres', 'database-platform-postgres')
        self.assertEqual(0, self.inspect([owned, self.container('/srv/runtime-sibling')]).returncode)
        owned['Config']['Labels'].clear()
        self.assertEqual(2, self.inspect([owned]).returncode)

    def test_invalid_metadata_cannot_inject_output(self):
        for item in [self.container('/', '/fake\nprivate-marker'), {'Name': '/private-marker'},
                     self.container('/' + 'private-marker' * 90000)]:
            result = self.inspect([item])
            self.assertEqual(2, result.returncode)
            self.assertNotIn('marker', result.stderr)

    def test_upgrade_rejects_conflict_before_ledger_or_package_install(self):
        text = (ROOT / 'install.sh').read_text()
        flow = text[text.index('  resolve_instance_addresses\n  if [[ $upgrade_release'):text.index("  log 'Stage 2/7: package-source")]
        script = """set -euo pipefail
upgrade_release=true
resolve_instance_addresses() { :; }
installer_root=$1; runtime_root=/srv/runtime; backup_root=/srv/backup
source "$installer_root/deploy/install/release-install.sh"
fail() { exit 42; }
timeout() {
  case "$3" in
    ps) printf '%064d' 1 ;;
    container)
      [[ $4 == inspect && $5 == --format && $6 == *'.Mounts'* && $6 == *'.Source'* &&
         $6 != *'.Env'* && $6 != *'.State.Health'* && $6 == *'com.docker.compose.project'* ]] || exit 95
      cat ;;
    *) exit 90 ;;
  esac
}
begin_release_upgrade() { exit 20; }
log() { :; }
install_release_packages() { exit 21; }
if true; then
""" + flow + '  :\nfi\n'
        for path, status in [('/', 42), ('/srv/runtime/app', 42), ('/srv/other', 20)]:
            result = subprocess.run(['bash', '-c', script, 'test', ROOT], timeout=5, capture_output=True,
                                    input=json.dumps(self.container(path)), text=True)
            self.assertEqual(status, result.returncode, result.stderr)
            if status == 42:
                self.assertIn('DB_STORAGE_FOREIGN_CONTAINER container=helper', result.stderr)


    def test_interactive_review_uses_controlling_terminal_and_preserves_all_binding_fields(self):
        row = self.container('/')
        row.update(Id='a'*64, Image='sha256:'+'b'*64, StartedAt='2026-12-30T08:12:34Z')
        row['Mounts'][0].update(Destination='/host', Type='bind', Propagation='rslave', RW=True)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            snapshot = root / 'snapshot'
            snapshot.write_text(json.dumps([row]))
            command = 'python3 -BI "$WD_PLAN" check-mounts /srv/runtime /srv/backup review <snapshot >proof'
            def run(answer):
                return subprocess.run(['script', '-qec', command, '/dev/null'], cwd=root,
                    env={**os.environ, 'WD_PLAN': str(ROOT/'deploy/install/storage-plan.py')},
                    input=answer+'\n', text=True, capture_output=True, timeout=10)
            for wrong in ['', 'yes', 'b'*12]:
                rejected = run(wrong)
                self.assertEqual(2, rejected.returncode, rejected.stdout)
                self.assertEqual('', (root/'proof').read_text())
            accepted = run('a'*12)
            self.assertEqual(0, accepted.returncode, accepted.stdout)
            self.assertIn('可读写', accepted.stdout)
            self.assertNotIn('secret-marker', accepted.stdout)
            digest = (root/'proof').read_text().strip()
            self.assertRegex(digest, r'^[a-f0-9]{64}$')
            db = M.reader()
            roots = dict(runtimeRoot='/srv/runtime', backupRoot='/srv/backup')
            self.assertEqual(digest, db.check_containers(roots, [row], reviewed=digest))
            row['Mounts'][0]['RW'] = False
            with self.assertRaisesRegex(db.Rejected, 'REVIEW_CHANGED'):
                db.check_containers(roots, [row], reviewed=digest)
            row['Mounts'].append(dict(Source='/srv/backup/sql'))
            snapshot.write_text(json.dumps([row]))
            rejected = run('a'*12)
            self.assertEqual(2, rejected.returncode)
            self.assertNotIn('仅本次安装确认', rejected.stdout)

    def test_parent_review_cannot_be_combined_with_unattended_installation(self):
        result = subprocess.run(['bash', ROOT/'install.sh', '--dry-run', '--review-parent-mounts',
                                 '--non-interactive'], capture_output=True, text=True, timeout=5)
        self.assertEqual(2, result.returncode)
        self.assertIn('interactive installation', result.stderr)

    def test_missing_or_extra_inspect_rows_fail_closed(self):
        script = """set -euo pipefail
installer_root=$1; runtime_root=/srv/runtime; backup_root=/srv/backup
source "$installer_root/deploy/install/release-install.sh"
fail() { exit 42; }
timeout() {
  case "$3" in
    ps) printf '%064d\n' 1 2 ;;
    container) cat ;;
    *) exit 90 ;;
  esac
}
check_running_mounts
"""
        rows = [json.dumps(self.container('/srv/apps/' + str(i), '/app-' + str(i))) for i in range(3)]
        for count in range(4):
            result = subprocess.run(['bash', '-c', script, 'test', ROOT], timeout=5, capture_output=True,
                                    input='\n'.join(rows[:count]), text=True)
            self.assertEqual(0 if count == 2 else 42, result.returncode, result.stderr)


class InstallStorageTests(unittest.TestCase):
    def test_only_missing_registration_recommends_initialization(self):
        db = M.reader()
        code = 'DB_STORAGE_INITIALIZATION_REQUIRED'
        self.assertIn('--initialize-existing-storage', M.rejection_message(db.Rejected(code)))
        changed = M.rejection_message(db.Rejected('DB_STORAGE_DEVICE_CHANGED'))
        self.assertIn('DB_STORAGE_DEVICE_CHANGED', changed)
        self.assertNotIn('--initialize-existing-storage', changed)
        for error in (OSError('/private/marker'), db.Rejected(code + ' private-marker'),
                      db.Rejected('private-marker'), ValueError([code])):
            self.assertEqual('INSTALL_STORAGE_PREFLIGHT_REJECTED', M.rejection_message(error))

    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='wd-install-storage.'); self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name); self.repo = self.root/'repos/database-platform'
        self.config = self.root/'policy/storage-layout.json'; self.config.parent.mkdir(mode=0o700)
        self.db = M.reader(); self.db.CONFIG_OWNER = os.geteuid()
        profile = self.db.profile
        self.patches = [patch.object(M, 'reader', return_value=self.db),
                        patch.object(M, 'BOOT_HELPER', self.root/'boot-helper'),
                        patch.object(self.db, 'profile', side_effect=lambda *a, **kw: profile(self.config)),
                        patch.object(self.db, 'observe', return_value=FACT), patch.object(self.db, 'persistent_mount'),
                        patch.object(M.os, 'fstatvfs', return_value=self.space(80))]
        for p in self.patches: p.start(); self.addCleanup(p.stop)
        self.arguments = dict(repository=self.repo, source=str(self.root/'repos/whale-deck'), managed='/srv/managed/data')

    def space(self, free_gib):
        return SimpleNamespace(f_frsize=M.GIB, f_bavail=free_gib, f_bfree=free_gib, f_blocks=100, f_flag=0)

    def plan(self, **kw): return M.plan(**{**self.arguments, **kw})

    def environment(self):
        self.repo.mkdir(parents=True, mode=0o755)
        p = self.repo/'.env'; p.write_text('NVME_DATA_ROOT=/srv/db/runtime\nHDD_DATA_ROOT=/srv/db/archive\nSECRET=not-output\n'); p.chmod(0o600)
        images=self.repo/'.images.env';images.write_bytes(b'IMAGE=public-digest-fixture\n');images.chmod(0o644)
        return p

    def register(self):
        value = dict(schemaVersion=1, repository=str(self.repo), runtimeRoot='/srv/db/runtime', backupRoot='/srv/db/archive',
                     mode='local-retention', runtime=dict(FACT), backup=dict(FACT),
                     namespaceInodes=dict(runtime=None, backup=None), directoryInodes={}, authentikInitialized=False)
        self.config.write_text(json.dumps(value)); self.config.chmod(0o644)
        return value

    def test_fresh_future_checkout_has_portable_defaults_and_creates_nothing(self):
        before = sorted(str(p) for p in self.root.rglob('*'))
        v = self.plan()
        self.assertEqual((M.FRESH_RUNTIME, M.FRESH_BACKUP, 'local-retention'), (v['runtimeRoot'],v['backupRoot'],v['mode']))
        self.assertFalse(v['registered']); self.assertEqual(before, sorted(str(p) for p in self.root.rglob('*')))

    def test_explicit_roots_remain_the_single_selected_layout(self):
        v = self.plan(runtime='/srv/instance/runtime', backup='/srv/instance/persistent', mode='local-retention')
        self.assertEqual('/srv/instance/runtime',v['runtimeRoot']); self.assertEqual('/srv/instance/persistent',v['backupRoot'])

    def test_same_filesystem_cannot_be_claimed_as_separate_filesystems(self):
        with self.assertRaisesRegex(self.db.Rejected,'SEPARATE_FILESYSTEMS_REQUIRED'):
            self.plan(mode='separate-filesystems')

    def test_private_existing_layout_needs_explicit_registration_and_never_overwrites_environment(self):
        p = self.environment(); before = (p.read_bytes(),p.stat().st_ino,p.stat().st_mtime_ns)
        with self.assertRaisesRegex(self.db.Rejected,'INITIALIZATION_REQUIRED'): self.plan()
        v = self.plan(mode='local-retention',initialize_existing=True)
        self.assertEqual(('/srv/db/runtime','/srv/db/archive'),(v['runtimeRoot'],v['backupRoot']))
        self.assertEqual(before,(p.read_bytes(),p.stat().st_ino,p.stat().st_mtime_ns)); self.assertFalse(self.config.exists())

    def test_registered_layout_is_preserved_and_conflicting_roots_or_mode_reject(self):
        self.environment(); self.register(); before=self.config.read_bytes()
        v=self.plan(); self.assertTrue(v['registered']); self.assertEqual('/srv/db/runtime',v['runtimeRoot'])
        for kw in [dict(runtime='/srv/other/runtime'),dict(backup='/srv/other/archive'),dict(mode='separate-filesystems')]:
            with self.subTest(kw=kw), self.assertRaises(self.db.Rejected): self.plan(**kw)
        self.assertEqual(before,self.config.read_bytes())

    def test_installed_guard_with_missing_registration_never_selects_fresh_defaults(self):
        M.BOOT_HELPER.write_bytes(b'not executed\n')
        with self.assertRaisesRegex(M.Rejected,'CONFIGURATION_MISSING'): self.plan()

    def test_missing_registered_repository_never_becomes_a_fresh_instance(self):
        self.environment(); self.register(); (self.repo/'.env').unlink(); (self.repo/'.images.env').unlink(); self.repo.rmdir()
        with self.assertRaises(FileNotFoundError): self.plan()
        self.assertFalse(self.repo.exists())

    def test_missing_private_image_pair_refuses_before_discovery_without_regeneration(self):
        p=self.environment();before=p.read_bytes();(self.repo/'.images.env').unlink()
        with self.assertRaisesRegex(M.Rejected,'PRIVATE_PAIR_INCOMPLETE'):self.plan(initialize_existing=True)
        self.db.observe.assert_not_called();self.assertEqual(before,p.read_bytes())
        self.assertFalse((self.repo/'.images.env').exists())

    def test_public_image_manifest_keeps_owner_link_and_nonwrite_checks(self):
        self.environment(); p=self.repo/'.images.env'
        p.chmod(0o666)
        with self.assertRaisesRegex(self.db.Rejected,'METADATA_UNSAFE'):self.plan(initialize_existing=True)
        p.chmod(0o644);os.link(p,self.root/'linked-image-manifest')
        with self.assertRaisesRegex(self.db.Rejected,'METADATA_UNSAFE'):self.plan(initialize_existing=True)

    def test_cross_component_namespace_overlap_rejects_both_directions(self):
        for root in ['/srv/managed/data/runtime','/srv/managed', '/var/lib/whaledeck-agent/runtime',
                     str(self.root/'repos/whale-deck/runtime')]:
            with self.subTest(root=root), self.assertRaises((M.Rejected,self.db.Rejected)):
                self.plan(runtime=root)

    def test_alias_and_dot_namespaces_reject_before_any_creation(self):
        for root in ['/srv/a/../runtime','/srv/a/./runtime','/etc/runtime']:
            with self.subTest(root=root),self.assertRaises(self.db.Rejected): self.plan(runtime=root)
        alias=self.root/'alias';alias.symlink_to(self.root, target_is_directory=True)
        with self.assertRaisesRegex(self.db.Rejected,'ALIAS'): self.plan(repository=alias/'future')

    def test_authentik_conflict_fails_before_mount_discovery_and_private_writes(self):
        self.environment(); auth=self.repo/'authentik';auth.mkdir()
        p=auth/'.env';p.write_text('AUTHENTIK_DATA_ROOT=/srv/other/authentik\nSECRET=not-output\n');p.chmod(0o600)
        before=(p.read_bytes(),p.stat().st_ino)
        self.db.observe.reset_mock()
        with self.assertRaisesRegex(self.db.Rejected,'AUTHENTIK_CONFLICT'):
            self.plan(mode='local-retention',initialize_existing=True)
        self.db.observe.assert_not_called();self.assertEqual(before,(p.read_bytes(),p.stat().st_ino))

    def test_default_capacity_matches_enforcement_when_usage_is_high_but_reserve_fits(self):
        space = SimpleNamespace(f_frsize=M.GIB, f_bavail=78, f_bfree=87, f_blocks=920, f_flag=0)
        with patch.object(M.os, 'fstatvfs', return_value=space), \
             patch.object(M, 'FRESH_RUNTIME', str(self.root/'missing/runtime')), \
             patch.object(M, 'FRESH_BACKUP', str(self.root/'missing/backup')):
            report = M.default_capacity(self.db)
            self.assertEqual('insufficient', report['status'])
            self.assertEqual(85, report['usageLimitExclusive'])
            group, = report['filesystems']
            self.assertEqual(['runtime', 'backup'], group['domains'])
            self.assertEqual(92, group['usagePercent'])
            self.assertEqual(72*M.GIB, group['requiredReserveBytes'])
            self.assertEqual(['INSTALL_STORAGE_USAGE_LIMIT'], group['issues'])
            self.assertFalse((self.root/'missing').exists())
        with patch.object(M.os, 'fstatvfs', return_value=space):
            with self.assertRaises(M.CapacityRejected) as stopped:
                self.plan()
            self.assertEqual(group, stopped.exception.group)

    def test_default_capacity_reports_separate_mounts_and_all_reasons(self):
        volumes = [SimpleNamespace(st_dev=i, st_mode=0o40700) for i in (1, 2)]
        backup = self.space(7)
        backup.f_flag = os.ST_RDONLY
        with patch.object(M.os, 'fstat', side_effect=volumes), \
             patch.object(M.os, 'fstatvfs', side_effect=[self.space(64), backup]), \
             patch.object(M, 'FRESH_RUNTIME', str(self.root)), patch.object(M, 'FRESH_BACKUP', str(self.repo.parent)):
            result = M.default_capacity(self.db)
        runtime, persistent = result['filesystems']
        self.assertEqual('insufficient', result['status'])
        self.assertEqual([], runtime['issues'])
        self.assertEqual(64*M.GIB, runtime['requiredReserveBytes'])
        self.assertEqual(8*M.GIB, persistent['requiredReserveBytes'])
        self.assertEqual(['backup'], persistent['domains'])
        self.assertEqual(['INSTALL_STORAGE_READONLY', 'INSTALL_STORAGE_USAGE_LIMIT',
                          'INSTALL_STORAGE_RESERVE_INSUFFICIENT'], persistent['issues'])

    def test_default_capacity_does_not_fall_back_to_parent_when_access_is_denied(self):
        with patch.object(self.db, 'absolute_directory', side_effect=PermissionError('private-path')) as opened:
            result = M.default_capacity(self.db)
        self.assertEqual('unknown', result['status'])
        self.assertEqual([], result['filesystems'])
        self.assertNotIn('private-path', json.dumps(result))
        opened.assert_called_once_with(M.FRESH_RUNTIME)

    def test_default_capacity_refuses_symlinks_and_never_reads_registration(self):
        link = self.root/'link'
        link.symlink_to(self.root)
        with patch.object(M, 'FRESH_RUNTIME', str(link/'absent')), \
             patch.object(self.db, 'profile', side_effect=AssertionError):
            self.assertEqual('unknown', M.default_capacity(self.db)['status'])

    def test_default_capacity_accepts_exact_reserve_and_rounded_84_percent(self):
        space = SimpleNamespace(f_frsize=M.GIB, f_bavail=72, f_bfree=72, f_blocks=450, f_flag=0)
        with patch.object(M.os, 'fstatvfs', return_value=space), \
             patch.object(M, 'FRESH_RUNTIME', str(self.root)), patch.object(M, 'FRESH_BACKUP', str(self.root)):
            result = M.default_capacity(self.db)
        self.assertEqual('fits', result['status'])
        self.assertEqual(84, result['filesystems'][0]['usagePercent'])

    def test_custom_capacity_only_uses_explicit_options_and_does_not_read_registration(self):
        with patch.dict(os.environ, {'WHALEDECK_STORAGE_MODE': 'separate-filesystems',
                                     'WHALEDECK_RUNTIME_ROOT': '/etc/private'}), \
             patch.object(self.db, 'profile', side_effect=AssertionError), \
             patch.object(self.db, 'environment', side_effect=AssertionError), \
             patch.object(self.db, 'absolute_directory', wraps=self.db.absolute_directory) as opened:
            report = M.check_storage(['--backup-root', '/srv/wd-test/backup',
                                      '--runtime-root', '/srv/wd-test/runtime'])
        self.assertEqual('/srv/wd-test/runtime', opened.call_args_list[0].args[0])
        self.assertIn('/srv/wd-test/backup', [call.args[0] for call in opened.call_args_list])
        self.assertEqual('local-retention', report['mode'])
        self.assertEqual('fits', report['status'])
        self.assertNotIn('/srv/', json.dumps(report))
        volume, = report['filesystems']
        self.assertEqual(72*M.GIB, volume['requiredReserveBytes'])

    def test_custom_capacity_detects_shared_disk_even_if_both_reserves_fit(self):
        options = ['--runtime-root', '/srv/runtime', '--backup-root', '/srv/backup',
                   '--storage-mode', 'separate-filesystems']
        report = M.check_storage(options)
        self.assertEqual('insufficient', report['status'])
        self.assertEqual(['DB_STORAGE_SEPARATE_FILESYSTEMS_REQUIRED'], report['issues'])
        with patch.object(M.os, 'fstat', side_effect=[SimpleNamespace(st_dev=i, st_mode=0o40700) for i in (1, 2)]):
            report = M.check_storage(options)
        self.assertEqual('fits', report['status'])
        self.assertEqual([64*M.GIB, 8*M.GIB], [g['requiredReserveBytes'] for g in report['filesystems']])

    def test_custom_capacity_rejects_unsafe_or_overlapping_roots_before_measurement(self):
        with patch.object(M, 'measure_capacity', side_effect=AssertionError):
            for runtime in ('relative', '/srv/../runtime', '/etc/private', '/srv/backup/sub',
                            '/var/lib/whaledeck-agent/test', '/var/lib/whaledeck-data',
                            '/data/GitRepos/whale-deck/data', '/data/GitRepos/database-platform/data'):
                with self.subTest(runtime=runtime), self.assertRaises(ValueError):
                    M.check_storage(['--runtime-root', runtime, '--backup-root', '/srv/backup'])

    def test_storage_check_alone_rejects_conflicting_install_flags_and_duplicate_options(self):
        for args in (['--offline', 'private-marker'], ['--initialize-existing-storage'], ['--upgrade'],
                     ['--runtime-root'], ['--runtime-root', '/srv/db', '--runtime-root', '/srv/db2'],
                     ['--storage-mode', 'private-marker'], ['--check-host'], ['--check-storage'],
                     ['--data-root', '/srv/private-marker'], ['--prepare-only'], ['--runtime-root', '--upgrade']):
            with self.subTest(args=args):
                r = subprocess.run(['bash', str(ROOT/'install.sh'), '--check-storage', *args],
                                   text=True, capture_output=True, timeout=5)
                self.assertEqual(2, r.returncode)
                self.assertEqual('', r.stdout)
                self.assertNotIn('private-marker', r.stderr)
        for args in (['--dry-run', '--check-storage'], ['--check-storage=private-marker']):
            r = subprocess.run(['bash', str(ROOT/'install.sh'), *args], text=True, capture_output=True, timeout=5)
            self.assertEqual(2, r.returncode)
            self.assertEqual('', r.stdout)
            self.assertNotIn('private-marker', r.stderr)

    def test_shared_filesystem_reserves_are_combined_and_boundary_is_inclusive(self):
        for free,accepted in [(71,False),(72,True)]:
            with self.subTest(free=free),patch.object(M.os,'fstatvfs',return_value=self.space(free)):
                if accepted:
                    v=self.plan();self.assertEqual(1,len(v['capacity']))
                    self.assertEqual(72*M.GIB,v['capacity'][0]['requiredReserveBytes'])
                else:
                    with self.assertRaisesRegex(M.Rejected,'RESERVE_INSUFFICIENT'):self.plan()

    def test_df_usage_rounding_reserved_blocks_and_malformed_capacity_reject(self):
        for values in [dict(f_frsize=M.GIB,f_bavail=15,f_bfree=15,f_blocks=100),
                       dict(f_frsize=M.GIB,f_bavail=15,f_bfree=16,f_blocks=100),
                       dict(f_frsize=0,f_bavail=80,f_bfree=80,f_blocks=100),
                       dict(f_frsize=M.GIB,f_bavail=-1,f_bfree=80,f_blocks=100),
                       dict(f_frsize=M.GIB,f_bavail=80,f_bfree=80,f_blocks=100,f_flag=os.ST_RDONLY)]:
            with self.subTest(values=values),patch.object(M.os,'fstatvfs',return_value=SimpleNamespace(**{'f_flag':0,**values})):
                with self.assertRaises(M.Rejected):self.plan()


class InstallerStorageBoundaries(unittest.TestCase):
    def test_pinned_reader_bytes_and_provenance_are_checked_before_import(self):
        reader=M.reader();self.assertTrue(callable(reader.plan))
        with tempfile.TemporaryDirectory(prefix='wd-reader-integrity.') as folder:
            root=Path(folder)
            for name in ['database-storage-reader.json','database-storage-reader.py']:
                (root/name).write_bytes((ROOT/'deploy/install'/name).read_bytes())
            fake=root/'storage-plan.py';fake.write_bytes(b'fixture\n')
            (root/'database-storage-reader.py').write_bytes(b'# changed reader\n')
            with patch.object(M,'__file__',str(fake)),self.assertRaisesRegex(M.Rejected,'READER_INVALID'):M.reader()

    def test_fresh_parent_traversal_preserves_existing_permissions(self):
        source = (ROOT/'install.sh').read_text()
        helper = source[source.index('prepare_repository_parent() {'):source.index('canonical_repository() {')]
        with tempfile.TemporaryDirectory() as tmp:
            parent = Path(tmp)/'data'
            code = '''set -euo pipefail
umask 077
install_root=$1/GitRepos
install_owner=$(id -un)
as_owner() { "$@"; }
fail() { exit 2; }
''' + helper.replace('/data', str(parent)) + 'prepare_repository_parent'
            for expected in [0o711, 0o700]:
                if parent.exists():
                    parent.chmod(expected)
                subprocess.run(['bash', '-c', code, 'test', parent], check=True, timeout=5)
                self.assertEqual(expected, parent.stat().st_mode & 0o777)

    def test_source_preflight_and_immutable_target_checks_precede_docker_start(self):
        text=(ROOT/'install.sh').read_text();a=text.index("  log 'Stage 2/7:");b=text.index('\nfi\n[[ $prepare_only',a)
        with tempfile.TemporaryDirectory(prefix='wd-storage-order.') as folder:
            root=Path(folder);script=root/'check.sh'
            script.write_text('''set -Eeuo pipefail
trace=$1; reject=$2; prepare_only=false; dependencies_only=false; registry_mirror=
install_root=/unneeded; install_owner=root; database_repository=fixture; database_branch=main; source_repository=fixture; source_branch=dev
database_dir=/unneeded/database-platform; source_dir=/unneeded/whale-deck
log() { :; }; prepare_repository_parent() { :; }; id() { printf root; }; probe_url() { :; }
install_base_tools() { echo base >> "$trace"; }
resolve_repository_paths() { :; }; resolve_instance_addresses() { :; }
resolve_install_storage() { echo storage >> "$trace"; [[ $reject == false ]]; }
clone_or_update() { echo checkout >> "$trace"; }
as_owner() { printf '%040d' 0; }
check_database_source_layout() { echo database-contract >> "$trace"; }
check_source_layout() { echo source-contract >> "$trace"; }
ensure_toolchain() { echo docker >> "$trace"; }
configure_registry_mirror() { echo mirror >> "$trace"; }
''' + text[a:b]+'\n')
            trace=root/'trace'
            for reject in ['true','false']:
                trace.unlink(missing_ok=True)
                r=subprocess.run(['bash',str(script),str(trace),reject],capture_output=True,text=True,timeout=10)
                rows=trace.read_text().splitlines()
                if reject=='true':self.assertNotEqual(0,r.returncode);self.assertEqual(['base','storage'],rows)
                else:
                    self.assertEqual(0,r.returncode,r.stderr)
                    self.assertLess(rows.index('storage'),rows.index('docker'))
                    self.assertLess(rows.index('database-contract'),rows.index('docker'))
                    self.assertLess(rows.index('source-contract'),rows.index('docker'))

    def test_storage_cli_options_validate_without_tools_or_root(self):
        env=dict(os.environ,PATH='/nonexistent')
        for options in [['--runtime-root','relative'],['--runtime-root','/srv/../runtime'],['--storage-mode','other']]:
            r=subprocess.run(['/usr/bin/bash',str(ROOT/'install.sh'),'--dry-run',*options],env=env,capture_output=True,timeout=5)
            self.assertEqual(2,r.returncode)
        r=subprocess.run(['/usr/bin/bash',str(ROOT/'install.sh'),'--dry-run','--runtime-root','/srv/db/runtime',
                          '--backup-root','/srv/db/archive','--storage-mode','local-retention'],env=env,capture_output=True,timeout=5)
        self.assertEqual(0,r.returncode,r.stderr)


if __name__ == '__main__':unittest.main()
