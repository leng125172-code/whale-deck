"""Run filesystem cases as root inside an owned container or disposable VM."""
import importlib.util
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('site_maintenance', Path(__file__).resolve().parents[1] / 'host/whaledeck-site-runtime.py')
module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)


def plan():
    return {'SchemaVersion': 1, 'RegistrationSha256': 'a'*64, 'ResourceRegistrySha256': 'b'*64,
            'Plan': {'OperationId': '11111111-1111-4111-8111-111111111111', 'ContainerId': 'c'*64,
                     'NetworkId': 'd'*64, 'TopologySha256': 'e'*64, 'PlanSha256': 'f'*64}, 'ConfirmationSha256': 'a'*64}


class PlanTests(unittest.TestCase):
    def test_exact_confirmation_and_readonly_parse(self):
        value = plan(); raw = json.dumps(value).encode(); self.assertEqual(module.validate(raw, 'a'*64), value)
        self.assertEqual(module.validate(raw, None), value)

    def test_changed_confirmation(self):
        with self.assertRaises(module.Rejected): module.validate(json.dumps(plan()).encode(), 'f'*64)

    def test_unversioned_future_and_boolean(self):
        for version in (0, 2, True, 1.0):
            with self.subTest(version=version):
                value = plan(); value['SchemaVersion'] = version
                with self.assertRaises(module.Rejected): module.validate(json.dumps(value).encode(), None)

    def test_duplicate_fields_in_both_levels(self):
        raw = json.dumps(plan())
        for changed in (raw.replace('"SchemaVersion": 1', '"SchemaVersion": 1, "SchemaVersion": 1'), raw.replace('"Plan": {', '"Plan": {"ContainerId": "'+'a'*64+'",')):
            with self.assertRaises(module.Rejected): module.validate(changed.encode(), None)

    def test_unknown_missing_and_null_fields(self):
        for path, value in [('extra', True), ('Plan', None), ('ConfirmationSha256', None)]:
            changed = plan(); changed[path] = value
            with self.assertRaises(module.Rejected): module.validate(json.dumps(changed).encode(), None)
        changed = plan(); del changed['Plan']['ContainerId']
        with self.assertRaises(module.Rejected): module.validate(json.dumps(changed).encode(), None)

    def test_digest_and_empty_operation_refusals(self):
        for changed in ('A'*64, '../container', None, 42, 'a'*65):
            value = plan(); value['Plan']['ContainerId'] = changed
            with self.assertRaises(module.Rejected): module.validate(json.dumps(value).encode(), None)
        value = plan(); value['Plan']['OperationId'] = '00000000-0000-0000-0000-000000000000'
        with self.assertRaises(module.Rejected): module.validate(json.dumps(value).encode(), None)

    def test_nonroot_refusal_before_command_or_path_access(self):
        with patch.object(module.os, 'geteuid', return_value=12345), patch.object(module, 'require_agent') as called:
            with self.assertRaisesRegex(module.Rejected, 'ROOT_REQUIRED'): module.main(['resume', '--plan', '/root/absent'])
            called.assert_not_called()


class RootFileTests(unittest.TestCase):
    def setUp(self):
        if os.geteuid() != 0: self.fail('Root filesystem tests require an owned root container or VM; do not silently skip.')
        self.temp = tempfile.TemporaryDirectory(prefix='site-maintenance.', dir='/root'); self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name); self.file = self.root / 'plan.json'; self.file.write_text(json.dumps(plan())); self.file.chmod(0o600)

    def test_root_private_input_bytes_are_preserved(self):
        before = self.file.stat(); raw = self.file.read_bytes(); self.assertEqual(module.read_plan(self.file), raw)
        after = self.file.stat(); self.assertEqual((before.st_ino, before.st_mtime_ns, before.st_mode), (after.st_ino, after.st_mtime_ns, after.st_mode))

    def test_alias_is_rejected(self):
        alias = self.root / 'alias'; alias.symlink_to(self.file)
        with self.assertRaises(OSError): module.read_plan(alias)

    def test_parent_alias_is_rejected(self):
        alias = self.root / 'parent'; alias.symlink_to(self.root, target_is_directory=True)
        with self.assertRaises(OSError): module.read_plan(alias / self.file.name)

    def test_hardlink_is_rejected(self):
        os.link(self.file, self.root / 'hardlink')
        with self.assertRaises(module.Rejected): module.read_plan(self.file)

    def test_writable_or_public_input_is_rejected(self):
        for mode in (0o666, 0o644, 0o620):
            self.file.chmod(mode)
            with self.assertRaises(module.Rejected): module.read_plan(self.file)

    def test_wrong_owner_is_rejected(self):
        os.chown(self.file, 12345, 12345)
        with self.assertRaises(module.Rejected): module.read_plan(self.file)

    def test_fifo_and_directory_are_rejected_without_blocking(self):
        fifo = self.root / 'pipe'; os.mkfifo(fifo, 0o600)
        for path in (fifo, self.root):
            with self.assertRaises(module.Rejected): module.read_plan(path)

    def test_untrusted_parent_is_rejected(self):
        self.root.chmod(0o777)
        with self.assertRaises(module.Rejected): module.read_plan(self.file)

    def test_empty_and_oversized_inputs_are_rejected(self):
        for raw in (b'', b'a'*8193):
            self.file.write_bytes(raw)
            with self.assertRaises(module.Rejected): module.read_plan(self.file)


if __name__ == '__main__': unittest.main()
