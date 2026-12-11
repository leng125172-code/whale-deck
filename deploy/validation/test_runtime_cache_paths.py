"""Root FD I/O with synthetic mount facts; native mount/reboot QA is separate."""
import copy
import os
from pathlib import Path
import stat
import unittest
from unittest.mock import patch
import test_portable_file_backups as fixture
from test_application_storage import load

M = load('whaledeck-runtime-cache-paths.py')
D = load('whaledeck-development-storage.py')
F = fixture.F


@unittest.skipUnless(os.geteuid() == 0, 'requires actual Root ownership and metadata')
class RuntimeCachePathsTests(unittest.TestCase):
    def setUp(self):
        self.fixture = fixture.PortableFileBackupTests(); self.fixture.setUp()
        self.addCleanup(self.fixture.tearDown)
        self.policy = self.fixture.disk / 'runtime-image-cache.json'
        self.legacy = self.fixture.disk / 'legacy-cache'
        profile = self.fixture.profile
        profile['runtimeRoot'] = profile['backupRoot']
        profile['runtime'] = copy.deepcopy(profile['backup'])
        profile['namespaceInodes']['runtime'] = profile['namespaceInodes']['backup']
        self.target = self.fixture.backup / 'whaledeck/development-images'
        for name, value in [('CONFIGURATION', self.policy), ('LEGACY', self.legacy),
                            ('DATABASE_CONFIGURATION', self.fixture.disk / 'registration-present'),
                            ('DATABASE_HELPER', self.fixture.disk / 'unused-helper')]:
            item = patch.object(M, name, value); item.start(); self.addCleanup(item.stop)
        self.driver = D.WorkspaceStorage(F)
        self.engine = M.RuntimeCachePaths(F, self.driver, self.fixture.reader)

    def test_registration_replay_and_check_preserve_policy_and_payload_identity(self):
        self.assertTrue(self.engine.configure())
        value = self.engine.configuration()
        self.assertEqual(str(self.target), value['targetRoot'])
        self.assertEqual(0o700, stat.S_IMODE(self.target.stat().st_mode))
        self.assertEqual(0o600, stat.S_IMODE(self.policy.stat().st_mode))
        payload = self.target / 'private'; payload.write_bytes(b'retained cache content')
        before = self.policy.read_bytes(), self.policy.stat().st_ino, self.policy.stat().st_mtime_ns, payload.stat().st_ino
        self.assertFalse(self.engine.configure()); self.assertFalse(self.engine.configure(check=True))
        with self.engine.directory(read_only=True) as (fd, portable):
            self.assertTrue(portable); self.assertEqual(self.target.stat().st_ino, os.fstat(fd).st_ino)
        self.assertEqual(before, (self.policy.read_bytes(), self.policy.stat().st_ino, self.policy.stat().st_mtime_ns, payload.stat().st_ino))

    def test_missing_and_replaced_target_or_namespace_never_recreate(self):
        self.engine.configure(); before = self.policy.read_bytes()
        for path in [self.target, self.fixture.backup]:
            old = path.with_name(path.name + '-retained'); path.rename(old)
            try:
                with self.assertRaises((OSError, ValueError, F.Rejected)): self.engine.configure()
                self.assertFalse(path.exists())
                path.mkdir(mode=0o700)
                with self.assertRaises((OSError, ValueError, F.Rejected)): self.engine.configure()
                self.assertEqual([], list(path.iterdir())); path.rmdir()
            finally: old.rename(path)
        self.assertEqual(before, self.policy.read_bytes()); self.assertFalse(self.legacy.exists())

    def test_missing_registration_is_not_recreated_by_consumer(self):
        self.engine.configure(); self.policy.unlink()
        with self.assertRaises((OSError, ValueError, F.Rejected)):
            with self.engine.directory(create=True): self.fail('missing registration accepted')
        self.assertFalse(self.policy.exists()); self.assertFalse(self.legacy.exists())

    def test_existing_unregistered_target_and_legacy_cache_require_explicit_root_choice(self):
        for location in [self.legacy, self.target]:
            location.mkdir(parents=True, mode=0o700); original = location / 'retained'
            original.write_bytes(b'keep original bytes'); before = original.stat().st_ino
            with self.assertRaises(ValueError): self.engine.configure()
            self.assertFalse(self.policy.exists()); self.assertEqual(before, original.stat().st_ino)
        self.assertTrue(self.engine.configure(initialize_existing=True))
        self.assertEqual(b'keep original bytes', (self.legacy / 'retained').read_bytes())
        self.assertEqual(b'keep original bytes', (self.target / 'retained').read_bytes())

    def test_metadata_tampering_and_wrong_device_refuse_without_rewrite(self):
        self.engine.configure(); original = self.policy.read_bytes()
        import json
        value = json.loads(original)
        for changes in [dict(targetInode=True), dict(databaseNamespaceInode=True), dict(mode='other'),
                        dict(filesystemUuid='wrong'), dict(targetRoot=str(self.legacy)), dict(extra=1)]:
            self.policy.write_text(json.dumps({**value, **changes}))
            with self.assertRaises((ValueError, F.Rejected)): self.engine.configuration()
        self.policy.write_bytes(original)
        self.fixture.fixture.udev_record.write_text('E:ID_FS_UUID=wrong\nE:ID_FS_USAGE=filesystem\n')
        with self.assertRaises(F.Rejected):
            with self.engine.directory(): self.fail('wrong device accepted')
        self.assertEqual(original, self.policy.read_bytes())

    def test_overlap_refuses_before_creating_target_or_registration(self):
        for managed in [str(self.fixture.backup), str(self.target), str(self.target / 'managed')]:
            with patch.object(F, 'BASE', managed), self.assertRaises(ValueError): self.engine.configure()
            self.assertFalse(self.policy.exists()); self.assertFalse(self.target.exists())

    def test_public_or_foreign_directory_is_not_adopted_or_chmodded(self):
        self.target.mkdir(parents=True, mode=0o755); self.target.chmod(0o755)
        with self.assertRaises(F.Rejected): self.engine.configure()
        self.assertEqual(0o755, stat.S_IMODE(self.target.stat().st_mode))
        self.target.chmod(0o700); os.chown(self.target, 12345, 12345)
        with self.assertRaises(F.Rejected): self.engine.configure()
        self.assertEqual(12345, self.target.stat().st_uid); self.assertFalse(self.policy.exists())

    def test_legacy_initialization_does_not_register_or_create_cache(self):
        with patch.object(M, 'registered', return_value=False):
            self.assertFalse(self.engine.configure()); self.assertFalse(self.engine.configure(check=True))
        self.assertFalse(self.policy.exists()); self.assertFalse(self.legacy.exists())

    def test_legacy_physical_policy_is_checked_before_creation_and_on_read_write(self):
        with patch.object(M, 'registered', return_value=False), \
                patch.object(self.driver, 'require_nvme', side_effect=F.Rejected('WORKSPACE_STORAGE_NVME_REQUIRED')):
            with self.assertRaises(F.Rejected):
                with self.engine.directory(legacy=self.legacy, create=True): self.fail('wrong disk accepted')
            self.assertFalse(self.legacy.exists())
            self.legacy.mkdir(mode=0o700)
            with self.assertRaises(F.Rejected):
                with self.engine.directory(legacy=self.legacy): self.fail('wrong disk accepted')
            with self.engine.directory(legacy=self.legacy, read_only=True) as (_, portable): self.assertFalse(portable)


if __name__ == '__main__': unittest.main()
