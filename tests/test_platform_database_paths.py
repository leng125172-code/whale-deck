"""Ordinary-UID FD capacity and real Bash boundaries, not installed service QA."""
import contextlib
import importlib.util
import json
import os
from pathlib import Path
import shlex
import subprocess
import sys
import tempfile
import tarfile
import types
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
def load(name):
    spec=importlib.util.spec_from_file_location('database_scope_'+name.replace('-','_'),ROOT/'deploy/host'/name)
    module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module);return module
M=load('whaledeck-database-paths.py');P=load('whaledeck-managed-paths.py')


class DatabaseCapacityAndScopeTests(unittest.TestCase):
    def test_reader_specific_rejection_is_normalized_at_the_cli_engine_boundary(self):
        class Denied(Exception):pass
        @contextlib.contextmanager
        def denied(_kind):
            raise Denied('private reader detail')
            yield
        reader=types.SimpleNamespace(namespace=denied)
        engine=M.DatabasePaths(types.SimpleNamespace(Rejected=Denied),None,types.SimpleNamespace(StoragePaths=lambda _files:reader))
        with patch.object(engine,'registered',return_value=True),self.assertRaisesRegex(ValueError,'^DATABASE_STORAGE_REJECTED$'):
            engine.usage()

    def test_percentage_matches_df_ceiling_and_reserved_block_semantics(self):
        for blocks,free,available,expected in [(100,100,95,0),(100,99,94,2),(100,0,0,100),(100,100,0,100)]:
            facts=types.SimpleNamespace(f_frsize=4096,f_blocks=blocks,f_bfree=free,f_bavail=available)
            with patch.object(M.os,'fstatvfs',return_value=facts):
                value=M.DatabasePaths.capacity(5)
            self.assertEqual(expected,value['usedPercent']);self.assertEqual(available*4096,value['availableBytes'])

    def test_invalid_capacity_facts_fail_closed(self):
        for change in [dict(f_frsize=0),dict(f_blocks=0),dict(f_bavail=-1),dict(f_bavail=101),dict(f_bfree=101)]:
            facts=dict(f_frsize=4096,f_blocks=100,f_bfree=90,f_bavail=80);facts.update(change)
            with patch.object(M.os,'fstatvfs',return_value=types.SimpleNamespace(**facts)),self.assertRaises(ValueError):
                M.DatabasePaths.capacity(5)

    def test_capacity_uses_the_open_directory_after_its_name_disappears(self):
        with tempfile.TemporaryDirectory() as temporary:
            root=Path(temporary)/'original';root.mkdir();fd=os.open(root,os.O_RDONLY|os.O_DIRECTORY)
            try:
                before=M.DatabasePaths.capacity(fd);root.rename(root.with_name('held'))
                self.assertEqual(before,M.DatabasePaths.capacity(fd));self.assertFalse(root.exists())
            finally:os.close(fd)

    def test_agent_scope_follows_only_fixed_cli_and_resets_previous_paths(self):
        for root in ['/data/DockerData','/srv/panel/persistent.v1']:
            result=subprocess.CompletedProcess([],0,'WHALEDECK_DATABASE_BACKUP_ROOT\t'+root+'\n','')
            with patch.object(P.subprocess,'run',return_value=result) as invoke:
                text=P.agent_sandbox(dict(dataRoot='/srv/panel/managed'))
            self.assertEqual(['/usr/bin/python3','-B','-I','/usr/local/libexec/whaledeck-database-paths.py','environment'],invoke.call_args.args[0])
            self.assertIn('ReadWritePaths=\nReadWritePaths=',text)
            self.assertIn('/srv/panel/managed/apps '+root+' /etc/docker',text)
            self.assertEqual(root=='/data/DockerData','/data/DockerData' in text)

    def test_agent_scope_rejects_failed_duplicate_or_injected_output(self):
        for output in ['', 'FOREIGN\t/srv/panel/data\n','WHALEDECK_DATABASE_BACKUP_ROOT\t/srv/a\nWHALEDECK_DATABASE_BACKUP_ROOT\t/srv/b\n',
                       'WHALEDECK_DATABASE_BACKUP_ROOT\t/srv/a /etc\n','WHALEDECK_DATABASE_BACKUP_ROOT\t/srv/../etc\n',
                       'WHALEDECK_DATABASE_BACKUP_ROOT\t/\n']:
            with patch.object(P.subprocess,'run',return_value=subprocess.CompletedProcess([],0,output,'')),self.assertRaises(P.Rejected):
                P.agent_sandbox(dict(dataRoot='/srv/managed/data'))
        with patch.object(P.subprocess,'run',side_effect=subprocess.CalledProcessError(2,[])),self.assertRaises(subprocess.CalledProcessError):
            P.agent_sandbox(dict(dataRoot='/srv/managed/data'))

    def test_backup_threshold_cli_failure_or_invalid_usage_prevents_any_database_script(self):
        text=(ROOT/'deploy/host/whaledeck-privileged').read_text();block=text.split('  database-backup)\n',1)[1].split('\n    ;;',1)[0]
        with tempfile.TemporaryDirectory() as temporary:
            directory=Path(temporary);engine=directory/'postgres/scripts';engine.mkdir(parents=True)
            for name in ['backup.sh','verify-backup.sh']:
                p=engine/name;p.write_text('#!/bin/sh\ntouch "$CALLED"\n');p.chmod(0o700)
            cli='import os,sys;print(os.environ["USAGE"]);sys.exit(int(os.environ["STATUS"]))'
            block=block.replace('/usr/bin/python3 -B -I /usr/local/libexec/whaledeck-database-paths.py usage','"$PYTHON" -c '+shlex.quote(cli))
            script='set -Eeuo pipefail\nload_repository_paths() { approved_repository="$REPOSITORY"; }\n'+block
            for usage,status,expected in [('85',0,75),('100',0,75),('bad',0,2),('1\n2',0,2),('1',2,2)]:
                marker=directory/'called';env={**os.environ,'PYTHON':sys.executable,'USAGE':usage,'STATUS':str(status),'REPOSITORY':str(directory),'CALLED':str(marker)}
                result=subprocess.run(['bash','-c',script,'helper','database-backup','postgres','run','85','14','5','false'],capture_output=True,text=True,env=env,timeout=5)
                self.assertEqual(expected,result.returncode,result.stderr);self.assertFalse(marker.exists())

    def test_real_diagnostic_archive_keeps_existing_members_with_registered_storage_content(self):
        text=(ROOT/'deploy/host/whaledeck-privileged').read_text()
        block=text.split('  platform-diagnostic-bundle-host)\n',1)[1].split('\n    ;;',1)[0]
        with tempfile.TemporaryDirectory() as temporary:
            folder=Path(temporary);storage=dict(storage=[dict(domain='backup',path='/srv/portable/persistent.v1',mode='local-retention',usedPercent=7)])
            block=block.replace('diagnostics_root=/var/lib/whaledeck-agent/diagnostics','diagnostics_root="$DIAGNOSTICS"')
            block=block.replace('/usr/bin/install -d -o root -g whaledeck -m 0750','/usr/bin/install -d -m 0750')
            block=block.replace('/usr/bin/chown root:whaledeck','/usr/bin/true')
            block=block.replace('/usr/bin/python3 -B -I /usr/local/libexec/whaledeck-database-paths.py diagnostics',
                                '"$PYTHON" -c '+shlex.quote('import json;print('+repr(json.dumps(storage))+')'))
            for command,body in [('/usr/bin/hostname','print("qa-host")'),('/usr/bin/systemctl','print("active")'),
                                 ('/usr/bin/docker','print("{}")'),('/usr/bin/journalctl','print("safe bounded error\\npassword=synthetic-must-be-redacted")')]:
                block=block.replace(command,'"$PYTHON" -c '+shlex.quote(body))
            script='set -Eeuo pipefail\nload_repository_paths() { approved_source="$DIAGNOSTICS"; approved_repository="$DIAGNOSTICS"; }\n'+block
            result=subprocess.run(['bash','-c',script,'helper','platform-diagnostic-bundle-host'],capture_output=True,text=True,
                                  env={**os.environ,'DIAGNOSTICS':str(folder/'diagnostics'),'PYTHON':sys.executable},timeout=10)
            self.assertEqual(0,result.returncode,result.stderr);receipt=json.loads(result.stdout)
            archive=folder/'diagnostics'/(receipt['bundleId']+'.tar.gz')
            self.assertEqual(archive.stat().st_size,receipt['sizeBytes']);self.assertLessEqual(receipt['sizeBytes'],10*1024**2)
            with tarfile.open(archive) as bundle:
                required={'metadata.json','kernel.txt','storage.txt','services.txt','containers.jsonl','docker-version.json','recent-errors.txt'}
                self.assertTrue(required<={name.removeprefix('./') for name in bundle.getnames()})
                self.assertEqual(storage,json.load(bundle.extractfile('./storage.txt')))
                self.assertEqual('safe bounded error\n',bundle.extractfile('./recent-errors.txt').read().decode())


if __name__=='__main__':unittest.main()
