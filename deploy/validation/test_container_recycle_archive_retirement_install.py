"""Execute copied helper with a systemd-run double. Never start host units.

Argument/stop contracts are not evidence of effective kernel sandboxing or an
installed RPC. Source installer/validator snippets run only in private temp dirs.
"""
import json
import os
from pathlib import Path
import shlex
import subprocess
import tempfile
import unittest
import test_file_backups as backup_fixture

HOST=Path(__file__).resolve().parents[1]/'host'
ACTION='container-file-recycle-archive-retirements'
STATE='/var/lib/whaledeck-container-recycle-archive-retirements'
HDD='/data/DockerData/whaledeck/file-backups/container-recycling-v1'
MODULES=('whaledeck-container-recycle-archive-retention.py','whaledeck-container-recycle-archive-retirement-fences.py','whaledeck-container-recycle-archive-retirements.py','whaledeck-container-recycle-archive-retirement-transport.py','whaledeck-container-recycle-retired-history.py','whaledeck-container-recycle-archive-retirement-stop.py')


@unittest.skipUnless(os.name=='posix' and os.geteuid()==0,'isolated Linux root required')
class RetirementHelperContractTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix='retirement-helper-contract-');self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name);self.calls=self.root/'calls.jsonl'
        run=self.root/'systemd-run';run.write_text('''#!/usr/bin/python3
import json,os,subprocess,sys
args=sys.argv[1:]
open(os.environ['QA_CALLS'],'a').write(json.dumps(dict(command='run',args=args))+'\\n')
if any(arg.startswith('--unit=whaledeck-file-backup-paths-') for arg in args):
    expected=['/usr/bin/python3','-B','-I',os.environ['QA_BACKUP_READER'],'--environment']
    assert args[-5:]==expected
    # Execute the existing private registry fixture. The read-only preflight
    # must not consume the packet reserved for the eventual transport unit.
    sys.exit(subprocess.run(expected,stdin=subprocess.DEVNULL).returncode)
print(json.dumps(dict(stdinBytes=len(sys.stdin.buffer.read()),args=args)))
''');run.chmod(0o700)
        # Relocate the real fixed registry reader into this private fixture.
        # No installed helper or host /etc policy is assumed or modified.
        self.managed=self.root/'managed-paths.json'
        self.resources=self.root/'resources.json'
        reader=self.root/'whaledeck-managed-paths.py'
        module=(HOST/'whaledeck-managed-paths.py').read_text()
        for constant,filename in (('CONFIGURATION','managed-paths.json'),('RESOURCES','resources.json'),('FILE_ROOTS','file-roots.json'),('REPOSITORIES','repositories.json')):
            module=module.replace(f"{constant} = Path('/etc/whaledeck/{filename}')",constant+' = Path('+repr(str(self.root/filename))+')')
        reader.write_text(module)
        # Exercise the real fixed backup environment reader against a private
        # legacy HDD-policy fixture; never query the host's installed policy.
        self.backup_fixture=backup_fixture.FileBackupTests();self.backup_fixture.setUp();self.addCleanup(self.backup_fixture.tearDown)
        self.backup_fixture.configuration.chmod(0o600);self.backup_fixture.udev_record.chmod(0o644)
        self.backup_path=str(self.backup_fixture.target)+'/container-recycling-v1'
        file_driver=self.root/'whaledeck-files.py';file_driver.write_bytes((HOST/'whaledeck-files.py').read_bytes())
        backup_reader=self.root/'whaledeck-file-backups.py';backup_source=(HOST/'whaledeck-file-backups.py').read_text()
        for constant,original,value in [('CONFIGURATION','/etc/whaledeck/file-backups.json',str(self.backup_fixture.configuration)),
                                        ('UDEV','/run/udev/data',str(self.backup_fixture.udev)),
                                        ('SYS_DEVICES','/sys/dev/block',str(self.backup_fixture.sys)),
                                        ('MOUNTINFO','/proc/self/mountinfo',str(self.backup_fixture.mountinfo)),
                                        ('DATABASE_CONFIGURATION','/etc/database-platform/storage-layout.json',str(self.root/'unused-database-registration')),
                                        ('DATABASE_HELPER','/usr/local/libexec/database-platform-storage-layout.py',str(self.root/'unused-database-helper'))]:
            backup_source=backup_source.replace(constant+' = '+repr(original),constant+' = '+repr(value))
        backup_source=backup_source.replace("FILE_DRIVER = Path('/usr/local/libexec/whaledeck-files.py')",'FILE_DRIVER = Path('+repr(str(file_driver))+')')
        backup_reader.write_text(backup_source)
        self.backup_reader=backup_reader
        source=(HOST/'whaledeck-privileged').read_text().replace('/usr/bin/systemd-run',shlex.quote(str(run)))
        source=source.replace('/usr/local/libexec/whaledeck-managed-paths.py',shlex.quote(str(reader)))
        source=source.replace('/usr/local/libexec/whaledeck-file-backups.py',shlex.quote(str(backup_reader)))
        self.helper=self.root/'helper';self.helper.write_text(source)

    def execute(self,args):
        env=dict(PATH=os.defpath,QA_CALLS=str(self.calls),QA_BACKUP_READER=str(self.backup_reader),WHALEDECK_MANAGED_DATA_ROOT="/unapproved")
        result=subprocess.run(['/bin/bash',str(self.helper),*args],input=b'private-owned-packet\n',capture_output=True,env=env,timeout=5)
        calls=[json.loads(line) for line in self.calls.read_text().splitlines()] if self.calls.exists() else []
        return result,calls

    def test_each_action_has_exact_private_unit_and_minimum_write_paths(self):
        for action in ('plan','reserve','apply','inspect','discard'):
            if self.calls.exists():self.calls.unlink()
            with self.subTest(action=action):
                result,calls=self.execute([ACTION,action,'a'*32]);self.assertEqual(result.returncode,0,result.stderr)
                self.assertEqual(len(calls),2);self.check_preflight(calls[0]);args=calls[1]['args'];self.assertEqual(args[-5:],['/usr/bin/python3','-B','-I','/usr/local/libexec/whaledeck-container-recycle-archive-retirement-transport.py',action])
                self.assertIn('--unit=whaledeck-container-recycle-archive-retirements-'+'a'*32,args)
                rw=next(a.split('=',2)[2] for a in args if a.startswith('--property=ReadWritePaths='))
                self.assertEqual(rw.split(),[] if action=='plan' else [STATE,self.backup_path] if action=='apply' else [STATE])
                self.assertEqual(json.loads(result.stdout)['stdinBytes'],len(b'private-owned-packet\n'))

    def test_bounds_lifecycle_capabilities_and_original_readonly_paths_are_fixed(self):
        result,calls=self.execute([ACTION,'apply','a'*32]);self.assertEqual(result.returncode,0);self.assertEqual(len(calls),2);self.check_preflight(calls[0]);args=calls[1]['args']
        for value in ('Slice=system.slice','ProtectSystem=strict','ProtectHome=yes','PrivateTmp=yes','PrivateDevices=yes','NoNewPrivileges=yes','RestrictSUIDSGID=no','RestrictNamespaces=yes','RestrictAddressFamilies=AF_UNIX','RuntimeMaxSec=130','TimeoutStopSec=5','KillMode=control-group','Restart=no','TasksMax=8','MemoryMax=192M','CPUQuota=50%','LimitNOFILE=128','LimitFSIZE=131072','BindsTo=whaledeck-agent.service','After=whaledeck-agent.service'):
            self.assertIn('--property='+value,args)
        caps=next(a for a in args if a.startswith('--property=CapabilityBoundingSet='));self.assertEqual(caps,'--property=CapabilityBoundingSet=CAP_DAC_READ_SEARCH CAP_SYS_PTRACE')
        ro=next(a.split('=',2)[2].split() for a in args if a.startswith('--property=ReadOnlyPaths='))
        self.assertEqual(ro,['/var/lib/whaledeck-container-recycling','/var/lib/whaledeck-container-recycle-restores/claims','/var/lib/whaledeck-container-recycle-purges','/var/lib/whaledeck-container-recycle-archives','/data/WhaleDeck/apps'])

    def test_custom_registry_changes_only_apps_read_scope_and_missing_registry_refuses(self):
        root='/srv/wd-fixture/data'
        self.managed.write_text(json.dumps(dict(schemaVersion=1,dataRoot=root)));self.managed.chmod(0o600)
        result,calls=self.execute([ACTION,'apply','a'*32]);self.assertEqual(result.returncode,0,result.stderr)
        self.assertEqual(len(calls),2);self.check_preflight(calls[0]);args=calls[1]['args']
        ro=next(a.split('=',2)[2].split() for a in args if a.startswith('--property=ReadOnlyPaths='))
        self.assertEqual(ro[-1],root+'/apps');self.assertNotIn('/data/WhaleDeck/apps',ro)
        rw=next(a.split('=',2)[2].split() for a in args if a.startswith('--property=ReadWritePaths='))
        self.assertEqual(rw,[STATE,self.backup_path])
        self.calls.unlink()
        self.resources.write_text(json.dumps([dict(id='whaledeck.apps',type='ManagedDirectory',path=root+'/apps')]))
        self.resources.chmod(0o600);self.managed.unlink()
        result,calls=self.execute([ACTION,'apply','a'*32]);self.assertEqual(result.returncode,2);self.assertEqual(calls,[])
        self.assertIn(b'MANAGED_PATHS_REJECTED',result.stderr)

    def check_preflight(self,call):
        args=call['args']
        units=[arg for arg in args if arg.startswith('--unit=')]
        self.assertEqual(len(units),1)
        self.assertRegex(units[0],r'^--unit=whaledeck-file-backup-paths-[a-f0-9]{32}$')
        self.assertEqual(args[-5:],['/usr/bin/python3','-B','-I',str(self.backup_reader),'--environment'])
        self.assertFalse(any(arg.startswith('--property=ReadWritePaths=') for arg in args))
        caps=[arg for arg in args if arg.startswith('--property=CapabilityBoundingSet=')]
        self.assertEqual(caps,['--property=CapabilityBoundingSet=CAP_DAC_READ_SEARCH'])
        for value in ('ProtectSystem=strict','ProtectHome=yes','PrivateDevices=yes','NoNewPrivileges=yes','RestrictAddressFamilies=AF_UNIX','RuntimeMaxSec=10','MemoryMax=64M','TasksMax=8','LimitCORE=0'):
            self.assertIn('--property='+value,args)

    def test_missing_backup_policy_refuses_before_starting_transport(self):
        self.backup_fixture.configuration.unlink()
        result,calls=self.execute([ACTION,'apply','a'*32])
        self.assertEqual(2,result.returncode);self.assertEqual(1,len(calls));self.check_preflight(calls[0])
        self.assertIn(b'FILES_BACKUP_CONFIGURATION_FAILED',result.stderr)

    def test_bad_actions_ids_or_argument_counts_start_no_units(self):
        for args in ([ACTION,'shell','a'*32],[ACTION,'apply','A'*32],[ACTION,'apply','../x'],[ACTION,'apply','0'*32],[ACTION+'-stop','0'*32,'b'*32],[ACTION,'apply','a'*32,'extra'],[ACTION+'-stop','a'*32,'B'*32]):
            with self.subTest(args=args):
                result,calls=self.execute(args);self.assertEqual(result.returncode,2);self.assertEqual(calls,[])

    def test_stop_delegates_to_read_only_unit_with_local_ptrace_capability(self):
        result,calls=self.execute([ACTION+'-stop','a'*32,'b'*32])
        self.assertEqual(result.returncode,0,result.stderr)
        self.assertEqual(len(calls),1)
        args=calls[0]['args']
        self.assertEqual(args[-6:],['/usr/bin/python3','-B','-I','/usr/local/libexec/whaledeck-container-recycle-archive-retirement-stop.py','a'*32,'b'*32])
        self.assertIn('--unit=whaledeck-container-recycle-archive-retirements-stop-'+'a'*32,args)
        self.assertIn('--wait',args)
        self.assertNotIn('--pipe',args)
        self.assertFalse(any(a.startswith('--property=ReadWritePaths=') for a in args))
        for value in ('ProtectSystem=strict','NoNewPrivileges=yes','CapabilityBoundingSet=CAP_SYS_PTRACE','RuntimeMaxSec=8','TimeoutStopSec=1','StandardInput=null','StandardOutput=null','StandardError=null'):
            self.assertIn('--property='+value,args)


@unittest.skipUnless(os.name=='posix' and os.geteuid()==0,'isolated Linux root required')
class RetirementInstallFilesystemTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix='retirement-install-owned-');self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name)
        self.lib=self.root/'libexec';self.lib.mkdir();self.originals=[]
        for name in ('whaledeck-container-recycling','whaledeck-container-recycle-restores','whaledeck-container-recycle-purges','whaledeck-container-recycle-archives'):
            path=self.root/'var/lib'/name;path.mkdir(parents=True,mode=0o700);(path/'original.json').write_bytes(b'preserve-original');self.originals.append(path/'original.json')
        (self.root/'var/lib/whaledeck-container-recycle-restores/claims').mkdir(mode=0o700)
        for module in MODULES:(self.root/module).write_bytes(('owned-install-fixture:'+module).encode())
        self.state=self.root/STATE.lstrip('/')

    def fragment(self,validate=False):
        source=(HOST/('validate.sh' if validate else 'install.sh')).read_text()
        if validate:
            part='for retirement_state in '+source.split('for retirement_state in ',1)[1].split('# End independent retirement validation.',1)[0]
            metadata=source[source.index('assert_metadata()'):source.index('\n}\n',source.index('assert_metadata()'))+3]
        else:part='# Provision only the independent retirement registry.'+source.split('# Provision only the independent retirement registry.',1)[1].split('# End independent retirement provisioning.',1)[0];metadata=''
        text='#!/bin/bash\nset -Eeuo pipefail\n'+metadata+'\n'+part
        return text.replace('/var/lib/',str(self.root/'var/lib')+'/').replace('/usr/local/libexec',str(self.lib))

    def run_fragment(self,validate=False):
        script=self.root/('check' if validate else 'provision');script.write_text(self.fragment(validate))
        return subprocess.run(['/bin/bash',str(script)],capture_output=True,timeout=5)

    def preserved(self):self.assertTrue(all(p.read_bytes()==b'preserve-original' for p in self.originals))

    def test_real_temp_install_metadata_hashes_and_validation_keep_originals(self):
        result=self.run_fragment();self.assertEqual(result.returncode,0,result.stderr)
        for directory in (self.state,self.state/'claims'):
            i=directory.stat();self.assertEqual((i.st_uid,i.st_gid,i.st_mode&0o777),(0,0,0o700))
        for module in MODULES:
            target=self.lib/module;i=target.stat();self.assertEqual((i.st_uid,i.st_gid,i.st_mode&0o777,i.st_nlink),(0,0,0o750,1));self.assertEqual(target.read_bytes(),(self.root/module).read_bytes())
        result=self.run_fragment(True);self.assertEqual(result.returncode,0,result.stderr);self.preserved()
        (self.lib/MODULES[0]).write_bytes(b'wrong installed bytes')
        self.assertNotEqual(self.run_fragment(True).returncode,0);self.preserved()

    def test_symlink_or_unknown_ownership_mode_refused_without_repairing(self):
        original=self.originals[0].parent;self.state.symlink_to(original,target_is_directory=True)
        self.assertNotEqual(self.run_fragment().returncode,0);self.assertTrue(self.state.is_symlink());self.preserved()
        self.state.unlink();self.state.mkdir(mode=0o755);self.state.chmod(0o755)
        self.assertNotEqual(self.run_fragment().returncode,0);self.assertEqual(self.state.stat().st_mode&0o777,0o755);self.preserved()

    def test_claim_symlink_and_installed_module_hardlink_are_rejected(self):
        self.state.mkdir(mode=0o700);(self.state/'claims').symlink_to(self.originals[0].parent,target_is_directory=True)
        self.assertNotEqual(self.run_fragment().returncode,0);self.preserved();(self.state/'claims').unlink()
        self.assertEqual(self.run_fragment().returncode,0);os.link(self.lib/MODULES[0],self.root/'extra-link')
        self.assertNotEqual(self.run_fragment(True).returncode,0)
        self.assertNotEqual(self.run_fragment().returncode,0)
        self.assertTrue(os.path.samefile(self.lib/MODULES[0],self.root/'extra-link'));self.preserved()

    def test_directory_or_fifo_cannot_be_installed_or_validated_as_module(self):
        self.assertEqual(self.run_fragment().returncode,0)
        target=self.lib/MODULES[0];target.unlink()
        target.mkdir(mode=0o750)
        self.assertNotEqual(self.run_fragment().returncode,0)
        self.assertNotEqual(self.run_fragment(True).returncode,0)
        self.assertEqual(list(target.iterdir()),[])
        target.rmdir();os.mkfifo(target,0o750)
        self.assertNotEqual(self.run_fragment().returncode,0)
        self.assertNotEqual(self.run_fragment(True).returncode,0);self.preserved()


class RetirementInstallationSourceTests(unittest.TestCase):
    def test_installer_and_validator_cover_six_root_owned_modules_and_own_states(self):
        install=(HOST/'install.sh').read_text();validate=(HOST/'validate.sh').read_text()
        block=install.split('# Provision only the independent retirement registry.',1)[1].split('done\n',3)[0]
        self.assertIn("'700:0:0'",block);self.assertIn(' -ef $retirement_original',block);self.assertNotIn('rm ',block)
        for name in MODULES:self.assertIn(name,install);self.assertIn(name,validate)
        self.assertIn('install -T -o root -g root -m 0750 "$(dirname "$0")/$retirement_module"',install)
        self.assertIn('$(stat -c %h "$retirement_path") == 1',validate);self.assertIn('sha256sum "$retirement_path"',validate)
        for path in (STATE,STATE+'/claims'):self.assertIn(path,install);self.assertIn(path,validate)

    def test_source_preparation_does_not_map_or_advertise_new_rpc(self):
        repo=HOST.parents[1];program=(repo/'src/WhaleDeck.Agent/Program.cs').read_text();caps=(repo/'src/WhaleDeck.Agent/Services/AgentGrpcService.cs').read_text()
        self.assertNotIn('MapGrpcService<ContainerRecycleArchiveRetirementGrpcService>',program)
        self.assertNotIn('"docker.files.recycle.archive.retire"',caps)


if __name__=='__main__':unittest.main()
