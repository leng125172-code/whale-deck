"""The native bundle QA never relaxes the generic fixture or touches host data."""
import copy
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

PATH = Path(__file__).resolve().parents[1] / 'deploy/validation/installed_bundled_application_fixture.py'
SPEC = importlib.util.spec_from_file_location('bundled_application_qa_test', PATH)
M = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(M)


def running():
    return {'Mounts': [{'Type': 'volume', 'Name': M.PORTABLE.VOLUME,
             'Destination': '/var/lib/purchase-list-generator', 'RW': True},
             {'Type': 'tmpfs', 'Destination': '/tmp', 'RW': True}],
            'HostConfig': {'ReadonlyRootfs': True, 'CapDrop': ['ALL'], 'SecurityOpt': ['no-new-privileges:true'],
                           'Tmpfs': {'/tmp': 'size=16m,mode=1777,nosuid,nodev'}, 'Memory': 384 * 1024**2,
                           'NanoCpus': 1000000000, 'PidsLimit': 64}}


class BundledApplicationFixtureTests(unittest.TestCase):
    def test_cli_refuses_unprivileged_host_before_any_docker_or_context_operation(self):
        if os.geteuid() == 0:
            self.skipTest('Requires an unprivileged caller')
        for action in ['setup', 'inspect', 'write', 'business', 'failure', 'cleanup']:
            with self.subTest(action=action):
                result = subprocess.run([sys.executable, '-B', '-I', str(PATH), action],
                                        capture_output=True, text=True, timeout=5)
                self.assertEqual(1, result.returncode)
                self.assertEqual('', result.stdout)
                self.assertEqual('This fixed fixture is restricted to root inside a disposable QA VM.\n', result.stderr)

    def test_only_fixed_data_volume_and_optional_runtime_tmpfs_are_accepted(self):
        M.require_bundled_mount(running())
        value = running(); value['Mounts'].pop(); M.require_bundled_mount(value)
        for mutation in ['host-bind', 'foreign-volume', 'read-only-data', 'extra-mount', 'foreign-tmpfs', 'duplicate-data']:
            value = running()
            if mutation == 'host-bind': value['Mounts'][0]['Type'] = 'bind'
            if mutation == 'foreign-volume': value['Mounts'][0]['Name'] = 'other'
            if mutation == 'read-only-data': value['Mounts'][0]['RW'] = False
            if mutation == 'extra-mount': value['Mounts'].append({'Type': 'bind', 'Destination': '/host'})
            if mutation == 'foreign-tmpfs': value['Mounts'][1]['Destination'] = '/other'
            if mutation == 'duplicate-data': value['Mounts'][1] = copy.deepcopy(value['Mounts'][0])
            with self.subTest(mutation=mutation), self.assertRaises(ValueError): M.require_bundled_mount(value)

    def test_resource_and_isolation_changes_are_not_counted_as_the_original_template(self):
        for field, wrong in [('ReadonlyRootfs', False), ('CapDrop', []), ('SecurityOpt', []),
                             ('Tmpfs', {}), ('Memory', 0), ('NanoCpus', 0), ('PidsLimit', 0)]:
            value = running(); value['HostConfig'][field] = wrong
            with self.subTest(field=field), self.assertRaises(ValueError): M.require_bundled_mount(value)

    def test_manifest_template_and_update_policy_are_bound_to_the_actual_installation(self):
        identity = {'bundledApplicationId': 'purchase-list-generator', 'templateId': 'bundled-purchase-list-generator',
                    'templateVersion': '1', 'autoUpdate': False, 'displayName': '普通主机页面安装验证'}
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary); manifest = root / 'manifest.json'
            with patch.object(M, 'ORIGINAL_INSPECT', return_value={'actualHttpHealthPassed': True}), \
                 patch.object(M.PORTABLE, 'run', return_value=json.dumps([running()])), \
                 patch.object(M.PORTABLE, 'directory', return_value=root):
                manifest.write_text(json.dumps(identity))
                self.assertTrue(M.inspect()['automaticDataVolumeProven'])
                for field, wrong in [('bundledApplicationId', 'other'), ('templateId', 'custom-oci'),
                                     ('templateVersion', '2'), ('autoUpdate', True), ('displayName', 'portable-host-proof'),
                                     ('displayName', None), ('displayName', '')]:
                    manifest.write_text(json.dumps(dict(identity, **{field: wrong})))
                    with self.subTest(field=field), self.assertRaises(ValueError): M.inspect()


if __name__ == '__main__': unittest.main()
