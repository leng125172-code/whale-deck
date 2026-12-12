"""Actual private-file parsing, hardware facts and pre-mutation shell ordering."""
import contextlib
import copy
import importlib.util
import io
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
prepare_only=false; dependencies_only=false; installer_root=/unused; database_dir=/unused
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


if __name__=='__main__':unittest.main()
