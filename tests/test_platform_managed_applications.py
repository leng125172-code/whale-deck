"""Real filesystem checks for private parent creation and legacy migration."""
from contextlib import contextmanager
import os
from pathlib import Path
import runpy
import shutil
import stat
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]
MODULE = runpy.run_path(str(ROOT / 'deploy/host/prepare-managed-applications.py'))


class ManagedApplicationParentTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.data = Path(self.temporary.name)
        self.parent = self.data / 'WhaleDeck'
        self.uid, self.gid = os.getuid(), os.getgid()

    def prepare(self, **kwargs):
        with self.open_data() as fd:
            return MODULE['prepare'](fd, self.uid, self.gid, expected_owner=self.uid, **kwargs)

    @contextmanager
    def open_data(self):
        fd = os.open(self.data, MODULE['DIRECTORY'])
        try:
            yield fd
        finally:
            os.close(fd)

    def test_new_ancestor_is_traversable_under_private_umask_without_rewriting_existing_directory(self):
        mask = os.umask(0o077)
        try:
            with self.open_data() as parent:
                child = MODULE['open_or_create_ancestor'](parent, 'created')
                try: self.assertEqual(0o755, stat.S_IMODE(os.fstat(child).st_mode))
                finally: os.close(child)
                (self.data / 'created').chmod(0o700)
                child = MODULE['open_or_create_ancestor'](parent, 'created')
                try: self.assertEqual(0o700, stat.S_IMODE(os.fstat(child).st_mode))
                finally: os.close(child)
        finally: os.umask(mask)

    def test_ancestor_symlink_is_never_followed(self):
        (self.data / 'alias').symlink_to(self.data, target_is_directory=True)
        with self.open_data() as parent, self.assertRaises(OSError):
            MODULE['open_or_create_ancestor'](parent, 'alias')

    def test_new_parent_gets_only_group_search_under_private_umask(self):
        mask = os.umask(0o077)
        try:
            result = self.prepare()
        finally:
            os.umask(mask)
        self.assertTrue(result['createdParent'])
        self.assertEqual(stat.S_IMODE(self.parent.stat().st_mode), 0o710)
        self.assertEqual(stat.S_IMODE((self.parent / 'apps').stat().st_mode), 0o750)
        self.assertEqual((self.parent / 'apps').stat().st_uid, self.uid)

    def test_legacy_private_parent_repairs_without_touching_app_data(self):
        app = self.parent / 'apps' / 'purchase-list-generator'
        app.mkdir(parents=True)
        self.parent.chmod(0o700)
        payload = app / 'private.sqlite3'
        payload.write_bytes(b'preserved private data')
        payload.chmod(0o600)
        before = payload.stat()
        result = self.prepare()
        self.assertTrue(result['repairedLegacyParent'])
        self.assertEqual(stat.S_IMODE(self.parent.stat().st_mode), 0o710)
        self.assertEqual(payload.read_bytes(), b'preserved private data')
        self.assertEqual((payload.stat().st_ino, payload.stat().st_mtime_ns, payload.stat().st_mode),
                         (before.st_ino, before.st_mtime_ns, before.st_mode))

    def test_existing_traversable_parent_preserves_mode_and_is_repeatable(self):
        self.parent.mkdir(mode=0o755)
        before = self.parent.stat()
        for _ in range(2):
            result = self.prepare(already_traversable=True)
            self.assertFalse(result['repairedLegacyParent'])
            self.assertFalse(result['createdParent'])
        after = self.parent.stat()
        self.assertEqual((before.st_mode, before.st_uid, before.st_gid), (after.st_mode, after.st_uid, after.st_gid))

    def test_unknown_nontraversable_mode_is_rejected_without_changes(self):
        self.parent.mkdir(mode=0o730)
        self.parent.chmod(0o730)
        before = self.parent.stat()
        with self.assertRaises(ValueError):
            self.prepare()
        self.assertEqual(self.parent.stat().st_mode, before.st_mode)
        self.assertFalse((self.parent / 'apps').exists())

    def test_unknown_owner_is_not_silently_replaced(self):
        self.parent.mkdir(mode=0o700)
        with self.open_data() as fd, self.assertRaises(ValueError):
            MODULE['prepare'](fd, self.uid, self.gid, expected_owner=self.uid + 1)
        self.assertEqual(self.parent.stat().st_uid, self.uid)
        self.assertEqual(stat.S_IMODE(self.parent.stat().st_mode), 0o700)
        self.assertFalse((self.parent / 'apps').exists())

    def test_linked_parent_does_not_change_outside_directory(self):
        outside = self.data / 'outside'
        outside.mkdir(mode=0o700)
        self.parent.symlink_to(outside, target_is_directory=True)
        with self.assertRaises(OSError):
            self.prepare()
        self.assertEqual(stat.S_IMODE(outside.stat().st_mode), 0o700)
        self.assertFalse((outside / 'apps').exists())

    def test_linked_apps_root_is_rejected_before_parent_permission_changes(self):
        self.parent.mkdir(mode=0o700)
        outside = self.data / 'outside'
        outside.mkdir(mode=0o700)
        (self.parent / 'apps').symlink_to(outside, target_is_directory=True)
        with self.assertRaises(OSError):
            self.prepare()
        self.assertEqual(stat.S_IMODE(self.parent.stat().st_mode), 0o700)
        self.assertEqual(stat.S_IMODE(outside.stat().st_mode), 0o700)

    def test_regular_file_parent_is_not_replaced(self):
        self.parent.write_bytes(b'preserve existing file')
        with self.assertRaises(OSError):
            self.prepare()
        self.assertEqual(self.parent.read_bytes(), b'preserve existing file')

    @unittest.skipUnless(shutil.which('setfacl'), 'POSIX ACL tool required')
    def test_custom_nontraversable_acl_is_preserved_and_requires_review(self):
        self.parent.mkdir(mode=0o700)
        subprocess.run(['setfacl', '-m', 'u:65534:---', str(self.parent)], check=True, capture_output=True)
        before = os.getxattr(self.parent, 'system.posix_acl_access')
        with self.assertRaises(ValueError):
            self.prepare()
        self.assertEqual(os.getxattr(self.parent, 'system.posix_acl_access'), before)
        self.assertFalse((self.parent / 'apps').exists())

    @unittest.skipUnless(shutil.which('setfacl'), 'POSIX ACL tool required')
    def test_default_acl_on_legacy_parent_is_not_silently_migrated(self):
        self.parent.mkdir(mode=0o700)
        subprocess.run(['setfacl', '-d', '-m', 'u:65534:rwx', str(self.parent)], check=True, capture_output=True)
        before = os.getxattr(self.parent, 'system.posix_acl_default')
        with self.assertRaises(ValueError):
            self.prepare()
        self.assertEqual(os.getxattr(self.parent, 'system.posix_acl_default'), before)
        self.assertFalse((self.parent / 'apps').exists())

    @unittest.skipUnless(shutil.which('setfacl'), 'POSIX ACL tool required')
    def test_new_reserved_directories_do_not_inherit_unrelated_data_share_acl(self):
        subprocess.run(['setfacl', '-d', '-m', 'u:65534:rwx', str(self.data)], check=True, capture_output=True)
        before = os.getxattr(self.data, 'system.posix_acl_default')
        self.prepare()
        for path in [self.parent, self.parent / 'apps']:
            self.assertFalse(MODULE['ACL_ATTRIBUTES'].intersection(os.listxattr(path)))
        self.assertEqual(os.getxattr(self.data, 'system.posix_acl_default'), before)
        self.assertEqual(stat.S_IMODE(self.parent.stat().st_mode), 0o710)

    def test_nonroot_cli_refuses_the_host_before_storage_writes(self):
        if os.geteuid() == 0:
            self.skipTest('This boundary requires an unprivileged caller')
        result = subprocess.run(['python3', str(ROOT / 'deploy/host/prepare-managed-applications.py')],
                                capture_output=True, text=True, timeout=10)
        self.assertEqual(result.returncode, 1)
        self.assertEqual(result.stderr.strip(), 'Managed application storage preparation requires root.')


if __name__ == '__main__':
    unittest.main()
