"""Public address contracts and real private-file/atomic-publication checks."""
import importlib.util
import json
import os
from pathlib import Path
import stat
import subprocess
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('instance_addresses_test', ROOT/'deploy/install/instance-addresses.py')
ADDRESS = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(ADDRESS)


class InstanceAddressTests(unittest.TestCase):
    def profile(self, host='10.32.4.7'):
        return ADDRESS.resolve_profile({'WHALEDECK_INSTALL_HOST': host})

    def test_one_host_profiles_support_ipv4_dns_and_ipv6_without_an_external_network(self):
        with patch.object(ADDRESS, 'discover_install_host', side_effect=AssertionError('No discovery for explicit input')):
            for host in ('10.32.4.7', 'panel.example.test', '[2001:db8::42]'):
                with self.subTest(host=host):
                    profile = self.profile(host)
                    self.assertEqual('http://' + host + ':8080', profile['internalPanelOrigin'])
                    self.assertEqual(profile['internalPanelOrigin'], profile['externalPanelOrigin'])
                    self.assertEqual('http://' + host + ':8081/application/o/whaledeck-internal/', profile['internalAuthority'])
                    self.assertEqual(profile, ADDRESS.profile_from_json(json.dumps(profile)))

    def test_optional_second_host_is_not_a_second_machine_requirement(self):
        profile = ADDRESS.resolve_profile({'WHALEDECK_INSTALL_HOST': '10.32.4.7', 'WHALEDECK_INSTALL_EXTERNAL_HOST': '10.32.4.8'})
        self.assertEqual('http://10.32.4.8:8080', profile['externalPanelOrigin'])
        self.assertEqual('http://10.32.4.8:8081/application/o/whaledeck-external/', profile['externalAuthority'])

    def test_existing_private_addresses_and_all_other_bytes_are_preserved(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)/'.env'; canary = Path(directory)/'must-not-exist'
            source = ("WHALEDECK_OIDC_INTERNAL_AUTHORITY='https://identity.example.test/application/o/whaledeck-internal/'\n"
                      "WHALEDECK_OIDC_EXTERNAL_AUTHORITY='https://identity.example.test/application/o/whaledeck-external/'\n"
                      "WHALEDECK_PANEL_INTERNAL_ORIGIN='https://panel.example.test'\n"
                      "WHALEDECK_PANEL_EXTERNAL_ORIGIN='https://panel.example.test'\n"
                      "WHALEDECK_OIDC_INTERNAL_CLIENT_SECRET='$(touch " + str(canary) + ") SYNTHETIC_PRIVATE'\n")
            path.write_text(source); path.chmod(0o600)
            before = path.stat()
            with patch.object(ADDRESS, 'discover_install_host', side_effect=AssertionError('Existing configuration wins')):
                profile = ADDRESS.resolve_profile({}, path)
                self.assertEqual('https://panel.example.test', profile['internalPanelOrigin'])
                self.assertEqual('https://identity.example.test/application/o/whaledeck-internal/', profile['internalAuthority'])
                with self.assertRaises(ValueError):
                    ADDRESS.resolve_profile({'WHALEDECK_INSTALL_HOST': 'different.example.test'}, path)
            self.assertNotIn('SYNTHETIC_PRIVATE', json.dumps(ADDRESS.public_environment(profile)))
            self.assertEqual(source, path.read_text()); self.assertEqual(before.st_ino, path.stat().st_ino)
            self.assertFalse(canary.exists())

    def test_empty_or_incomplete_existing_configuration_does_not_become_a_fresh_install(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)/'.env'
            for text in ('', 'OTHER=value\n', 'WHALEDECK_OIDC_INTERNAL_AUTHORITY=http://node.test:8081/application/o/whaledeck-internal/\n'):
                path.write_text(text); path.chmod(0o600)
                with self.assertRaises(ValueError): ADDRESS.resolve_profile({'WHALEDECK_INSTALL_HOST': 'new.test'}, path)
                self.assertEqual(text, path.read_text())

    def test_host_flag_checks_the_existing_panel_origin_not_its_separate_identity_host(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)/'.env'
            path.write_text("WHALEDECK_PANEL_INTERNAL_ORIGIN=https://panel.example.test\n"
                            "WHALEDECK_PANEL_EXTERNAL_ORIGIN=https://panel.example.test\n"
                            "WHALEDECK_OIDC_INTERNAL_AUTHORITY=https://identity.example.test/application/o/whaledeck-internal/\n"
                            "WHALEDECK_OIDC_EXTERNAL_AUTHORITY=https://identity.example.test/application/o/whaledeck-external/\n")
            path.chmod(0o600)
            self.assertEqual('https://panel.example.test', ADDRESS.resolve_profile({'WHALEDECK_INSTALL_HOST': 'panel.example.test'}, path)['internalPanelOrigin'])

    def test_exported_profile_cannot_silently_ignore_a_different_explicit_host(self):
        result = subprocess.run(['python3', '-I', str(ROOT/'deploy/install/instance-addresses.py'), 'profile'],
                                env={**os.environ, 'WHALEDECK_INSTANCE_ADDRESS_PROFILE': json.dumps(self.profile()),
                                     'WHALEDECK_INSTALL_HOST': 'different.example.test'}, capture_output=True, text=True)
        self.assertNotEqual(0, result.returncode)
        self.assertIn('Explicit host differs', result.stderr)
        self.assertEqual('', result.stdout)

    def test_shell_wrapper_passes_the_same_contract_and_rotation_skips_setup_and_presentation(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); executable = root/'docker'; log = root/'calls.jsonl'
            executable.write_text('''#!/usr/bin/env python3
import sys,os,json,hashlib
args=sys.argv[1:];env={}
for i,value in enumerate(args[:-1]):
 if value=='-e':
  key,data=args[i+1].split('=',1);env[key]=data
source=sys.stdin.buffer.read() if args[0]=='exec' else b''
row={'operation':args[0],'setup':env.get('WHALEDECK_COMPLETE_SETUP')=='true','rotate':env.get('WHALEDECK_ROTATE_API_TOKEN')=='true','contract':b'def profile_from_json' in source}
if 'WHALEDECK_INSTANCE_ADDRESS_PROFILE' in env:row['profile']=json.loads(env['WHALEDECK_INSTANCE_ADDRESS_PROFILE'])
with open(os.environ['QA_DOCKER_RECORD'],'a') as output:output.write(json.dumps(row)+'\\n')
if args[0]=='inspect':sys.exit(0)
if row['setup']:print('AUTHENTIK_SETUP={"completed":true}');sys.exit(0)
profile=row['profile']
values={'WHALEDECK_OIDC_INTERNAL_AUTHORITY':profile['internalAuthority'],'WHALEDECK_OIDC_EXTERNAL_AUTHORITY':profile['externalAuthority']}
for name in ('INTERNAL','EXTERNAL'):
 values['WHALEDECK_OIDC_'+name+'_CLIENT_ID']='SYNTHETIC_ID_'+name
 values['WHALEDECK_OIDC_'+name+'_CLIENT_SECRET']='SYNTHETIC_PRIVATE_'+name
values['WHALEDECK_AUTHENTIK_API_TOKEN']='SYNTHETIC_PRIVATE_TOKEN'
values['WHALEDECK_AUTHENTIK_ADMIN_GROUP_ID']='834a22d6-46e3-4e57-855a-b95c430360ae'
for key,value in values.items():print(key+"='"+value+"'")
''')
            executable.chmod(0o700)
            profile = self.profile()
            environment = {**os.environ, 'PATH': str(root)+os.pathsep+os.environ['PATH'],
                           'QA_DOCKER_RECORD': str(log), 'WHALEDECK_INSTANCE_ADDRESS_PROFILE': json.dumps(profile)}
            for rotate in (False, True):
                output = root/('rotated.env' if rotate else 'initial.env')
                args = ['bash', str(ROOT/'deploy/install/provision-authentik.sh')]
                args += ['--rotate-token'] if rotate else ['--defer-presentation']
                args.append(str(output))
                result = subprocess.run(args, env=environment, capture_output=True, text=True, timeout=10)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertNotIn('SYNTHETIC_PRIVATE', result.stdout + result.stderr)
                self.assertEqual(0o600, stat.S_IMODE(output.stat().st_mode))
                rows = [json.loads(line) for line in log.read_text().splitlines()]
                provisioning = [row for row in rows if row['operation']=='exec' and not row['setup']][-1]
                self.assertEqual(profile, provisioning['profile']); self.assertTrue(provisioning['contract'])
                self.assertEqual(rotate, provisioning['rotate'])
                self.assertEqual(0 if rotate else 1, sum(row['setup'] for row in rows))
                log.unlink()

    def test_private_input_rejects_links_fifo_broad_permissions_oversize_and_duplicates(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); path = root/'.env'; target = root/'private'
            target.write_text('SYNTHETIC_PRIVATE'); target.chmod(0o600)
            path.symlink_to(target)
            with self.assertRaises(OSError): ADDRESS.read_runtime_addresses(path)
            path.unlink(); os.link(target, path)
            with self.assertRaises(ValueError): ADDRESS.read_runtime_addresses(path)
            path.unlink(); os.mkfifo(path)
            with self.assertRaises(ValueError): ADDRESS.read_runtime_addresses(path)
            path.unlink(); path.write_text(''); path.chmod(0o644)
            with self.assertRaises(ValueError): ADDRESS.read_runtime_addresses(path)
            path.chmod(0o600); path.write_bytes(b'x' * 1048577)
            with self.assertRaises(ValueError): ADDRESS.read_runtime_addresses(path)
            path.write_text('WHALEDECK_OIDC_INTERNAL_AUTHORITY=one\nWHALEDECK_OIDC_INTERNAL_AUTHORITY=two\n')
            with self.assertRaises(ValueError): ADDRESS.read_runtime_addresses(path)

    def test_profile_rejects_ambiguous_shapes_unsafe_components_and_invalid_hosts(self):
        valid = self.profile()
        for value in ({}, [], {**valid, 'schemaVersion': True}, {**valid, 'extra': 'private'},
                      {**valid, 'internalAuthority': 'http://user:private@node.test:8081/application/o/whaledeck-internal/'},
                      {**valid, 'internalPanelOrigin': 'http://node.test:8080/?secret=private'},
                      {**valid, 'externalAuthority': 'http://node.test:8081/application/o/whaledeck-internal/'},
                      {**valid, 'internalPanelOrigin': 'http://node.test:8080#fragment'}):
            with self.subTest(value=value), self.assertRaises(ValueError): ADDRESS.profile_from_json(json.dumps(value))
        for raw in ('{"schemaVersion":1,"schemaVersion":1}', 'x' * 4097):
            with self.assertRaises(ValueError): ADDRESS.profile_from_json(raw)
        for host in ('0.0.0.0', '[::]', '[::ffff:0.0.0.0]', '*', 'http://node.test', 'node.test/path',
                     'node.test.', 'node.test\n', '127.1', '1.2.3.999', '$(touch bad)', '[fe80::1%eth0]'):
            with self.subTest(host=host), self.assertRaises(ValueError): self.profile(host)

    def test_read_only_discovery_excludes_container_loopback_and_chooses_one_physical_source(self):
        interfaces = [{'ifname': 'docker0', 'addr_info': [{'scope': 'global', 'local': '172.18.0.1'}]},
                      {'ifname': 'lo', 'addr_info': [{'scope': 'global', 'local': '127.0.0.1'}]},
                      {'ifname': 'ens3', 'addr_info': [{'scope': 'global', 'local': '10.32.4.7'}]}]
        with patch.object(ADDRESS.subprocess, 'run', return_value=SimpleNamespace(returncode=0, stdout=json.dumps(interfaces).encode())) as execute:
            self.assertEqual('10.32.4.7', ADDRESS.discover_install_host())
            self.assertEqual(['ip', '-j', 'address', 'show', 'up'], execute.call_args.args[0])
            self.assertEqual(1, execute.call_count)

    def test_multiple_addresses_require_a_local_route_source_or_explicit_host(self):
        interfaces = [{'ifname': 'ens3', 'addr_info': [{'scope': 'global', 'local': ip} for ip in ('10.32.4.7', '10.32.4.8')]}]
        replies = [SimpleNamespace(returncode=0, stdout=json.dumps(interfaces).encode()),
                   SimpleNamespace(returncode=0, stdout=b'[{"prefsrc":"10.32.4.8"}]')]
        with patch.object(ADDRESS.subprocess, 'run', side_effect=replies) as execute:
            self.assertEqual('10.32.4.8', ADDRESS.discover_install_host())
            self.assertEqual(['ip', '-j', 'route', 'get', '192.0.2.1'], execute.call_args.args[0])
        with patch.object(ADDRESS.subprocess, 'run', side_effect=[replies[0], SimpleNamespace(returncode=2, stdout=b'')]):
            with self.assertRaisesRegex(ValueError, '--host'): ADDRESS.discover_install_host()

    def test_public_environment_has_consistent_origins_and_explicit_hosts(self):
        with patch.object(ADDRESS.socket, 'gethostname', return_value='another-machine'):
            values = ADDRESS.public_environment(self.profile())
        self.assertEqual('http://10.32.4.7:8081', values['WHALEDECK_AUTHENTIK_URL'])
        self.assertEqual('http://10.32.4.7:8082', values['WHALEDECK_GITLAB_URL'])
        self.assertIn('another-machine.local', values['WHALEDECK_ALLOWED_HOSTS'].split(';'))
        self.assertNotIn('precision', json.dumps(values).lower())
        self.assertNotIn('*', values['WHALEDECK_ALLOWED_HOSTS'])

    def test_real_metadata_publication_is_atomic_idempotent_and_group_read_only(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); profile = self.profile(); kwargs = {'owner': os.getuid(), 'service_gid': os.getgid()}
            self.assertTrue(ADDRESS.install_maintenance_settings(profile, root, **kwargs))
            target = root/'instance-addresses.json'; before = target.read_bytes(); inode = target.stat().st_ino
            self.assertEqual(0o640, stat.S_IMODE(target.stat().st_mode))
            self.assertEqual(profile['internalAuthority'], json.loads(before)['Maintenance']['Oidc']['InternalIssuer'])
            self.assertFalse(ADDRESS.install_maintenance_settings(profile, root, **kwargs))
            self.assertEqual(inode, target.stat().st_ino)
            changed = self.profile('10.32.4.8')
            with patch.object(ADDRESS.os, 'replace', side_effect=OSError('Injected publication failure')):
                with self.assertRaises(OSError): ADDRESS.install_maintenance_settings(changed, root, **kwargs)
            self.assertEqual(before, target.read_bytes()); self.assertEqual([target], list(root.iterdir()))
            self.assertTrue(ADDRESS.install_maintenance_settings(changed, root, **kwargs))
            self.assertEqual(changed['internalAuthority'], json.loads(target.read_text())['Maintenance']['Oidc']['InternalIssuer'])

    def test_unsafe_existing_metadata_is_never_adopted_or_overwritten(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); target = root/'instance-addresses.json'; other = root/'other'
            other.write_text('SYNTHETIC_PRIVATE'); target.symlink_to(other)
            kwargs = {'owner': os.getuid(), 'service_gid': os.getgid()}
            with self.assertRaises(OSError): ADDRESS.install_maintenance_settings(self.profile(), root, **kwargs)
            self.assertEqual('SYNTHETIC_PRIVATE', other.read_text()); target.unlink()
            target.write_text('{"custom":"do not overwrite"}'); target.chmod(0o640)
            with self.assertRaises(ValueError): ADDRESS.install_maintenance_settings(self.profile(), root, **kwargs)
            self.assertEqual('{"custom":"do not overwrite"}', target.read_text())

    def test_generated_provision_source_compiles_and_rejects_bad_profile_before_django(self):
        result = subprocess.run(['python3', '-I', str(ROOT/'deploy/install/instance-addresses.py'), 'provisioning-source',
                                 '--script', str(ROOT/'deploy/install/provision-authentik.py')], capture_output=True, text=True, check=True)
        compile(result.stdout, '<generated-provision>', 'exec')
        with patch.dict(os.environ, {'WHALEDECK_INSTANCE_ADDRESS_PROFILE': '{}'}):
            with self.assertRaises(ValueError): exec(compile(result.stdout, '<generated-provision>', 'exec'), {'__name__': 'contract_test'})


if __name__ == '__main__':
    unittest.main()
