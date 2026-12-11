"""Actual Root metadata/FD I/O with synthetic storage records and space facts."""
import copy
import json
import os
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import test_portable_file_backups as fixture
from test_application_storage import load

M = load('whaledeck-development-paths.py')
D = load('whaledeck-development-storage.py')
P = load('whaledeck-development-provision.py')
F = fixture.F


@unittest.skipUnless(os.geteuid() == 0, 'requires actual Root private ownership and FD operations')
class DevelopmentPathsTests(unittest.TestCase):
    def setUp(self):
        self.fixture = fixture.PortableFileBackupTests(); self.fixture.setUp()
        self.addCleanup(self.fixture.tearDown)
        self.runtime = self.fixture.disk / 'runtime'; self.runtime.mkdir(mode=0o755)
        profile = self.fixture.profile
        profile.update(runtimeRoot=str(self.runtime), runtime=copy.deepcopy(profile['backup']))
        profile['namespaceInodes']['runtime'] = self.runtime.stat().st_ino
        self.driver = D.WorkspaceStorage(F, quota=object())
        self.paths = M.DevelopmentPaths(self.driver, self.fixture.reader)
        self.driver.registered_paths = self.paths
        self.control = self.fixture.disk / 'control'; self.control.mkdir(mode=0o700)
        self.base = self.fixture.disk / 'base'
        self.config = self.fixture.disk / 'development-storage.json'
        for module, name, value in [(P, 'driver', self.driver), (P, 'files', F), (P, 'storage', D),
                                    (P, 'IMAGE_ROOT', self.control), (P, 'LAYOUT', self.control / 'layout.json'),
                                    (P, 'CONFIG', self.config), (P, 'BASE', self.base), (D, 'BASE', self.base),
                                    (D, 'CONFIG', self.config)]:
            item = patch.object(module, name, value, create=True); item.start(); self.addCleanup(item.stop)
        item = patch.object(P, 'device_uuid', return_value=self.fixture.fixture.uuid); item.start(); self.addCleanup(item.stop)

    def arguments(self):
        return SimpleNamespace(registered_layout=True, runtime=self.paths.locations('runtime')[1],
                               archive=self.paths.locations('backup')[1], runtime_gb=2, archive_gb=2)

    def large_space(self, gib):
        return patch.object(os, 'fstatvfs', return_value=SimpleNamespace(f_flag=0, f_bavail=gib * 1024**3, f_frsize=1))

    def test_fixed_preparation_replay_preserves_existing_cache_and_namespace_identities(self):
        self.paths.prepare(); before = {}
        for domain in ['runtime', 'backup']:
            image, mount = self.paths.locations(domain)
            for directory in [image, mount]:
                before[str(directory)] = directory.stat().st_ino
                self.assertEqual(0o700, directory.stat().st_mode & 0o777)
        self.paths.prepare()
        self.assertEqual(before, {p: Path(p).stat().st_ino for p in before})
        self.assertFalse(self.config.exists()); self.assertEqual([], list(self.control.iterdir()))

    def test_same_filesystem_plan_requires_both_images_and_both_outer_reserves(self):
        self.paths.prepare()
        # 68 GiB passes each old standalone check, but cannot promise both
        # images plus 64+8 GiB on this shared filesystem.
        with self.large_space(68), self.assertRaises(F.Rejected): P.plan(self.arguments())
        self.assertFalse(P.LAYOUT.exists())
        with self.large_space(80): record = P.plan(self.arguments())
        self.assertEqual(2, record['schemaVersion'])
        self.assertEqual(record['plan']['runtime']['original']['device'], record['plan']['archive']['original']['device'])
        self.assertFalse(P.LAYOUT.exists())
        self.assertTrue(all(not Path(spec['image']).exists() for spec in record['plan'].values()))

    def test_registered_plan_does_not_create_missing_or_replaced_namespace(self):
        self.paths.prepare(); retained = self.runtime.with_name('runtime-retained'); self.runtime.rename(retained)
        try:
            with self.assertRaises((OSError, F.Rejected)): P.plan(self.arguments())
            self.assertFalse(self.runtime.exists())
            self.runtime.mkdir(mode=0o755)
            with self.assertRaises((OSError, F.Rejected)): P.plan(self.arguments())
            self.assertEqual([], list(self.runtime.iterdir())); self.runtime.rmdir()
        finally: retained.rename(self.runtime)
        self.assertFalse(P.LAYOUT.exists())

    def test_public_or_foreign_prepared_directory_is_not_adopted(self):
        self.paths.prepare(); directory, _ = self.paths.locations('runtime'); directory.chmod(0o755)
        with self.assertRaises(F.Rejected): self.paths.prepare()
        self.assertEqual(0o755, directory.stat().st_mode & 0o777)
        directory.chmod(0o700); os.chown(directory, 12345, 12345)
        with self.assertRaises(F.Rejected): self.paths.prepare()
        self.assertEqual(12345, directory.stat().st_uid)

    def test_pinned_backing_rejects_parent_replacement_and_boolean_inode(self):
        self.paths.prepare(); directory, _ = self.paths.locations('runtime')
        facts = dict(self.paths.facts('runtime'), imageDirectoryInode=directory.stat().st_ino)
        with self.driver.absolute(directory) as fd: self.paths.attest(fd, facts, pinned=True)
        with self.assertRaises(F.Rejected): self.paths.validate(dict(facts, imageDirectoryInode=True), pinned=True)
        retained = directory.with_name('retained'); directory.rename(retained); directory.mkdir(mode=0o700)
        with self.driver.absolute(directory) as fd, self.assertRaises(F.Rejected): self.paths.attest(fd, facts, pinned=True)

    def test_registered_storage_requires_schema3_and_a_fixed_runtime_image(self):
        self.paths.prepare(); directory, _ = self.paths.locations('runtime')
        backing = dict(self.paths.facts('runtime'), imageDirectoryInode=directory.stat().st_ino)
        root = dict(mountPoint=str(self.base), filesystemUuid=self.fixture.fixture.uuid, reserveMiB=1024,
                    projectIdStart=1500000000, projectIdEnd=1500004095, registeredBacking=backing,
                    diskImage=dict(path=str(directory / 'runtime.ext4'), device=self.fixture.fixture.device,
                                   inode=123, sizeBytes=2*10**9, filesystemUuid=self.fixture.fixture.uuid))
        def write(version, value):
            self.config.write_text(json.dumps(dict(schemaVersion=version, roots={'nvme-main':value}))); self.config.chmod(0o600)
        write(3, root); self.assertEqual(root, self.driver.configuration('nvme-main'))
        for version, changes in [(2, {}), (3, {'diskImage':dict(root['diskImage'], path=str(directory/'unrelated.ext4'))}),
                                  (3, {'registeredBacking':dict(backing, domain='backup')})]:
            write(version, dict(root, **changes))
            with self.assertRaises(F.Rejected): self.driver.configuration('nvme-main')

    def test_nonempty_target_and_wrong_explicit_target_refuse_before_journal(self):
        self.paths.prepare(); args = self.arguments(); (args.runtime / 'retained').write_bytes(b'keep')
        with self.large_space(80), self.assertRaisesRegex(RuntimeError, 'TARGET_NOT_EMPTY'): P.plan(args)
        self.assertEqual(b'keep', (args.runtime/'retained').read_bytes()); self.assertFalse(P.LAYOUT.exists())

    def test_outer_reserves_remain_after_fully_reserved_images_are_not_charged_again(self):
        self.paths.prepare()
        with self.large_space(80): record = P.plan(self.arguments())
        with self.large_space(71), self.assertRaises(F.Rejected): self.paths.reserve(record['plan'], pending=['runtime', 'archive'])
        with self.large_space(72): self.paths.reserve(record['plan'], pending=['runtime', 'archive'])

    def test_registered_dotted_namespace_is_accepted_without_changing_legacy_target_rules(self):
        dotted = self.runtime.with_name('runtime.v1'); self.runtime.rename(dotted)
        self.fixture.profile['runtimeRoot'] = str(dotted)
        self.paths.prepare()
        with self.large_space(80): record = P.plan(self.arguments())
        self.assertIn('/runtime.v1/', record['plan']['runtime']['target'])
        with self.assertRaisesRegex(RuntimeError, 'TARGET_INVALID'):
            P.target_plan(self.arguments().runtime, 2*10**9, 'runtime')
        self.assertFalse(P.LAYOUT.exists())

    def test_registered_dotted_archive_declaration_preserves_exact_approved_target(self):
        archive = load('whaledeck-development-archives.py')
        dotted = self.fixture.backup.with_name('payload.v1'); self.fixture.backup.rename(dotted)
        self.fixture.profile['backupRoot'] = str(dotted)
        self.paths.prepare()
        with self.large_space(80): record = P.plan(self.arguments())
        directory, target = self.paths.locations('backup')
        record['phase'] = 'ready'
        record['images'] = dict(runtime={}, archive=dict(inode=123, uuid=self.fixture.fixture.uuid,
            phase='mounted', directoryInode=directory.stat().st_ino))
        P.LAYOUT.write_bytes(self.driver.canonical(record)); P.LAYOUT.chmod(0o600)
        with patch.object(archive, 'LAYOUT', P.LAYOUT):
            self.assertEqual(str(target), archive.HddArchiveStorage(self.driver).declaration()['mountPoint'])


if __name__ == '__main__': unittest.main()
