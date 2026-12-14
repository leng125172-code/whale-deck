"""Root-owned policy writes in private temporary fixtures; no Docker/service writes.

NSS, image lookup and interface/socket snapshots are explicit controlled inputs.
All ownership, nofollow, link, rename/fsync and private-env bytes use real Linux.
"""
import importlib.util
import ipaddress
import json
import os
from pathlib import Path
import stat
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

PATH = Path(__file__).resolve().parents[1] / 'host/configure-site-runtime.py'
SPEC = importlib.util.spec_from_file_location('site_runtime_install', PATH)
TOOL = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(TOOL)
ALLOCATION = json.dumps([{'address': '127.0.0.1', 'port': 19087}])
PROFILE = json.dumps({'schemaVersion': 1, 'internalPanelOrigin': 'http://127.0.0.1:8080',
    'externalPanelOrigin': 'https://panel.example.test', 'internalAuthority': 'http://127.0.0.1:8081/application/o/whaledeck-internal/',
    'externalAuthority': 'https://identity.example.test/application/o/whaledeck-external/'})
IMAGE = 'sha256:' + 'a' * 64
REFERENCE = 'nginx:1.29-alpine@sha256:' + 'b' * 64


class ContractTests(unittest.TestCase):
    def test_real_kernel_interfaces_include_loopback_without_fixed_interface_names(self):
        self.assertIn(ipaddress.ip_address('127.0.0.1'), TOOL.local_addresses())

    def test_listener_normalization_and_cross_family_wildcards(self):
        actual = TOOL.listeners([{'address': '0:0:0:0:0:0:0:1', 'port': 19088}, {'address': '127.0.0.1', 'port': 19087}])
        self.assertEqual(['127.0.0.1', '::1'], [item['address'] for item in actual])
        for value in ([], [{'address': 'host.example', 'port': 80}], [{'address': '127.0.0.1', 'port': True}],
                [{'address': '::ffff:127.0.0.1', 'port': 8000}], [{'address': 'fe80::1%eth0', 'port': 8000}],
                [{'address': '127.0.0.1', 'port': 0}], [{'address': '127.0.0.1', 'port': 65536}],
                [{'address': '0.0.0.0', 'port': 8080}, {'address': '127.0.0.1', 'port': 8080}],
                [{'address': '127.0.0.1', 'port': 80, 'imageId': IMAGE}]):
            with self.subTest(value=value), self.assertRaises(ValueError): TOOL.listeners(value)

    def test_core_ports_come_from_the_actual_instance_profile(self):
        self.assertEqual({22, 80, 443, 8080, 8081, 8082, 18080, 18081}, TOOL.mandatory_ports(PROFILE))
        with self.assertRaises(ValueError): TOOL.mandatory_ports(PROFILE.replace('"schemaVersion": 1', '"schemaVersion": true'))

    def test_image_lookup_is_local_native_and_does_not_accept_a_mutable_tag(self):
        value={'id':IMAGE,'os':'linux','architecture':'amd64','labels':{'maintainer':'NGINX Docker Maintainers'}}
        with patch.object(TOOL.platform, 'machine', return_value='x86_64'), patch.object(TOOL.subprocess, 'run', return_value=SimpleNamespace(returncode=0, stdout=json.dumps(value).encode())) as run:
            self.assertEqual(IMAGE, TOOL.image_identity(REFERENCE))
            self.assertEqual(IMAGE, TOOL.image_identity('whaledeck-release/site_runtime_image:' + 'a' * 64))
            for reference in ('nginx:latest', IMAGE, 'alpine@sha256:' + 'b' * 64, 'whaledeck-release/site_runtime_image:' + 'b' * 64):
                with self.assertRaises(TOOL.Rejected): TOOL.image_identity(reference)
            self.assertTrue(all(call.args[0][1:3] == ['image', 'inspect'] for call in run.call_args_list))
        with patch.object(TOOL.platform, 'machine', return_value='aarch64'), patch.object(TOOL.subprocess, 'run', return_value=SimpleNamespace(returncode=0, stdout=json.dumps(value).encode())):
            with self.assertRaises(TOOL.Rejected): TOOL.image_identity(REFERENCE)

    def test_gateway_image_is_not_accepted_as_the_separate_website_base(self):
        for labels in ({'com.docker.compose.service':'gateway'},{'org.opencontainers.image.source':'https://github.com/leng125172-code/whale-deck'}):
            value={'id':IMAGE,'os':'linux','architecture':'amd64','labels':labels}
            with patch.object(TOOL.platform,'machine',return_value='x86_64'), patch.object(TOOL.subprocess,'run',return_value=SimpleNamespace(returncode=0,stdout=json.dumps(value).encode())):
                with self.assertRaisesRegex(TOOL.Rejected,'APPLICATION_IMAGE_REFUSED'):TOOL.image_identity(REFERENCE)


@unittest.skipUnless(os.geteuid() == 0, 'Requires real root ownership in disposable Linux or hosted CI.')
class RootPolicyTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='wd-site-policy-'); self.base = Path(self.temp.name)
        self.directory = self.base/'configuration'; self.directory.mkdir(mode=0o750)
        self.directory.chmod(0o750)
        os.chown(self.directory, 0, 52002)
        self.state = self.base/'state'; self.state.mkdir(mode=0o700); os.chown(self.state, 52001, 52002)
        self.source = self.base/'source'; self.source.mkdir(mode=0o700)
        self.profile = self.directory/'site-runtime.json'
        self.profile.write_bytes(b'{"schemaVersion":1,"enabled":false}\n'); self.profile.chmod(0o640)
        self.resources = self.directory/'resources.json'
        self.resources.write_text(json.dumps([{'id': 'whaledeck.sites', 'type': 'SiteHost', 'protectionLevel': 'ControlPlane', 'path': str(self.state), 'allowedActions': ['site-runtime-create', 'site-publish']}]))
        self.resources.chmod(0o640)
        self.environment = self.source/'.env'; self.environment.write_bytes(b'OIDC_CLIENT_SECRET=synthetic-private-value\nWHALEDECK_WEBSITES_ENABLED=false\nOTHER="keep $(literal) `literal`"\n'); self.environment.chmod(0o600)
        self.patches = [patch.object(TOOL, 'DIRECTORY', self.directory), patch.object(TOOL, 'STATE', self.state),
            patch.object(TOOL.pwd, 'getpwnam', return_value=SimpleNamespace(pw_uid=52001, pw_gid=52002)),
            patch.object(TOOL.grp, 'getgrnam', return_value=SimpleNamespace(gr_gid=52002)),
            patch.object(TOOL, 'local_addresses', return_value={ipaddress.ip_address('127.0.0.1'), ipaddress.ip_address('::1')}),
            patch.object(TOOL, 'occupied_ports', return_value={12345}), patch.object(TOOL, 'image_identity', return_value=IMAGE),
            patch.object(TOOL, 'registered_source', return_value=self.source)]
        for item in self.patches: item.start()

    def tearDown(self):
        for item in reversed(self.patches): item.stop()
        self.temp.cleanup()

    def register(self, allocation=ALLOCATION): return TOOL.configure(allocation, REFERENCE, PROFILE)

    def test_actual_root_policy_uses_dynamic_service_identity_and_private_atomic_file(self):
        self.assertTrue(self.register()); value = json.loads(self.profile.read_text())
        self.assertEqual(TOOL.FIELDS, set(value)); self.assertEqual('52001:52002', value['runtimeUser']); self.assertEqual(IMAGE, value['imageId'])
        self.assertEqual(32, len(value['operationId'])); self.assertNotEqual('0'*32, value['operationId'])
        self.assertTrue({22,80,443,8080,8081,18080,18081,12345} <= {item['port'] for item in value['protectedListeners']})
        info = self.profile.stat(); self.assertEqual((0, 52002, 0o640, 1), (info.st_uid, info.st_gid, stat.S_IMODE(info.st_mode), info.st_nlink))
        self.assertEqual(0, len(list(self.state.iterdir())))

    def test_replay_retains_bytes_inode_operation_and_ignores_its_own_live_port(self):
        self.register(); before = self.profile.read_bytes(), self.profile.stat().st_ino
        with patch.object(TOOL, 'occupied_ports', return_value={19087,22,80}): self.assertFalse(self.register())
        self.assertEqual(before, (self.profile.read_bytes(), self.profile.stat().st_ino))

    def test_enabled_policy_cannot_change_listener_image_account_or_add_a_new_operation(self):
        self.register(); before = self.profile.read_bytes()
        with self.assertRaises(TOOL.Rejected): self.register(ALLOCATION.replace('19087', '19088'))
        with patch.object(TOOL, 'image_identity', return_value='sha256:'+'c'*64), self.assertRaises(TOOL.Rejected): self.register()
        with patch.object(TOOL.pwd, 'getpwnam', return_value=SimpleNamespace(pw_uid=52003,pw_gid=52002)), self.assertRaises(TOOL.Rejected): self.register()
        self.assertEqual(before, self.profile.read_bytes())

    def test_protected_local_socket_and_declared_core_ports_refuse_before_profile_write(self):
        before = self.profile.read_bytes()
        for port in (22,80,443,8080,8081,8082,18080,18081,12345):
            with self.subTest(port=port), self.assertRaises(TOOL.Rejected): self.register(ALLOCATION.replace('19087', str(port)))
        self.assertEqual(before, self.profile.read_bytes())

    def test_nonlocal_address_duplicate_json_and_unsafe_state_refuse(self):
        before = self.profile.read_bytes()
        for raw in (ALLOCATION.replace('127.0.0.1','192.0.2.123'), '[{"address":"127.0.0.1","address":"::1","port":19087}]'):
            with self.assertRaises(TOOL.Rejected): self.register(raw)
        self.state.chmod(0o750)
        with self.assertRaises(TOOL.Rejected): self.register()
        self.assertEqual(before, self.profile.read_bytes())

    def test_configuration_parent_must_be_readable_by_the_actual_service_group(self):
        os.chown(self.directory,0,0); before=self.profile.read_bytes()
        with self.assertRaises(TOOL.Rejected): self.register()
        self.assertEqual(before,self.profile.read_bytes())

    def test_registry_unknown_type_or_missing_site_action_refuse(self):
        original = self.resources.read_bytes(); before = self.profile.read_bytes()
        for value in ([], [None], [{'id': 'whaledeck.sites'}], json.loads(original)*2):
            self.resources.write_text(json.dumps(value))
            with self.subTest(value=value), self.assertRaises(TOOL.Rejected): self.register()
        self.assertEqual(before, self.profile.read_bytes())

    def test_boolean_schema_and_numeric_disabled_are_not_adopted(self):
        for value in ({'schemaVersion': True,'enabled':False},{'schemaVersion':1,'enabled':0},{'schemaVersion':1,'enabled':False,'allocation':[]}):
            self.profile.write_text(json.dumps(value)); before = self.profile.read_bytes()
            with self.assertRaises(TOOL.Rejected): self.register()
            self.assertEqual(before, self.profile.read_bytes())

    def test_policy_symlink_and_hardlink_are_rejected_without_touching_the_alias(self):
        target = self.directory/'other'; self.profile.rename(target); self.profile.symlink_to(target)
        before = target.read_bytes()
        with self.assertRaises(OSError): self.register()
        self.profile.unlink(); os.link(target, self.profile)
        with self.assertRaises(TOOL.Rejected): self.register()
        self.assertEqual(before, target.read_bytes())

    def test_parent_alias_is_rejected_even_if_the_leaf_file_is_regular(self):
        alias = self.base/'alias'; alias.symlink_to(self.directory, target_is_directory=True)
        with patch.object(TOOL, 'DIRECTORY', alias), self.assertRaises(OSError): self.register()

    def test_concurrent_profile_edit_refuses_without_overwriting_new_bytes(self):
        original = TOOL.write
        def changed(*args, **kwargs):
            self.profile.write_bytes(b'{"schemaVersion":1,"enabled":false,"changed":true}\n')
            return original(*args, **kwargs)
        with patch.object(TOOL, 'write', side_effect=changed), self.assertRaises(TOOL.Rejected): self.register()
        self.assertIn(b'"changed":true', self.profile.read_bytes())
        self.assertEqual([], list(self.directory.glob('.site-runtime-*')))

    def test_failed_atomic_replace_preserves_the_disabled_profile(self):
        before = self.profile.read_bytes()
        with patch.object(TOOL.os, 'replace', side_effect=OSError('owned QA failure')), self.assertRaises(OSError): self.register()
        self.assertEqual(before, self.profile.read_bytes()); self.assertEqual([], list(self.directory.glob('.site-runtime-*')))

    def test_failure_after_replace_replay_keeps_the_committed_operation(self):
        original = TOOL.os.fsync; count = 0
        def fail_after_replace(fd):
            nonlocal count
            count += 1
            if count == 2: raise OSError('owned QA directory sync failure')
            return original(fd)
        with patch.object(TOOL.os,'fsync',side_effect=fail_after_replace), self.assertRaises(OSError): self.register()
        before = self.profile.read_bytes(); self.assertTrue(json.loads(before)['enabled']); self.assertFalse(self.register()); self.assertEqual(before,self.profile.read_bytes())

    def test_shared_flag_is_explicit_and_preserves_every_other_private_byte_and_owner(self):
        original = self.environment.read_bytes()
        with self.assertRaises(TOOL.Rejected): TOOL.enable_api()
        self.register(); self.assertTrue(TOOL.enable_api())
        self.assertEqual(original.replace(b'WHALEDECK_WEBSITES_ENABLED=false', b'WHALEDECK_WEBSITES_ENABLED=true'), self.environment.read_bytes())
        before = self.environment.read_bytes(), self.environment.stat().st_ino
        self.assertFalse(TOOL.enable_api()); self.assertEqual(before,(self.environment.read_bytes(),self.environment.stat().st_ino))
        self.assertEqual(0o600,stat.S_IMODE(self.environment.stat().st_mode))

    def test_legacy_flag_absent_or_quoted_false_is_changed_only_by_explicit_enable(self):
        self.register()
        for raw, expected in ((b'KEEP=literal',b'KEEP=literal\nWHALEDECK_WEBSITES_ENABLED=true\n'),
                (b'KEEP=literal\r\nWHALEDECK_WEBSITES_ENABLED="false"\r\n',b'KEEP=literal\r\nWHALEDECK_WEBSITES_ENABLED=true\r\n')):
            self.environment.write_bytes(raw); self.assertTrue(TOOL.enable_api()); self.assertEqual(expected,self.environment.read_bytes())

    def test_duplicate_or_unrecognized_flag_is_refused_without_rewriting_secrets(self):
        self.register()
        for raw in (b'KEEP=secret\nWHALEDECK_WEBSITES_ENABLED=false\n export WHALEDECK_WEBSITES_ENABLED=true\n',b'KEEP=secret\nWHALEDECK_WEBSITES_ENABLED=$(not-executed)\n'):
            self.environment.write_bytes(raw)
            with self.assertRaises(TOOL.Rejected): TOOL.enable_api()
            self.assertEqual(raw,self.environment.read_bytes())

    def test_private_environment_alias_and_unsafe_mode_are_refused(self):
        self.register(); self.environment.chmod(0o640)
        with self.assertRaises(TOOL.Rejected): TOOL.enable_api()
        self.environment.chmod(0o600); target=self.source/'other';self.environment.rename(target);self.environment.symlink_to(target)
        with self.assertRaises(OSError): TOOL.enable_api()


if __name__ == '__main__': unittest.main()
