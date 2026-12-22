"""Actual Root FD/filesystem I/O with synthetic device records, not hardware QA."""
import copy
import importlib.util
import io
import json
import sys
import tarfile
import os
from pathlib import Path
import stat
import unittest
from unittest.mock import patch
import test_portable_file_backups as fixture

HOST = Path(__file__).resolve().parents[1] / 'host'
def load(name):
    spec = importlib.util.spec_from_file_location('application_storage_test_' + name.replace('-', '_'), HOST / name)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module); return module

M = load('whaledeck-application-storage.py')
A = load('whaledeck-application-backup.py')
F, B, S = fixture.F, fixture.B, fixture.STORAGE


class BackupPreviewDiagnostics(unittest.TestCase):
    def test_failed_plan_logs_only_category_and_helper_lines(self):
        for error, category in [(A.BackupError('private'), 'PRECONDITION'),
                                (PermissionError('private'), 'PERMISSION'),
                                (A.subprocess.TimeoutExpired('private', 30), 'TIMEOUT')]:
            with self.subTest(category=category), patch.object(sys, 'argv', ['helper', 'plan', 'private']), \
                    patch.object(A, 'main', side_effect=error), patch('syslog.syslog') as journal, \
                    patch.object(sys, 'stderr', io.StringIO()) as stderr:
                with self.assertRaises(SystemExit) as stopped:
                    A.cli()
                self.assertEqual(1, stopped.exception.code)
                journal.assert_called_once()
                self.assertRegex(journal.call_args.args[1],
                    rf'^APPLICATION_BACKUP_PLAN APPLICATION_BACKUP_DIAGNOSTIC {category} [0-9]+(,[0-9]+){{0,5}}$')
                self.assertEqual('Application backup failed; consult operation status.\n', stderr.getvalue())

    def test_journal_failure_does_not_change_exit_status_or_expose_errors(self):
        with patch.object(sys, 'argv', ['helper', 'plan']), patch.object(A, 'main', side_effect=ValueError('private')), \
                patch('syslog.syslog', side_effect=OSError('private')), patch.object(sys, 'stderr', io.StringIO()) as stderr:
            with self.assertRaises(SystemExit) as stopped:
                A.cli()
            self.assertEqual(1, stopped.exception.code)
            self.assertNotIn('private', stderr.getvalue())

    def test_success_and_other_commands_do_not_emit_preview_diagnostics(self):
        with patch('syslog.syslog') as journal, patch.object(sys, 'stderr', io.StringIO()):
            with patch.object(sys, 'argv', ['helper', 'plan']), patch.object(A, 'main'):
                A.cli()
            with patch.object(sys, 'argv', ['helper', 'capacity']), patch.object(A, 'main', side_effect=ValueError()):
                with self.assertRaises(SystemExit):
                    A.cli()
            journal.assert_not_called()


@unittest.skipUnless(os.geteuid() == 0, 'requires real Root metadata and file ownership')
class ApplicationStorageTests(unittest.TestCase):
    def setUp(self):
        self.fixture = fixture.PortableFileBackupTests(); self.fixture.setUp()
        self.addCleanup(self.fixture.tearDown)
        self.policy = self.fixture.disk / 'application-backups.json'
        self.target = self.fixture.backup / 'whaledeck/application-backups'
        for name, value in [('CONFIGURATION', self.policy),
                            ('DATABASE_CONFIGURATION', self.fixture.disk / 'registration-present'),
                            ('DATABASE_HELPER', self.fixture.disk / 'unused-helper')]:
            item = patch.object(M, name, value); item.start(); self.addCleanup(item.stop)
        self.engine = M.ApplicationStorage(F, B, S); self.engine.reader = self.fixture.reader
        item = patch.object(A, 'storage_engine', return_value=self.engine); item.start(); self.addCleanup(item.stop)

    def test_first_registration_pins_root_and_repeat_check_changes_no_metadata(self):
        self.assertTrue(self.engine.configure()); value = self.engine.configuration()
        self.assertEqual(str(self.target), value['targetRoot']); self.assertEqual('local-retention', value['mode'])
        self.assertEqual(self.target.stat().st_ino, value['targetInode'])
        self.assertEqual(0o600, stat.S_IMODE(self.policy.stat().st_mode))
        self.assertEqual(0o700, stat.S_IMODE(self.target.stat().st_mode))
        before = self.policy.read_bytes(), self.policy.stat().st_ino, self.policy.stat().st_mtime_ns, self.target.stat().st_ino
        self.assertFalse(self.engine.configure()); self.assertFalse(self.engine.configure(check=True))
        self.assertEqual(before, (self.policy.read_bytes(), self.policy.stat().st_ino, self.policy.stat().st_mtime_ns, self.target.stat().st_ino))

    def test_missing_and_replaced_namespace_never_recreate_or_change_policy(self):
        self.engine.configure(); before = self.policy.read_bytes()
        for path in (self.target, self.fixture.backup):
            retained = path.with_name(path.name + '-retained'); path.rename(retained)
            try:
                with self.assertRaises((OSError, M.Rejected)): self.engine.configure()
                self.assertFalse(path.exists())
                path.mkdir(mode=0o700)
                with self.assertRaises((OSError, M.Rejected)): self.engine.configure()
                self.assertEqual([], list(path.iterdir())); path.rmdir()
            finally: retained.rename(path)
        self.assertEqual(before, self.policy.read_bytes())

    def test_nonempty_unregistered_target_requires_explicit_root_initialization(self):
        self.target.mkdir(parents=True, mode=0o700); original = self.target / 'retained.tar.gz'
        original.write_bytes(b'old archive remains'); original.chmod(0o600)
        before = original.read_bytes(), original.stat().st_ino
        with self.assertRaises(M.Rejected): self.engine.configure()
        self.assertFalse(self.policy.exists()); self.assertEqual(before, (original.read_bytes(), original.stat().st_ino))
        self.assertTrue(self.engine.configure(initialize_existing=True))
        self.assertEqual(before, (original.read_bytes(), original.stat().st_ino))

    def test_lost_policy_cannot_silently_rebind_existing_archives(self):
        self.engine.configure(); original = self.target / 'retained'; original.write_bytes(b'keep')
        self.policy.unlink()
        with self.assertRaises(M.Rejected): self.engine.configure()
        self.assertFalse(self.policy.exists()); self.assertEqual(b'keep', original.read_bytes())

    def test_overlap_in_both_directions_refuses_before_any_mkdir_or_policy(self):
        for managed in (str(self.fixture.backup), str(self.target), str(self.target / 'managed')):
            with patch.object(F, 'BASE', managed), self.assertRaises(F.Rejected): self.engine.configure()
            self.assertFalse(self.policy.exists()); self.assertFalse((self.fixture.backup / 'whaledeck').exists())

    def test_wrong_uuid_missing_mount_and_symlink_refuse_without_history_creation(self):
        record = self.fixture.fixture.udev_record; original = record.read_bytes()
        record.write_text('E:ID_FS_UUID=foreign\nE:ID_FS_USAGE=filesystem\n')
        with self.assertRaises(F.Rejected): self.engine.configure()
        self.assertFalse(self.policy.exists()); self.assertFalse((self.fixture.backup / 'whaledeck').exists())
        record.write_bytes(original)
        outside = self.fixture.disk / 'outside'; outside.mkdir(mode=0o700)
        (self.fixture.backup / 'whaledeck').symlink_to(outside, target_is_directory=True)
        with self.assertRaises(OSError): self.engine.configure()
        self.assertFalse(self.policy.exists()); self.assertEqual([], list(outside.iterdir()))

    def test_policy_cannot_change_root_uuid_mode_or_inode(self):
        self.engine.configure(); original = self.policy.read_bytes(); value = json.loads(original)
        for change in [dict(value, targetRoot=str(self.fixture.disk / 'foreign')), dict(value, targetInode=True),
                       dict(value, filesystemUuid='foreign'), dict(value, mode='foreign'),
                       dict(value, databaseNamespaceInode=True)]:
            self.policy.write_text(json.dumps(change))
            with self.assertRaises(M.Rejected): self.engine.configuration()
        self.policy.write_bytes(original)

    def test_policy_permissions_links_and_boolean_schema_are_rejected(self):
        self.engine.configure(); original = self.policy.read_bytes()
        self.policy.chmod(0o644)
        with self.assertRaises(F.Rejected): self.engine.configuration()
        self.policy.chmod(0o600)
        link = self.policy.with_name('policy-hardlink'); os.link(self.policy, link)
        with self.assertRaises(F.Rejected): self.engine.configuration()
        link.unlink()
        self.policy.write_text(json.dumps({**json.loads(original), 'schemaVersion': True}))
        with self.assertRaises(M.Rejected): self.engine.configuration()
        self.policy.write_bytes(original)

    def test_fixed_runtime_module_loader_rejects_unsafe_owner_links_and_arbitrary_names(self):
        folder = self.fixture.disk / 'libexec'; folder.mkdir(mode=0o700)
        module = folder / 'whaledeck-files.py'; module.write_text('FIXTURE = 1\n'); module.chmod(0o640)
        with patch.object(M, 'LIBEXEC', folder):
            self.assertEqual(1, M.root_module('whaledeck-files.py').FIXTURE)
            with self.assertRaises(M.Rejected): M.root_module('../foreign.py')
            module.chmod(0o660)
            with self.assertRaises(M.Rejected): M.root_module('whaledeck-files.py')
            module.chmod(0o640); link = folder / 'hardlink'; os.link(module, link)
            with self.assertRaises(M.Rejected): M.root_module('whaledeck-files.py')
            link.unlink(); os.chown(module, 12345, 12345)
            with self.assertRaises(M.Rejected): M.root_module('whaledeck-files.py')

    def test_fd_alias_writes_only_fixed_history_and_capacity_uses_pinned_fd(self):
        self.engine.configure(); original = A.TARGET
        with A.archive_storage():
            directory = A.target('demo'); self.assertTrue(str(directory).startswith('/proc/self/fd/'))
            A.private_json(directory / ('a' * 32 + '.json'), {'synthetic': True})
            self.assertEqual({'synthetic': True}, A.read_json(directory / ('a' * 32 + '.json')))
            usage = A.target_usage(directory); facts = os.statvfs(self.target)
            self.assertEqual(facts.f_blocks * facts.f_frsize, usage.total)
        self.assertEqual(original, A.TARGET); self.assertIsNone(A.STORAGE_SESSION)
        self.assertEqual({'synthetic': True}, json.loads((self.target / 'demo' / ('a' * 32 + '.json')).read_text()))

    def test_descriptor_does_not_allow_missing_namespace_or_foreign_symlink(self):
        self.engine.configure()
        outside = self.fixture.disk / 'outside'; outside.mkdir(mode=0o700)
        (self.target / 'foreign').symlink_to(outside, target_is_directory=True)
        with A.archive_storage():
            with self.assertRaises(OSError): A.safe_path(A.TARGET / 'foreign/payload')
            retained = self.fixture.backup.with_name('retained-backup'); self.fixture.backup.rename(retained)
            try:
                with self.assertRaises(OSError): A.safe_path(A.TARGET / 'never-write')
                self.assertFalse(self.fixture.backup.exists())
            finally: retained.rename(self.fixture.backup)
        self.assertEqual([], list(outside.iterdir()))

    def test_export_cli_uses_registered_root_and_only_private_empty_output(self):
        self.engine.configure()
        job = 'a' * 32
        with A.archive_storage():
            folder = A.target('demo')
            archive = folder / (job + '.tar.gz')
            with tarfile.open(archive, 'w:gz') as tf:
                for name in A.CONFIGURATION:
                    item = tarfile.TarInfo('configuration/' + name)
                    item.size = 2
                    tf.addfile(item, io.BytesIO(b'{}'))
            archive.chmod(0o600)
            digest = A.checksum(archive)
            A.private_json(folder / (job + '.json'), dict(
                slug='demo', backupId=job, checksum=digest, verified=True, checksumAlgorithm='SHA256',
                sizeBytes=archive.stat().st_size, relativePath='demo/' + archive.name,
                compression='gzip', consistency='live', namedVolumes=[], dataIncluded=False,
                configurationIncluded=list(A.CONFIGURATION)))
        output = self.fixture.disk / 'pair.tar'
        registry = self.fixture.disk / 'registry.json'
        registry.write_text(json.dumps([dict(id='whaledeck.apps', path=str(A.APPS), allowedActions=['backup'])]))
        with patch.object(A, 'STATE', self.fixture.disk / 'state'), patch.object(A, 'REGISTRY', registry), \
                patch.object(sys, 'argv', ['helper', 'export', 'demo', job, digest]), \
                output.open('x') as stream, patch.object(sys, 'stdout', stream):
            output.chmod(0o644)
            with self.assertRaises(A.BackupError): A.main()
            self.assertEqual(0, output.stat().st_size)
            output.chmod(0o600)
            A.main()
            with self.assertRaises(A.BackupError): A.main()
        with tarfile.open(output, 'r:') as tf:
            self.assertEqual([job + '.tar.gz', job + '.json'], tf.getnames())
            self.assertEqual(digest, json.load(tf.extractfile(job + '.json'))['checksum'])
        self.assertIsNone(A.STORAGE_SESSION)

    def test_readonly_session_refuses_history_creation_and_publication(self):
        self.engine.configure()
        with A.archive_storage(read_only=True):
            with self.assertRaises(A.BackupError): A.target('demo')
            with self.assertRaises(A.BackupError): A.private_json(A.TARGET / 'record.json', {})
        self.assertEqual([], list(self.target.iterdir()))

    def test_open_session_rejects_policy_loss_before_any_further_operation(self):
        self.engine.configure()
        with A.archive_storage():
            self.policy.unlink()
            with self.assertRaises(OSError): A.safe_path(A.TARGET / 'never-write')
        self.assertEqual([], list(self.target.iterdir()))

    def test_foreign_or_public_history_directory_is_preserved_without_adoption(self):
        self.engine.configure(); child = self.target / 'demo'; child.mkdir(mode=0o755); child.chmod(0o755)
        with A.archive_storage(), self.assertRaises(A.BackupError): A.target('demo')
        self.assertEqual(0o755, stat.S_IMODE(child.stat().st_mode))
        child.chmod(0o700); os.chown(child, 12345, 12345)
        with A.archive_storage(), self.assertRaises(A.BackupError): A.target('demo')
        self.assertEqual(12345, child.stat().st_uid); self.assertEqual([], list(child.iterdir()))

    def test_legacy_hdd_registration_preserves_existing_history_and_checks_physical_policy(self):
        old = self.fixture.fixture; old.target.mkdir(mode=0o700); old.write_policy()
        old.rotational.write_bytes(b'1\n')
        target = old.disk / 'application-backups'; target.mkdir(mode=0o700)
        original = target / 'old.tar.gz'; original.write_bytes(b'legacy history'); original.chmod(0o600)
        with patch.object(M, 'DATABASE_CONFIGURATION', old.disk / 'absent'), patch.object(M, 'LEGACY_TARGET', target), \
                patch.object(M, 'LEGACY_FILE_TARGET', old.target):
            self.assertTrue(self.engine.configure()); self.assertEqual('legacy-hdd', self.engine.configuration()['mode'])
            with self.engine.target(): pass
            old.rotational.write_bytes(b'0\n')
            with self.assertRaises(M.Rejected):
                with self.engine.target(): pass
        self.assertEqual(b'legacy history', original.read_bytes())


if __name__ == '__main__': unittest.main()
