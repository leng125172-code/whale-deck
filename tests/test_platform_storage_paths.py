"""Real openat2/FD paths with synthetic mount and udev records.

The mount namespace cases here are units; real hardened systemd services need
their own native acceptance. These fixtures are not physical device evidence.
"""
import copy
import importlib.util
import json
import os
from pathlib import Path
import stat
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
def load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
    return module

M = load('storage_paths', ROOT / 'deploy/host/whaledeck-storage-paths.py')
F = load('storage_files', ROOT / 'deploy/host/whaledeck-files.py')


class StoragePathsTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='wd-storage-paths-'); self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)
        self.backup = self.folder / 'backup'; self.runtime = self.folder / 'runtime'
        for path in (self.backup, self.runtime): path.mkdir()
        self.target = self.backup / 'whaledeck/file-backups'; self.target.mkdir(parents=True, mode=0o700)
        self.uuid = '11111111-1111-1111-1111-111111111111'
        self.value = {'schemaVersion': 1, 'runtimeRoot': str(self.runtime), 'backupRoot': str(self.backup),
                      'mode': 'local-retention', 'namespaceInodes': {'runtime': self.runtime.stat().st_ino, 'backup': self.backup.stat().st_ino},
                      'runtime': {'mountPoint': str(self.folder), 'filesystemUuid': self.uuid},
                      'backup': {'mountPoint': str(self.folder), 'filesystemUuid': self.uuid}}
        self.udev = self.folder / 'udev'; self.udev.mkdir(mode=0o755); self.udev.chmod(0o755)
        dev = self.target.stat().st_dev; self.device = f'{os.major(dev)}:{os.minor(dev)}'
        self.record = self.udev / ('b' + self.device)
        self.record.write_text('E:ID_FS_UUID=' + self.uuid + '\nE:ID_FS_USAGE=filesystem\n')
        self.record.chmod(0o644)
        self.mountinfo = self.folder / 'mountinfo'
        fd = os.open(self.target, os.O_RDONLY | os.O_DIRECTORY)
        try:
            fdinfo = (Path('/proc/self/fdinfo') / str(fd)).read_text()
            self.mount_id = [line.split()[1] for line in fdinfo.splitlines() if line.startswith('mnt_id:')][0]
        finally: os.close(fd)
        self.row = f'{self.mount_id} 0 {self.device} / {self.folder} rw - ext4 /dev/synthetic rw\n'
        self.mountinfo.write_text(self.row)
        self.engine = M.StoragePaths(F)
        for constant, value in [('OWNER', os.geteuid()), ('UDEV', self.udev), ('MOUNTINFO', self.mountinfo)]:
            item = patch.object(M, constant, value); item.start(); self.addCleanup(item.stop)
        item = patch.object(self.engine, 'profile', side_effect=lambda: copy.deepcopy(self.value)); item.start(); self.addCleanup(item.stop)

    def target_fd(self):
        fd = os.open(self.target, os.O_RDONLY | os.O_DIRECTORY)
        self.addCleanup(os.close, fd); return fd

    def test_same_filesystem_namespace_and_exact_directory_object_are_attested_without_writes(self):
        fd = self.target_fd(); before = self.target.stat()
        self.assertEqual(self.value, self.engine.attest('backup', fd, root=str(self.target), inode=before.st_ino))
        self.assertEqual((before.st_ino, before.st_mode, before.st_uid, before.st_mtime_ns),
                         (self.target.stat().st_ino, self.target.stat().st_mode, self.target.stat().st_uid, self.target.stat().st_mtime_ns))
        self.assertEqual([], list(self.target.iterdir()))

    def test_runtime_and_backup_are_distinct_capabilities_even_on_same_device(self):
        fd = self.target_fd()
        with self.assertRaises(F.Rejected): self.engine.attest('runtime', fd)
        with self.assertRaises(F.Rejected): self.engine.attest('foreign', fd)

    def test_missing_or_replaced_namespace_never_creates_a_fallback(self):
        fd = self.target_fd(); old = self.folder / 'old-backup'; self.backup.rename(old)
        with self.assertRaises((F.Rejected, FileNotFoundError)): self.engine.attest('backup', fd)
        self.assertFalse(self.backup.exists())
        self.backup.mkdir()
        with self.assertRaises(F.Rejected): self.engine.attest('backup', fd)
        self.assertEqual([], list(self.backup.iterdir()))

    def test_replaced_target_inode_and_unapproved_scope_are_refused(self):
        original = self.target.stat().st_ino
        self.target.rename(self.target.with_name('old-target')); self.target.mkdir(mode=0o700)
        with self.assertRaisesRegex(F.Rejected, 'TARGET_CHANGED'):
            self.engine.attest('backup', self.target_fd(), inode=original)
        with self.assertRaises(F.Rejected): self.engine.attest('backup', self.target_fd(), root=str(self.runtime))

    def test_an_unlinked_open_directory_is_not_a_current_target(self):
        fd = self.target_fd(); self.target.rmdir()
        with self.assertRaises(F.Rejected): self.engine.attest('backup', fd)
        self.assertFalse(self.target.exists())

    def test_current_descriptor_must_still_resolve_to_same_object(self):
        fd = self.target_fd(); actual = os.path.samestat
        with patch.object(M.os.path, 'samestat', side_effect=lambda a, b: False if a.st_ino == b.st_ino else actual(a, b)):
            with self.assertRaisesRegex(F.Rejected, 'TARGET_CHANGED'): self.engine.attest('backup', fd)

    def test_missing_duplicate_or_wrong_device_mount_records_are_refused(self):
        fd = self.target_fd()
        for raw in ['', self.row * 2, self.row.replace(self.device, '65535:65535'), self.row.replace(' - ext4 ', ' - tmpfs ')]:
            with self.subTest(raw=raw):
                self.mountinfo.write_text(raw)
                with self.assertRaises(F.Rejected): self.engine.attest('backup', fd)

    def test_uuid_foreign_duplicate_and_unsafe_device_metadata_are_refused(self):
        fd = self.target_fd(); original = self.record.read_bytes()
        for raw in [b'E:ID_FS_UUID=foreign\nE:ID_FS_USAGE=filesystem\n', original * 2,
                    original + b'E:ID_FS_UUID=foreign\n', b'x' * 65537]:
            with self.subTest(raw=raw[:80]):
                self.record.write_bytes(raw)
                with self.assertRaises(F.Rejected): self.engine.attest('backup', fd)
        self.record.write_bytes(original); self.record.chmod(0o666)
        with self.assertRaises(F.Rejected): self.engine.attest('backup', fd)

    def test_file_descriptor_mount_id_metadata_is_required_and_bounded(self):
        fake = self.folder / 'fdinfo'; fake.mkdir(); fd = self.target_fd()
        with patch.object(M, 'FDINFO', fake):
            for content in ['mnt_id: 1\nmnt_id: 2\n', 'foreign: 1\n', 'x' * 4097]:
                (fake / str(fd)).write_text(content)
                with self.assertRaises(F.Rejected): self.engine.mount_entry(fd)

    def test_mount_and_fdinfo_streams_use_read_limits(self):
        self.mountinfo.write_bytes(b'x' * (1024 * 1024 + 1))
        with self.assertRaises(F.Rejected): self.engine.attest('backup', self.target_fd())

    def test_correct_systemd_bind_subtree_is_accepted_and_wrong_same_device_subtree_is_refused(self):
        fd = self.target_fd(); relative = '/backup/whaledeck/file-backups'
        for source, good in [(relative, True), ('/foreign/file-backups', False), ('/', False)]:
            with self.subTest(source=source), patch.object(self.engine, 'mount_entry', return_value=(self.device, source, str(self.target))):
                if good: self.engine.attest_mount(self.value, 'backup', fd, str(self.target))
                else:
                    with self.assertRaises(F.Rejected): self.engine.attest_mount(self.value, 'backup', fd, str(self.target))

    def test_root_filesystem_registration_and_exact_scoped_bind_are_supported(self):
        fd = self.target_fd(); value = copy.deepcopy(self.value); value['backup']['mountPoint'] = '/'
        with patch.object(self.engine, 'mount_entry', return_value=(self.device, str(self.target), str(self.target))):
            self.engine.attest_mount(value, 'backup', fd, str(self.target))

    def test_read_only_parent_does_not_disable_the_exact_writable_child(self):
        fd = self.target_fd(); original = os.fstatvfs
        def flags(descriptor):
            value = original(descriptor)
            return type('Flags', (), {'f_flag': value.f_flag | (os.ST_RDONLY if Path(os.readlink('/proc/self/fd/' + str(descriptor))) == self.backup else 0)})()
        with patch.object(M.os, 'fstatvfs', side_effect=flags): self.engine.attest('backup', fd)
        with patch.object(M.os, 'fstatvfs', return_value=type('Flags', (), {'f_flag': os.ST_RDONLY})()):
            with self.assertRaisesRegex(F.Rejected, 'READ_ONLY'): self.engine.attest('backup', fd)
            self.engine.attest('backup', fd, read_only=True)


class InstalledStorageReaderTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='wd-installed-storage-reader-'); self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name); self.helper = self.folder / 'database-platform-storage-layout.py'
        self.helper.write_text('def profile(): return {"schemaVersion": 1}\ndef is_ready(value): return True\n')
        self.helper.chmod(0o644); self.engine = M.StoragePaths(F)
        for constant, value in [('OWNER', os.geteuid()), ('DATABASE_HELPER', self.helper)]:
            item = patch.object(M, constant, value); item.start(); self.addCleanup(item.stop)

    def test_fixed_trusted_helper_reads_profile_and_creates_no_bytecode(self):
        self.assertEqual({'schemaVersion': 1}, self.engine.profile())
        self.assertEqual([], list(self.folder.glob('__pycache__')))
        self.assertEqual({'schemaVersion': 1}, self.engine.profile())

    def test_helper_change_during_one_reader_lifetime_is_refused(self):
        self.engine.profile(); self.helper.write_text('raise RuntimeError("must not execute replacement")\n')
        with self.assertRaisesRegex(F.Rejected, 'TARGET_CHANGED'): self.engine.profile()

    def test_symlink_hardlink_unsafe_owner_and_oversized_helpers_are_refused(self):
        original = self.helper.read_bytes()
        self.helper.chmod(0o666)
        with self.assertRaises(F.Rejected): self.engine.profile()
        self.helper.chmod(0o644); os.link(self.helper, self.folder / 'hardlink')
        with self.assertRaises(F.Rejected): self.engine.profile()
        (self.folder / 'hardlink').unlink(); self.helper.unlink(); self.helper.symlink_to(self.folder / 'absent')
        with self.assertRaises((F.Rejected, OSError)): self.engine.profile()
        self.helper.unlink(); self.helper.write_bytes(b'x' * 131073); self.helper.chmod(0o644)
        with self.assertRaises(F.Rejected): self.engine.profile()
        self.helper.write_bytes(original)
        with patch.object(M, 'OWNER', os.geteuid() + 1), self.assertRaises(F.Rejected): self.engine.profile()

    def test_missing_or_unprepared_registration_is_not_a_legacy_fallback(self):
        for value in ['None', '{"schemaVersion": 1}']:
            self.helper.write_text('def profile(): return ' + value + '\ndef is_ready(value): return False\n')
            with self.assertRaisesRegex(F.Rejected, 'CONFIGURATION_INVALID'): M.StoragePaths(F).profile()


if __name__ == '__main__': unittest.main()
