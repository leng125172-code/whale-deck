"""Actual metadata publication and preservation for the managed data namespace."""
import importlib.util
import json
import os
from pathlib import Path
import stat
import subprocess
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('managed_paths', ROOT / 'deploy/host/whaledeck-managed-paths.py')
M = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(M)


class ManagedPathTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='wd-managed-paths-')
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)
        self.profile = {'schemaVersion': 1, 'dataRoot': '/srv/wd-managed/data'}
        self.configuration = self.folder / 'managed-paths.json'
        self.resources = self.folder / 'resources.json'
        self.file_roots = self.folder / 'file-roots.json'
        self.repositories = self.folder / 'repositories.json'
        self.options = dict(configuration=self.configuration, resources=self.resources,
                            file_roots=self.file_roots, repositories=self.repositories, owner=os.getuid())

    def publish(self, profile=None):
        return M.install(profile or self.profile, service_gid=os.getgid(), **self.options)

    def write(self, path, value):
        path.write_text(json.dumps(value)); path.chmod(0o640)

    def test_fresh_publication_is_private_atomic_and_repeatable(self):
        self.assertTrue(self.publish())
        info = self.configuration.stat()
        self.assertEqual((os.getuid(), os.getgid(), 0o640, 1),
                         (info.st_uid, info.st_gid, stat.S_IMODE(info.st_mode), info.st_nlink))
        self.assertEqual(self.profile, M.resolve(**self.options))
        self.assertFalse(self.publish())
        self.assertEqual(info.st_ino, self.configuration.stat().st_ino)
        self.assertEqual(['managed-paths.json'], [p.name for p in self.folder.iterdir()])

    def test_legacy_absence_is_read_only_and_environment_cannot_retarget(self):
        with patch.dict(os.environ, {'WHALEDECK_MANAGED_DATA_ROOT': '/unapproved/place'}):
            self.assertEqual({'schemaVersion': 1, 'dataRoot': M.LEGACY}, M.resolve(**self.options))
        self.assertEqual([], list(self.folder.iterdir()))

    def test_existing_registration_rejects_new_install_argument_without_writes(self):
        self.publish(); raw = self.configuration.read_bytes(); inode = self.configuration.stat().st_ino
        with self.assertRaisesRegex(M.Rejected, 'MIGRATION_REQUIRED'):
            self.publish(dict(self.profile, dataRoot='/srv/another/data'))
        self.assertEqual((raw, inode), (self.configuration.read_bytes(), self.configuration.stat().st_ino))

    def test_existing_application_resource_cannot_be_silently_moved(self):
        self.write(self.resources, [{'id': 'whaledeck.apps', 'type': 'ManagedDirectory', 'path': M.LEGACY + '/apps'}])
        with self.assertRaisesRegex(M.Rejected, 'MIGRATION_REQUIRED'): self.publish()
        self.assertFalse(self.configuration.exists())
        self.assertTrue(self.publish({'schemaVersion': 1, 'dataRoot': M.LEGACY}))

    def test_lost_custom_registration_requires_same_explicit_repair(self):
        self.publish()
        self.write(self.resources, [{'id': 'whaledeck.apps', 'type': 'ManagedDirectory', 'path': self.profile['dataRoot'] + '/apps'}])
        self.configuration.unlink()
        with self.assertRaisesRegex(M.Rejected, 'MIGRATION_REQUIRED'): M.resolve(**self.options)
        self.assertTrue(self.publish())

    def test_existing_custom_file_roots_are_retained_only_inside_registered_namespace(self):
        policy = [{'id': 'whaledeck.files.shared', 'type': 'FileRoot', 'path': self.profile['dataRoot'] + '/custom',
                   'ownerUid': 12345, 'allowedActions': ['files-list']}]
        self.write(self.file_roots, policy); raw = self.file_roots.read_bytes()
        self.assertTrue(self.publish()); self.assertEqual(raw, self.file_roots.read_bytes())
        policy[0]['path'] = M.LEGACY + '/files'; self.write(self.file_roots, policy)
        with self.assertRaisesRegex(M.Rejected, 'MIGRATION_REQUIRED'): M.resolve(**self.options)

    def test_repository_namespace_overlaps_are_rejected(self):
        for path in [self.profile['dataRoot'], self.profile['dataRoot'] + '/whale-deck', '/srv/wd-managed']:
            with self.subTest(path=path):
                self.write(self.repositories, {'sourceRepository': path, 'databaseRepository': '/srv/repos/database-platform'})
                with self.assertRaisesRegex(M.Rejected, 'REPOSITORY_OVERLAP'): self.publish()
                self.assertFalse(self.configuration.exists())

    def test_schema_unsafe_and_broad_paths_are_rejected_before_publication(self):
        for path in ['/', '/srv', '/data', '/etc/whaledeck', '/home/user/data', '/var/lib/docker/managed',
                     '/var/lib/whaledeck-agent/files', '/data/GitRepos/managed', '/data/DockerData/apps',
                     '/var/lib', '/srv/../data', '/srv//data', '/srv/./data', '/srv/data/',
                     '/srv/a b/data', '/srv/%n/data', '/srv/$HOME/data', '/srv/x\0/data', 'relative/data']:
            with self.subTest(path=path), self.assertRaises(M.Rejected):
                self.publish(dict(self.profile, dataRoot=path))
        for profile in [dict(self.profile, schemaVersion=True), dict(self.profile, extra=1),
                        dict(self.profile, dataRoot=None), []]:
            with self.assertRaises((M.Rejected, TypeError)): M.validate(profile)
        self.assertFalse(self.configuration.exists())

    def test_symlink_hardlink_fifo_and_unsafe_mode_are_rejected(self):
        self.publish(); actual = self.folder / 'actual.json'; self.configuration.rename(actual)
        self.configuration.symlink_to(actual)
        with self.assertRaises(OSError): M.resolve(**self.options)
        self.configuration.unlink(); os.link(actual, self.configuration)
        with self.assertRaisesRegex(M.Rejected, 'METADATA_UNSAFE'): M.resolve(**self.options)
        self.configuration.unlink(); os.mkfifo(self.configuration, 0o600)
        with self.assertRaisesRegex(M.Rejected, 'METADATA_UNSAFE'): M.resolve(**self.options)
        self.configuration.unlink(); actual.rename(self.configuration); self.configuration.chmod(0o666)
        with self.assertRaisesRegex(M.Rejected, 'METADATA_UNSAFE'): M.resolve(**self.options)

    def test_writable_or_aliased_metadata_directory_and_wrong_owner_are_rejected(self):
        self.publish()
        with self.assertRaisesRegex(M.Rejected, 'METADATA_UNSAFE'):
            M.resolve(**dict(self.options, owner=os.getuid() + 1))
        self.folder.chmod(0o777)
        try:
            with self.assertRaisesRegex(M.Rejected, 'METADATA_UNSAFE'): M.resolve(**self.options)
        finally: self.folder.chmod(0o700)
        alias = self.folder / 'alias'; alias.symlink_to(self.folder, target_is_directory=True)
        with self.assertRaisesRegex(M.Rejected, 'METADATA_UNSAFE'):
            M.resolve(**dict(self.options, configuration=alias / self.configuration.name))

    def test_duplicate_oversize_and_conflicting_registry_are_rejected(self):
        self.configuration.write_text('{"schemaVersion":1,"schemaVersion":1}'); self.configuration.chmod(0o640)
        with self.assertRaises(M.Rejected): M.resolve(**self.options)
        self.configuration.write_bytes(b' ' * 65537)
        with self.assertRaises(M.Rejected): M.resolve(**self.options)
        self.configuration.unlink(); self.write(self.resources, [])
        with self.assertRaisesRegex(M.Rejected, 'MIGRATION_REQUIRED'): self.publish()

    def test_failed_flush_leaves_no_registration_or_temporary_file(self):
        with patch.object(os, 'fsync', side_effect=OSError('fixture-full')):
            with self.assertRaises(OSError): self.publish()
        self.assertEqual([], list(self.folder.iterdir()))

    def test_concurrent_publisher_is_never_overwritten(self):
        link = os.link; winner = {'schemaVersion': 1, 'dataRoot': '/srv/winner/data'}
        def competing(*args, **kwargs):
            self.write(self.configuration, winner)
            return link(*args, **kwargs)
        with patch.object(os, 'link', side_effect=competing):
            with self.assertRaisesRegex(M.Rejected, 'CHANGED'): self.publish()
        self.assertEqual(winner, json.loads(self.configuration.read_bytes()))
        self.assertEqual(['managed-paths.json'], [p.name for p in self.folder.iterdir()])

    def test_render_changes_only_application_path(self):
        original = json.loads((ROOT / 'deploy/host/resources.json').read_bytes())
        before = json.loads(json.dumps(original))
        rendered = M.resource_entries(self.profile, original)
        next(item for item in before if item['id'] == 'whaledeck.apps')['path'] = self.profile['dataRoot'] + '/apps'
        self.assertEqual(before, rendered)
        self.assertEqual(json.loads((ROOT / 'deploy/host/resources.json').read_bytes()), original)

    def test_runtime_cli_rejects_path_override_without_host_changes(self):
        for action in ['environment', 'registry', 'agent-sandbox']:
            result = subprocess.run(['python3', '-I', str(ROOT / 'deploy/host/whaledeck-managed-paths.py'), action,
                                     '--data-root', self.profile['dataRoot']], capture_output=True, text=True, timeout=5)
            self.assertEqual(2, result.returncode)
            self.assertEqual('MANAGED_PATHS_REJECTED\n', result.stderr)
            self.assertEqual('', result.stdout)


if __name__ == '__main__': unittest.main()
