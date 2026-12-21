"""Actual private-file parsing, hardware facts and pre-mutation shell ordering."""
import contextlib
import copy
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import re
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('host_prerequisites_test', ROOT / 'deploy/install/validate-host.py')
M = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(M)


def facts():
    return dict(architecture='amd64', logicalProcessors=16, cpuFlags={'avx', 'sse2'},
                memoryTotalBytes=31*M.GIB, memoryAvailableBytes=27*M.GIB)


def defaults():
    return {name: dict(cpuLimit=value[0], memoryLimitBytes=M.memory(value[1]))
            for name,value in {**M.DATABASE,**M.IDENTITY,**M.CORE}.items()}


class HostPrerequisitesTests(unittest.TestCase):
    def test_default_ceiling_is_not_called_a_reservation_or_a_memory_minimum(self):
        value=M.check(facts(),defaults())
        self.assertEqual('8',value['largestConfiguredCpuLimit'])
        self.assertGreater(value['configuredMemoryCeilingsBytes'],value['memoryTotalBytes'])
        self.assertTrue(value['memoryCeilingsExceedPhysical'])
        self.assertFalse(value['memoryCeilingsAreReservations'])
        self.assertFalse(value['minimumMemoryEstablished'])
        self.assertFalse(value['gpuRequiredForCoreServices'])

    def test_wrong_architecture_missing_instruction_or_insufficient_cpu_reject(self):
        for change,code in [({'architecture':'arm64'},'AMD64'),({'cpuFlags':{'sse2'}},'AVX'),
                            ({'logicalProcessors':2},'EXCEEDS_HOST')]:
            with self.subTest(change=change),self.assertRaisesRegex(M.Rejected,code):
                M.check(dict(facts(),**change),defaults())

    def test_a_smaller_local_engine_is_checked_even_on_a_large_physical_host(self):
        with self.assertRaisesRegex(M.Rejected,'EXCEEDS_HOST'):
            M.check(facts(),defaults(),daemon=dict(logicalProcessors=2,memoryTotalBytes=16*M.GIB))
        value=M.check(facts(),defaults(),daemon=dict(logicalProcessors=8,memoryTotalBytes=16*M.GIB))
        self.assertEqual(8,value['dockerLogicalProcessors']);self.assertTrue(value['memoryCeilingsExceedPhysical'])

    def test_private_custom_limits_and_exported_override_match_compose_priority_without_writes(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);p=root/'.env'
            p.write_text('PRIVATE_TOKEN=DO_NOT_OUTPUT_ME\n'+''.join(f'{name}_CPU_LIMIT="2" # existing budget\n{name}_MEMORY_LIMIT=1g\n' for name in M.DATABASE));p.chmod(0o600)
            before=p.read_bytes(),p.stat().st_ino,p.stat().st_mtime_ns
            configured,source=M.limits(root,M.DATABASE,environment={'MSSQL_CPU_LIMIT':'1.5'})
            self.assertEqual('1.5',configured['MSSQL']['cpuLimit'])
            self.assertEqual('2',configured['POSTGRES']['cpuLimit'])
            self.assertEqual('existing-private-settings+exported-limits',source)
            self.assertNotIn('DO_NOT_OUTPUT_ME',json.dumps(configured))
            self.assertEqual(before,(p.read_bytes(),p.stat().st_ino,p.stat().st_mtime_ns))
            self.assertEqual({'schemaVersion':1,'scope':'architecture-cpu-and-memory-inventory'},
                             {k:v for k,v in M.check(dict(facts(),logicalProcessors=2),configured).items() if k in ['schemaVersion','scope']})

    def test_future_repository_defaults_do_not_create_directories(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory)/'not-created'
            value,source=M.limits(root,M.DATABASE,environment={})
            self.assertEqual('8',value['POSTGRES']['cpuLimit']);self.assertEqual('bundled-defaults',source)
            self.assertFalse(root.exists())

    def test_existing_checkout_public_defaults_are_used_without_creating_private_credentials(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);p=root/'.env.example';p.write_text(''.join(f'{name}_CPU_LIMIT=3\n{name}_MEMORY_LIMIT=512m\n' for name in M.DATABASE));p.chmod(0o644)
            value,source=M.limits(root,M.DATABASE,environment={})
            self.assertEqual('source-defaults',source);self.assertEqual('3',value['POSTGRES']['cpuLimit'])
            self.assertFalse((root/'.env').exists())

    def test_incomplete_private_settings_never_fall_back_to_new_defaults(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);p=root/'.env';p.write_text('PRIVATE=not-an-error-body\nPOSTGRES_CPU_LIMIT=2\n');p.chmod(0o600)
            with self.assertRaisesRegex(M.Rejected,'INCOMPLETE'):M.limits(root,M.DATABASE,environment={})

    def test_linked_world_readable_and_hard_linked_private_files_are_refused(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);p=root/'.env';target=root/'other';target.write_text('POSTGRES_CPU_LIMIT=2\n');target.chmod(0o600)
            p.symlink_to(target)
            with self.assertRaisesRegex(M.Rejected,'RESOURCE_FILE_UNSAFE'):M.limits(root,M.DATABASE,environment={})
            p.unlink();p.write_bytes(target.read_bytes());p.chmod(0o644)
            with self.assertRaises(ValueError):M.limits(root,M.DATABASE,environment={})
            p.chmod(0o600);os.link(p,root/'extra-link')
            with self.assertRaises(ValueError):M.limits(root,M.DATABASE,environment={})
            p.unlink();example=root/'.env.example';example.write_text('PRIVATE=not-in-diagnostics\n');example.chmod(0o664)
            with self.assertRaisesRegex(M.Rejected,'RESOURCE_FILE_UNSAFE'):M.limits(root,M.DATABASE,environment={})

    def test_multiline_secret_cannot_be_mistaken_for_resource_configuration(self):
        raw=b'PRIVATE="secret\nMSSQL_CPU_LIMIT=999\n"\nMSSQL_CPU_LIMIT=2\n'
        self.assertEqual({'MSSQL_CPU_LIMIT':'2'},M.budget_lines(raw,{'MSSQL_CPU_LIMIT'}))
        for raw in [b'MSSQL_CPU_LIMIT=1\nMSSQL_CPU_LIMIT=2\n',b'PRIVATE="unfinished\n']:
            with self.assertRaises(M.Rejected):M.budget_lines(raw,{'MSSQL_CPU_LIMIT'})

    def test_resource_expressions_are_not_executed_or_silently_reinterpreted(self):
        for value in ['$(touch /tmp/should-not-be-created)','${OTHER_CPU}','NaN','Infinity','-1','0','1e2','8\n']:
            with self.subTest(value=value),self.assertRaises(M.Rejected):M.cpu(value)
        for value in ['0','-1g','NaN','1024unknown','1.0000001k','$(anything)']:
            with self.subTest(value=value),self.assertRaises(M.Rejected):M.memory(value)
        self.assertEqual(1536*M.GIB,M.memory('1536GB'))
        self.assertEqual('2',M.literal('"2" # numeric setting'))

    def test_all_processors_must_expose_the_instruction_and_no_model_or_serial_is_returned(self):
        content={'/proc/1/comm':'systemd\n','/proc/cpuinfo':'processor : 0\nflags : avx sse2\nmodel name : private model\n\nprocessor : 1\nflags : sse2\n',
                 '/proc/meminfo':'MemTotal: 33554432 kB\nMemAvailable: 20971520 kB\n'}
        with patch.object(M.platform,'system',return_value='Linux'),patch.object(M.platform,'machine',return_value='x86_64'),patch.object(M.os,'cpu_count',return_value=2),patch.object(M.Path,'read_text',lambda p:content[str(p)]):
            value=M.observe()
        self.assertEqual({'sse2'},value['cpuFlags']);self.assertNotIn('private model',repr(value))
        with self.assertRaisesRegex(M.Rejected,'AVX'):M.check(value,defaults())

    def test_non_systemd_host_and_malformed_memory_cannot_claim_positive_observation(self):
        with patch.object(M.platform,'system',return_value='Linux'),patch.object(M.Path,'read_text',return_value='python\n'),self.assertRaisesRegex(M.Rejected,'SYSTEMD'):M.observe()
        with patch.object(M.platform,'system',return_value='Windows'),self.assertRaisesRegex(M.Rejected,'LINUX'):M.observe()
        with self.assertRaisesRegex(M.Rejected,'MEMORY_FACTS'):M.check(dict(facts(),memoryTotalBytes=0),defaults())

    def test_foreign_context_or_host_is_rejected_before_contacting_a_remote_daemon(self):
        calls=[]
        def run(args,**kwargs):calls.append(args);return SimpleNamespace(returncode=0,stdout='tcp://other.invalid:2376\n')
        with self.assertRaisesRegex(M.Rejected,'LOCAL_DOCKER'):
            M.docker_facts(run=run,find=lambda _:True,environment={'DOCKER_HOST':'tcp://other.invalid:2376'})
        self.assertEqual([],calls)
        with self.assertRaisesRegex(M.Rejected,'LOCAL_DOCKER'):M.docker_facts(run=run,find=lambda _:True,environment={})
        self.assertEqual(1,len(calls));self.assertIn('context',calls[0])

    def test_local_daemon_absence_does_not_start_services_or_fake_runtime_facts(self):
        calls=[]
        def run(args,**kwargs):
            calls.append(args)
            return SimpleNamespace(returncode=0 if 'context' in args else 1,stdout='unix:///var/run/docker.sock\n' if 'context' in args else '',stderr='private daemon diagnostic')
        self.assertIsNone(M.docker_facts(run=run,find=lambda _:True,environment={}))
        self.assertEqual(2,len(calls));self.assertEqual(['context','info'],[args[1] for args in calls])
        self.assertIsNone(M.docker_facts(find=lambda _:False,environment={}))

    def test_local_engine_platform_and_numeric_facts_are_strict(self):
        for value in ['8 34359738368 linux arm64','0 123 linux x86_64','8 nope linux x86_64','8 123 windows x86_64','8 123 linux x86_64 extra']:
            def run(args,**kwargs):return SimpleNamespace(returncode=0,stdout='unix:///run/docker.sock' if 'context' in args else value)
            with self.subTest(value=value),self.assertRaisesRegex(M.Rejected,'DOCKER_FACTS'):M.docker_facts(run=run,find=lambda _:True,environment={})
        def run(args,**kwargs):return SimpleNamespace(returncode=0,stdout='unix:///run/docker.sock' if 'context' in args else '8 34359738368 linux x86_64\n')
        self.assertEqual({'logicalProcessors':8,'memoryTotalBytes':32*M.GIB},M.docker_facts(run=run,find=lambda _:True,environment={}))

    def test_docker_timeout_restarts_read_only_checks_once_and_keeps_engine_limits(self):
        for stage in ('context', 'info'):
            with self.subTest(stage=stage):
                calls = []
                def run(args, **options):
                    calls.append((args[1], options['timeout']))
                    if args[1] == stage and options['timeout'] == 8:
                        raise subprocess.TimeoutExpired(args, 8, output='private', stderr='sensitive')
                    data = 'unix:///run/docker.sock' if args[1] == 'context' else '2 34359738368 linux x86_64'
                    return SimpleNamespace(returncode=0, stdout=data)
                with contextlib.redirect_stderr(io.StringIO()) as messages:
                    engine = M.docker_facts(run=run, find=lambda _: True, environment={})
                self.assertEqual('HOST_DOCKER_' + stage.upper() + '_TIMEOUT_RETRY', messages.getvalue().strip())
                initial = [('context', 8)] + ([('info', 8)] if stage == 'info' else [])
                self.assertEqual(initial + [('context', 20), ('info', 20)], calls)
                with self.assertRaisesRegex(M.Rejected, 'HOST_CONTAINER_CPU_LIMIT_EXCEEDS_HOST'):
                    M.check(facts(), defaults(), daemon=engine)

    def test_second_timeout_or_changed_context_never_silently_drops_engine_checks(self):
        for outcome, code in [('context', 'HOST_DOCKER_CONTEXT_TIMEOUT'), ('info', 'HOST_DOCKER_INFO_TIMEOUT'),
                              ('changed', 'HOST_LOCAL_DOCKER_REQUIRED'), ('stopped', 'HOST_DOCKER_INFO_UNAVAILABLE')]:
            with self.subTest(outcome=outcome):
                calls = []
                def run(args, **options):
                    calls.append(args[1])
                    if args[1] == 'context':
                        if options['timeout'] == 20 and outcome == 'context':
                            raise subprocess.TimeoutExpired(args, 20)
                        changed = options['timeout'] == 20 and outcome == 'changed'
                        return SimpleNamespace(returncode=0, stdout='foreign' if changed else 'unix:///run/docker.sock')
                    if options['timeout'] == 8 or outcome == 'info':
                        raise subprocess.TimeoutExpired(args, options['timeout'])
                    return SimpleNamespace(returncode=1, stdout='')
                with contextlib.redirect_stderr(io.StringIO()), self.assertRaisesRegex(M.Rejected, '^' + code + '$'):
                    M.docker_facts(run=run, find=lambda _: True, environment={})
                self.assertEqual(['context', 'info', 'context'] + (['info'] if outcome in ('info', 'stopped') else []), calls)

    def test_docker_read_error_reports_only_the_failed_operation(self):
        for stage in ('context', 'info'):
            def run(args, **options):
                if args[1] == stage:
                    raise OSError('private diagnostic')
                return SimpleNamespace(returncode=0, stdout='unix:///run/docker.sock')
            with self.subTest(stage=stage), self.assertRaisesRegex(M.Rejected, '^HOST_DOCKER_' + stage.upper() + '_UNAVAILABLE$'):
                M.docker_facts(run=run, find=lambda _: True, environment={})

    def test_architecture_or_cpu_refusal_precedes_even_the_docker_probe(self):
        for change in [{'architecture':'arm64'},{'cpuFlags':set()},{'logicalProcessors':2}]:
            with tempfile.TemporaryDirectory() as directory,patch.object(sys,'argv',['validate-host','--database-repository',str(Path(directory)/'future')]),patch.object(M,'observe',return_value=dict(facts(),**change)),patch.object(M,'docker_facts') as docker,self.assertRaises(M.Rejected):
                M.main()
            docker.assert_not_called()

    def test_actual_bash_guard_refuses_before_package_intent_or_other_writes(self):
        shell=ROOT/'deploy/install/release-install.sh'
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);trace=root/'trace';script=root/'run.sh'
            script.write_text('''set -Eeuo pipefail
source "$1"
prepare_only=false; dependencies_only=false; installer_root=/unused; database_dir=/unused; source_dir=/unused
fail() { printf '%s\\n' "$1" >&2; exit 1; }; log() { :; }
python3() { printf 'HOST_AVX_REQUIRED\\n' >&2; return 1; }
validate_host_requirements
printf changed > "$2"
''')
            result=subprocess.run(['bash',str(script),str(shell),str(trace)],capture_output=True,text=True,timeout=5)
            self.assertNotEqual(0,result.returncode);self.assertFalse(trace.exists())
            self.assertIn('HOST_AVX_REQUIRED',result.stderr)

    def test_release_guard_is_between_layout_verification_and_upgrade_or_packages(self):
        shell=(ROOT/'deploy/install/release-install.sh').read_text();function=shell.split('check_release_layout() {',1)[1].split('\n}',1)[0]
        self.assertLess(function.index('database-release'),function.index('validate_host_requirements'))
        text=(ROOT/'install.sh').read_text();stage=text.split("log 'Stage 1/7: system preflight.'",1)[1]
        self.assertLess(stage.index('check_release_layout'),stage.index('begin_release_upgrade'))
        self.assertLess(stage.index('check_release_layout'),stage.index('install_release_packages'))
        source=shell.split('check_database_source_layout() {',1)[1].split('\n}',1)[0]
        self.assertLess(source.index('database-source'),source.index('validate_host_requirements'))

    def test_old_core_private_file_retains_compose_defaults_and_metadata(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); private = root / '.env'
            private.write_text('PRIVATE="secret\nWHALEDECK_API_MEMORY_LIMIT=99g\n"\n'); private.chmod(0o600)
            before = private.read_bytes(), private.stat().st_ino, private.stat().st_mtime_ns
            values, source = M.core_limits(root, environment={})
            self.assertEqual('existing-private-settings', source)
            self.assertEqual(defaults()['api'], values['api'])
            self.assertEqual(defaults()['gateway'], values['gateway'])
            self.assertEqual(before, (private.read_bytes(), private.stat().st_ino, private.stat().st_mtime_ns))

    def test_partial_and_empty_new_core_values_match_compose_fallback_and_export_priority(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); private = root / '.env'
            private.write_text('WHALEDECK_API_MEMORY_LIMIT=1g\nWHALEDECK_GATEWAY_CPU_LIMIT=\n'); private.chmod(0o600)
            values, _ = M.core_limits(root, environment={'WHALEDECK_WORKER_MEMORY_LIMIT':'768m', 'WHALEDECK_API_CPU_LIMIT':'1.5'})
            self.assertEqual('1', values['gateway']['cpuLimit'])
            self.assertEqual(1024**3, values['api']['memoryLimitBytes'])
            self.assertEqual('1.5', values['api']['cpuLimit'])
            self.assertEqual(768 * 1024**2, values['worker']['memoryLimitBytes'])
            values, _ = M.core_limits(root, environment={'WHALEDECK_API_MEMORY_LIMIT':''})
            self.assertEqual(2 * 1024**3, values['api']['memoryLimitBytes'])

    def test_new_core_values_reject_unsafe_private_files_duplicates_and_expressions(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); private = root / '.env'
            for raw in ['WHALEDECK_API_CPU_LIMIT=1\nWHALEDECK_API_CPU_LIMIT=2\n',
                        'WHALEDECK_API_MEMORY_LIMIT=$(id)\n', 'WHALEDECK_API_CPU_LIMIT=0\n']:
                private.write_text(raw); private.chmod(0o600)
                with self.assertRaises(M.Rejected): M.core_limits(root, environment={})
            private.chmod(0o644)
            with self.assertRaisesRegex(M.Rejected,'FILE_UNSAFE'): M.core_limits(root, environment={})

    @unittest.skipUnless(shutil.which('docker'), 'Actual Docker Compose client required')
    def test_actual_core_compose_models_match_readonly_inventory_for_legacy_and_custom_values(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); private = root / '.env'
            config = root / 'docker-config'; config.mkdir()
            clean = {'PATH':os.environ['PATH'], 'DOCKER_CONFIG':str(config), 'LANG':'C'}
            custom = {'WHALEDECK_GATEWAY_CPU_LIMIT':'0.5', 'WHALEDECK_GATEWAY_MEMORY_LIMIT':'128m',
                      'WHALEDECK_API_CPU_LIMIT':'2', 'WHALEDECK_API_MEMORY_LIMIT':'1g',
                      'WHALEDECK_WORKER_CPU_LIMIT':'1', 'WHALEDECK_WORKER_MEMORY_LIMIT':'768m'}
            for overrides in [{}, custom]:
                # Exclude new keys to exercise an actual old private file.
                text = '\n'.join(line for line in (ROOT / '.env.example').read_text().splitlines()
                                 if line.partition('=')[0] not in {name + suffix for name in M.CORE_SETTINGS for suffix in ['_CPU_LIMIT','_MEMORY_LIMIT']})
                text += '\n' + ''.join(key + '=' + value + '\n' for key, value in overrides.items())
                private.write_text(text); private.chmod(0o600)
                result = subprocess.run(['docker','compose','--env-file',str(private),
                                         '-f',str(ROOT / 'compose.yml'),'config','--no-env-resolution','--format','json'],
                                        env=clean,capture_output=True,text=True,timeout=30)
                self.assertEqual(0, result.returncode, result.stderr)
                services = json.loads(result.stdout)['services']
                inventory, _ = M.core_limits(root, environment={})
                for name in M.CORE:
                    actual = services[name]['deploy']['resources']['limits']
                    self.assertEqual(M.cpu(inventory[name]['cpuLimit']), M.cpu(str(actual['cpus'])))
                    self.assertEqual(inventory[name]['memoryLimitBytes'], int(actual['memory']))
                for name in ['api','worker']:
                    self.assertFalse(services[name].get('ports'))
                    self.assertFalse(any('docker.sock' in json.dumps(mount) for mount in services[name].get('volumes', [])))

    def test_actual_installer_writer_persists_explicit_limits_only_on_first_creation(self):
        text = (ROOT / 'install.sh').read_text()
        functions = '\n'.join(name + '() {' + text.split(name + '() {', 1)[1].split('\n}', 1)[0] + '\n}'
                              for name in ['read_env_value','write_secret_setting','write_runtime_environment'])
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); source = root / 'source'; database = root / 'database'
            source.mkdir(); database.mkdir()
            (database / '.env').write_text('WHALEDECK_POSTGRES_PASSWORD=synthetic-database-token\nWHALEDECK_VALKEY_PASSWORD=synthetic-cache-token\n')
            (database / '.env').chmod(0o600)
            script = root / 'writer.sh'
            script.write_text('set -Eeuo pipefail\n' + functions + '''
log() { :; }
getent() { [[ "$*" == 'group whaledeck' ]]; printf 'whaledeck:x:1234:\\n'; }
install_owner=$(id -un)
write_runtime_environment "$1" "$2"
''')
            environment = {'PATH':os.environ['PATH'], 'LANG':'C',
                           **{key:'synthetic-identity-token' for key in re.findall(r'\$\{(WHALEDECK_[A-Z_]+):\?', functions)},
                           **{key:'http://panel.example.test:8080' for key in ['WHALEDECK_PANEL_INTERNAL_ORIGIN','WHALEDECK_PANEL_EXTERNAL_ORIGIN']},
                           'WHALEDECK_ALLOWED_HOSTS':'panel.example.test', 'WHALEDECK_AUTHENTIK_URL':'http://panel.example.test:8081',
                           'WHALEDECK_GITLAB_URL':'http://panel.example.test:8082',
                           'WHALEDECK_RESOURCE_PROFILE':'compact',
                           'WHALEDECK_API_CPU_LIMIT':'1.5', 'WHALEDECK_API_MEMORY_LIMIT':'1g'}
            result = subprocess.run(['bash',str(script),str(source),str(database)],env=environment,capture_output=True,text=True,timeout=15)
            self.assertEqual(0,result.returncode,result.stderr)
            private = source / '.env'; before = private.read_bytes(), private.stat().st_ino, private.stat().st_mtime_ns
            self.assertEqual(0o600, private.stat().st_mode & 0o777)
            self.assertIn("WHALEDECK_RESOURCE_PROFILE='compact'\n",private.read_text())
            self.assertNotIn('synthetic-database-token',result.stdout + result.stderr)
            configured, _ = M.core_limits(source, environment={})
            self.assertEqual({'cpuLimit':'1.5','memoryLimitBytes':1024**3},configured['api'])
            self.assertEqual(defaults()['gateway'],configured['gateway'])
            result = subprocess.run(['bash',str(script),str(source),str(database)],
                                    env=dict(environment,WHALEDECK_API_MEMORY_LIMIT='8g'),capture_output=True,text=True,timeout=15)
            self.assertEqual(0,result.returncode,result.stderr)
            self.assertEqual(before,(private.read_bytes(),private.stat().st_ino,private.stat().st_mtime_ns))



class DockerImageSpace(unittest.TestCase):
    def test_docker_report_is_private_and_only_labels_conventional_containerd_path(self):
        def run(args, **kwargs):
            value = 'unix:///run/docker.sock' if args[1] == 'context' else '"/srv/private-path" containerd'
            return SimpleNamespace(returncode=0, stdout=value)
        for other in (15, 16, PermissionError()):
            with self.subTest(other=other), patch.object(M, 'filesystem_space', side_effect=[
                    (15, {'availableBytes': 40}), other if isinstance(other, Exception) else (other, {'availableBytes': 10})]):
                report = M.docker_storage(run=run, find=lambda _: True, environment={})
                self.assertNotIn('private-path', json.dumps(report))
                self.assertTrue(report['containerdSnapshotter'])
                if isinstance(other, Exception):
                    self.assertIsNone(report['containerdDefaultPath'])
                else:
                    self.assertEqual(other == 15, report['containerdDefaultPath']['sharesDockerFilesystem'])

    def test_docker_root_must_be_local_and_canonical(self):
        for raw in ['null', '"/"', '"private"', '"/srv/../private"', '"/srv/private" extra', 'x'*8193]:
            with self.subTest(raw=raw), patch.object(M, 'local_docker_info', return_value=raw), \
                    patch.object(M, 'filesystem_space', side_effect=AssertionError), self.assertRaises(M.Rejected):
                M.docker_storage()
        with self.assertRaisesRegex(M.Rejected, 'HOST_LOCAL_DOCKER_REQUIRED'):
            M.docker_storage(run=lambda *_: self.fail(), environment={'DOCKER_HOST': 'tcp://remote:2376'})

    def test_metadata_only_does_not_follow_an_alias(self):
        db = M.reader()
        with tempfile.TemporaryDirectory() as tmp:
            location = Path(tmp)
            (location/'alias').symlink_to(location)
            with self.assertRaises(OSError):
                M.filesystem_space(db, str(location/'alias'))
            device, report = M.filesystem_space(db, str(location))
            self.assertEqual(device, location.stat().st_dev)
            self.assertGreater(report['availableBytes'], 0)

    def test_import_check_rejects_full_readonly_or_inode_exhausted_docker_root(self):
        for bytes_left, inodes, readonly, accepted in [(0, 1, False, False), (1, 0, False, False),
                (1, 2, True, False), (1, None, False, True), (1, 2, False, True)]:
            report = {'dockerRoot': {'availableBytes': bytes_left, 'freeInodes': inodes, 'readOnly': readonly}}
            output = io.StringIO()
            with self.subTest(report=report), patch.object(sys, 'argv', ['validate-host.py','docker-storage']), \
                    patch.object(M, 'docker_storage', return_value=report), contextlib.redirect_stdout(output):
                if accepted:
                    M.main()
                else:
                    with self.assertRaises(SystemExit) as stopped: M.main()
                    self.assertEqual(1, stopped.exception.code)
                self.assertEqual(report, json.loads(output.getvalue()))


if __name__=='__main__':unittest.main()
