"""Root file I/O against private namespace/mount fixtures, not physical storage.

Actual database registration and hardened systemd mount proofs are separate
native gates. Legacy policy tests retain the physical HDD requirement.
"""
import copy
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import stat
import unittest
from unittest.mock import patch
import test_file_backups as common

SPEC = importlib.util.spec_from_file_location('portable_storage_reader', Path(__file__).resolve().parents[1] / 'host/whaledeck-storage-paths.py')
STORAGE = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(STORAGE)
F, B, I = common.driver, common.backups, common.installer


@unittest.skipUnless(os.geteuid() == 0, 'requires real Root file ownership and modes')
class PortableFileBackupTests(unittest.TestCase):
    def setUp(self):
        self.fixture = common.FileBackupTests(); self.fixture.setUp()
        self.root, self.disk, self.policy = self.fixture.root, self.fixture.disk, self.fixture.configuration
        self.policy.unlink(); self.fixture.target.rmdir()
        self.backup = self.disk / 'payload'; self.backup.mkdir(mode=0o755)
        self.target = self.backup / 'whaledeck/file-backups'
        self.profile = {'schemaVersion': 1, 'mode': 'local-retention', 'backupRoot': str(self.backup),
                        'backup': {'mountPoint': str(self.disk), 'filesystemUuid': self.fixture.uuid},
                        'namespaceInodes': {'backup': self.backup.stat().st_ino}}
        self.reader = STORAGE.StoragePaths(F)
        fd = os.open(self.backup, os.O_RDONLY | os.O_DIRECTORY)
        try:
            rows = Path('/proc/self/fdinfo', str(fd)).read_text().splitlines()
            mount_id = [row.split()[1] for row in rows if row.startswith('mnt_id:')][0]
        finally: os.close(fd)
        self.fixture.mountinfo.write_text(f'{mount_id} 0 {self.fixture.device} / {self.disk} rw - ext4 /dev/synthetic rw\n')
        self.fixture.udev.chmod(0o755); self.fixture.udev_record.chmod(0o644)
        self.fixture.rotational.write_bytes(b'0\n')  # No physical HDD assertion for this explicit mode.
        self.patches = [patch.object(STORAGE, 'MOUNTINFO', self.fixture.mountinfo), patch.object(STORAGE, 'UDEV', self.fixture.udev),
                        patch.object(self.reader, 'profile', side_effect=lambda: copy.deepcopy(self.profile)),
                        patch.object(B.FileBackups, 'storage', return_value=self.reader),
                        patch.object(I, 'DATABASE_CONFIGURATION', self.disk / 'registration-present'),
                        patch.object(I, 'DATABASE_HELPER', self.disk / 'unused-helper'),
                        patch.object(I, 'load', side_effect=lambda name, path: F if name.endswith('_driver') else STORAGE if name.endswith('_storage') else B)]
        (self.disk / 'registration-present').write_text('fixture-presence-only')
        for item in self.patches: item.start()
        self.engine = B.FileBackups(F)

    def tearDown(self):
        for item in reversed(self.patches): item.stop()
        self.fixture.tearDown()

    def install(self, *, check=False): I.configure(check=check)

    def test_fresh_policy_uses_registered_namespace_and_pins_both_history_domains(self):
        self.install(); value = self.engine.configuration()
        self.assertEqual(2, value['schemaVersion']); self.assertEqual('local-retention', value['mode'])
        self.assertEqual(str(self.target), self.engine.location(value))
        self.assertEqual(self.backup.stat().st_ino, value['databaseNamespaceInode'])
        self.assertEqual({'target': self.target.stat().st_ino, 'container-files-v1': (self.target / 'container-files-v1').stat().st_ino}, value['directoryInodes'])
        self.assertEqual(0o600, stat.S_IMODE(self.policy.stat().st_mode))
        self.assertEqual(0o700, stat.S_IMODE(self.target.stat().st_mode))

    def test_repeat_and_check_preserve_policy_directories_and_private_contents(self):
        self.install(); before = (self.policy.read_bytes(), self.policy.stat().st_ino, self.policy.stat().st_mtime_ns,
                                  self.target.stat().st_ino, (self.target / 'container-files-v1').stat().st_ino)
        self.install(); self.install(check=True)
        self.assertEqual(before, (self.policy.read_bytes(), self.policy.stat().st_ino, self.policy.stat().st_mtime_ns,
                                  self.target.stat().st_ino, (self.target / 'container-files-v1').stat().st_ino))

    def test_real_binary_backup_and_replay_do_not_require_rotational_storage(self):
        self.install(); content = bytes(range(256)) * 257; request = self.fixture.source(content)
        source = os.open(self.root, os.O_RDONLY | os.O_DIRECTORY)
        try:
            first = self.engine.ensure(request, source, request['path'])
            capture = self.target / (request['operationId'] + '.data'); before = capture.stat()
            self.assertEqual(content, capture.read_bytes()); self.assertFalse(first['differentSourceDevice'])
            self.assertEqual(first, self.engine.ensure(request, source, request['path']))
            self.assertEqual(before.st_ino, capture.stat().st_ino)
        finally: os.close(source)

    def test_missing_namespace_refuses_install_without_fallback_or_policy_changes(self):
        self.install(); before = self.policy.read_bytes(); self.backup.rename(self.disk / 'retained-payload')
        with self.assertRaises((OSError, F.Rejected)): self.install()
        self.assertFalse(self.backup.exists()); self.assertEqual(before, self.policy.read_bytes())

    def test_lost_or_replaced_prepared_history_domains_are_never_recreated(self):
        self.install(); before = self.policy.read_bytes()
        for path in [self.target / 'container-files-v1', self.target]:
            old = path.with_name(path.name + '-saved'); path.rename(old)
            try:
                with self.assertRaises((OSError, F.Rejected)): self.install()
                self.assertFalse(path.exists())
                path.mkdir(mode=0o700)
                with self.assertRaises(F.Rejected): self.install()
                self.assertEqual([], list(path.iterdir())); path.rmdir()
            finally: old.rename(path)
        self.assertEqual(before, self.policy.read_bytes())

    def test_missing_mount_or_wrong_uuid_refuses_before_creating_directories(self):
        for path, bad in [(self.fixture.mountinfo, b''), (self.fixture.udev_record, b'E:ID_FS_UUID=foreign\nE:ID_FS_USAGE=filesystem\n')]:
            original = path.read_bytes(); path.write_bytes(bad)
            try:
                with self.assertRaises(F.Rejected): self.install()
                self.assertFalse(self.policy.exists()); self.assertFalse((self.backup / 'whaledeck').exists())
            finally: path.write_bytes(original)

    def test_existing_unregistered_history_is_preserved_and_requires_explicit_recovery(self):
        self.target.mkdir(parents=True, mode=0o700)
        original = self.target / 'existing.data'; original.write_bytes(b'retained history')
        before = (original.read_bytes(), original.stat().st_ino)
        with self.assertRaisesRegex(RuntimeError, 'INITIALIZATION_REQUIRED'): self.install()
        self.assertFalse(self.policy.exists()); self.assertFalse((self.target / 'container-files-v1').exists())
        self.assertEqual(before, (original.read_bytes(), original.stat().st_ino))

    def test_namespace_symlink_never_writes_into_foreign_directory(self):
        outside = self.disk / 'outside'; outside.mkdir(mode=0o700)
        (self.backup / 'whaledeck').symlink_to(outside, target_is_directory=True)
        with self.assertRaises((OSError, F.Rejected)): self.install()
        self.assertFalse(self.policy.exists()); self.assertEqual([], list(outside.iterdir()))

    def test_managed_root_overlap_refuses_before_any_history_directory_or_policy(self):
        for managed in [str(self.backup), str(self.target), str(self.target / 'managed-files')]:
            with self.subTest(managed=managed), patch.object(F, 'BASE', managed):
                with self.assertRaisesRegex(F.Rejected, 'CONFIGURATION_INVALID'): self.install()
                self.assertFalse(self.policy.exists())
                self.assertFalse((self.backup / 'whaledeck').exists())

    def test_policy_cannot_change_registered_root_mode_uuid_or_directory_identity(self):
        self.install(); original = self.policy.read_bytes(); value = json.loads(original)
        cases = [dict(value, databaseNamespaceRoot=str(self.disk / 'foreign')), dict(value, mode='separate-filesystems'),
                 dict(value, filesystemUuid='22222222-2222-2222-2222-222222222222'), dict(value, databaseNamespaceInode=True),
                 dict(value, directoryInodes={**value['directoryInodes'], 'target': True})]
        for changed in cases:
            self.policy.write_text(json.dumps(changed))
            with self.assertRaises(F.Rejected): self.engine.configuration()
            self.assertEqual(changed, json.loads(self.policy.read_text()))
        self.policy.write_bytes(original)

    def test_lost_registration_never_adopts_existing_history(self):
        self.install(); (self.target / 'history.data').write_bytes(b'keep')
        self.policy.unlink()
        with self.assertRaisesRegex(RuntimeError, 'INITIALIZATION_REQUIRED'): self.install()
        self.assertFalse(self.policy.exists()); self.assertEqual(b'keep', (self.target / 'history.data').read_bytes())

    def test_registered_layout_never_retains_a_conflicting_legacy_target(self):
        old = self.fixture.target; old.mkdir(mode=0o700)
        original = old / 'retained.data'; original.write_bytes(b'old history')
        self.policy.write_text(json.dumps(self.fixture.policy)); self.policy.chmod(0o600)
        before = self.policy.read_bytes(), original.read_bytes(), original.stat().st_ino
        with patch.object(I, 'MOUNT_POINT', str(self.disk)), patch.object(I, 'TARGET_RELATIVE', 'versions'):
            for check in [False, True]:
                with self.assertRaisesRegex(F.Rejected, 'CONFIGURATION_INVALID'): self.install(check=check)
        self.assertEqual(before, (self.policy.read_bytes(), original.read_bytes(), original.stat().st_ino))
        self.assertFalse((self.backup / 'whaledeck').exists())


if __name__ == '__main__': unittest.main()
