import gzip
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
from types import SimpleNamespace
import tarfile
import unittest
from unittest.mock import patch

import test_application_backup_helper as fixtures

SCRIPT = Path(__file__).resolve().parents[1] / 'deploy/applications/restore_isolated.py'
SPEC = importlib.util.spec_from_file_location('restore_isolated', SCRIPT)
restore = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(restore)


@unittest.skipIf(os.geteuid() == 0, 'The restore tool explicitly requires an ordinary user')
class IsolatedRestoreTests(unittest.TestCase):
    def setUp(self):
        self.fixture = fixtures.BackupHelperTests()
        self.fixture.setUp()
        self.addCleanup(self.fixture.doCleanups)
        self.folder = self.fixture.apps.parent / 'inspection'
        self.folder.mkdir(mode=0o700)
        self.job = '3' * 32
        self.archive = self.folder / (self.job + '.tar.gz')
        self.meta = self.folder / (self.job + '.json')

    def make_backup(self, consistency='live'):
        engine = fixtures.backup
        plan = engine.plan('demo', consistency)
        result = engine.run('demo', self.job, consistency, plan['fingerprint'])
        self.digest = result['checksum']
        for target in (self.meta, self.archive):
            shutil.copyfile(self.fixture.target / 'demo' / target.name, target)
            target.chmod(0o600)

    def test_large_export_size_header_is_bounded(self):
        item = tarfile.TarInfo(self.archive.name)
        item.mode = 0o600
        for size in (2**33 - 1, 2**33, restore.MAX_BYTES):
            item.size = size
            stream = io.BytesIO(item.tobuf(format=tarfile.PAX_FORMAT))
            self.assertEqual(size, restore.bundle_size(stream, item.name, restore.MAX_BYTES))
            self.assertEqual(stream.tell(), len(stream.getvalue()))
        item.size += 1
        with self.assertRaises(restore.Refused):
            restore.bundle_size(io.BytesIO(item.tobuf(format=tarfile.PAX_FORMAT)), item.name, restore.MAX_BYTES)

    def make_bundle(self):
        self.make_backup()
        bundle = self.folder / 'export.tar'
        with bundle.open('xb') as out:
            os.fchmod(out.fileno(), 0o600)
            fixtures.backup.export_pair('demo', self.job, self.digest, out)
        return bundle

    def test_direct_export_plan_and_restore_do_not_materialize_a_backup_pair(self):
        bundle = self.make_bundle()
        self.archive.unlink()
        self.meta.unlink()
        original = bundle.read_bytes()
        command = [sys.executable, '-IB', str(SCRIPT), '--from-bundle', str(bundle), 'demo', self.job, self.digest]
        plan = json.loads(subprocess.check_output(command + ['--plan'], timeout=15))
        self.assertTrue(plan['planOnly'] and plan['spaceAvailable'] and plan['entriesAvailable'])
        self.assertEqual(list(self.folder.iterdir()), [bundle])
        for _ in range(2):
            receipt = json.loads(subprocess.check_output(command, timeout=15))
            directory = self.folder / receipt['directory']
            self.assertEqual(receipt, json.loads((directory / 'verified.json').read_bytes()))
            self.assertEqual((directory / 'configuration/.env').stat().st_mode & 0o777, 0o600)
            self.assertNotIn(self.fixture.marker, json.dumps(receipt))
            for field in ('files', 'bytes', 'backupId', 'checksum', 'estimatedDiskBytes', 'requiredEntries'):
                self.assertEqual(receipt[field], plan[field])
        self.assertEqual(len(list(self.folder.glob('isolated-*'))), 2)
        self.assertEqual(len(list(self.folder.iterdir())), 3)
        self.assertEqual(original, bundle.read_bytes())

    def test_direct_export_replaced_during_unpack_removes_only_new_output(self):
        bundle = self.make_bundle()
        original = restore.inspect_or_unpack
        replacement = self.folder / 'old.tar'
        def swap(stream, directory, *args):
            result = original(stream, directory, *args)
            if directory:
                bundle.rename(replacement)
                bundle.write_bytes(b'replacement')
            return result
        with patch.object(restore, 'inspect_or_unpack', side_effect=swap):
            with self.assertRaisesRegex(restore.Refused, 'INPUT_CHANGED'):
                restore.import_bundle(bundle, 'demo', self.job, self.digest, direct=True)
        self.assertFalse(list(self.folder.glob('isolated-*')))
        self.assertEqual(bundle.read_bytes(), b'replacement')
        self.assertTrue(replacement.is_file())

    def test_direct_export_rejects_nonprivate_and_insufficient_space(self):
        bundle = self.make_bundle()
        args = (bundle, 'demo', self.job, self.digest)
        bundle.chmod(0o644)
        with self.assertRaisesRegex(restore.Refused, 'NOT_PRIVATE'):
            restore.import_bundle(*args, direct=True)
        bundle.chmod(0o600)
        fs = SimpleNamespace(f_frsize=4096, f_bavail=1, f_files=1000, f_favail=999)
        with patch.object(restore.os, 'statvfs', return_value=fs):
            self.assertFalse(restore.import_bundle(*args, direct=True, plan_only=True)['spaceAvailable'])
            with self.assertRaisesRegex(restore.Refused, 'SPACE_LOW'):
                restore.import_bundle(*args, direct=True)
        self.assertFalse(list(self.folder.glob('isolated-*')))

    def test_bundle_reader_cannot_read_the_next_header(self):
        data = io.BytesIO(b'header' + b'x' * 123456 + b'next')
        with io.BufferedReader(restore.ArchiveReader(data, 6, 123456)) as part:
            self.assertEqual(part.read(1), b'x')
            self.assertEqual(part.read(), b'x' * 123455)
            self.assertEqual(part.read(1), b'')
        self.assertEqual(data.read(), b'next')

    def test_direct_export_refuses_wrong_checksum_or_cancel_after_plan(self):
        bundle = self.make_bundle()
        args = (bundle, 'demo', self.job, self.digest)
        before = set(self.folder.iterdir())
        restore.import_bundle(*args, direct=True, plan_only=True)
        with self.assertRaises(restore.Refused):
            restore.import_bundle(*args[:-1], '0' * 64, direct=True)
        with patch.object(restore, 'write_member', side_effect=restore.cancel):
            with self.assertRaisesRegex(restore.Refused, 'CANCELLED'):
                restore.import_bundle(*args, direct=True)
        self.assertEqual(before, set(self.folder.iterdir()))

    def test_import_cli_checks_export_and_creates_new_copy_only(self):
        bundle = self.make_bundle()
        result = subprocess.run([sys.executable, '-IB', str(SCRIPT), '--import-bundle', str(bundle),
                                 'demo', self.job, self.digest], capture_output=True, text=True, timeout=15)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertNotIn(self.fixture.marker, result.stdout + result.stderr)
        report = json.loads(result.stdout)
        copy = self.folder / report['copyDirectory']
        self.assertEqual({self.archive.name, self.meta.name}, {p.name for p in copy.iterdir()})
        self.assertEqual(self.archive.read_bytes(), (copy / self.archive.name).read_bytes())
        self.assertTrue(report['planOnly'])
        receipt = restore.restore(copy, 'demo', self.job, self.digest)
        self.assertEqual(report['files'], receipt['files'])

    def test_import_rejects_truncation_corruption_extra_data_and_wrong_digest(self):
        bundle = self.make_bundle()
        raw = bundle.read_bytes()
        original = set(self.folder.iterdir())
        for bad in [raw[:-1], raw[:-512] + b'X' * 512, raw + raw, raw[:513] + b'X' + raw[514:]]:
            bundle.write_bytes(bad)
            with self.assertRaises(restore.Refused):
                restore.import_bundle(bundle, 'demo', self.job, self.digest)
            with self.assertRaises(restore.Refused):
                restore.import_bundle(bundle, 'demo', self.job, self.digest, direct=True)
            self.assertEqual(set(self.folder.iterdir()), original)
        bundle.write_bytes(raw)
        with self.assertRaises(restore.Refused):
            restore.import_bundle(bundle, 'demo', self.job, '0' * 64)
        self.assertEqual(set(self.folder.iterdir()), original)

    def test_import_rejects_links_wrong_name_duplicate_and_missing_metadata(self):
        bundle = self.make_bundle()
        original = set(self.folder.iterdir())
        for bad in ('../escape', self.archive.name, 'link', 'missing'):
            with tarfile.open(bundle, 'w') as tf:
                item = tarfile.TarInfo(self.archive.name)
                item.size, item.mode = 2, 0o600
                tf.addfile(item, io.BytesIO(b'{}'))
                if bad == 'link':
                    item.type, item.name, item.linkname, item.size = tarfile.SYMTYPE, self.meta.name, '../escape', 0
                    tf.addfile(item)
                elif bad != 'missing':
                    item.name = bad
                    tf.addfile(item, io.BytesIO(b'{}'))
            with self.assertRaises(restore.Refused):
                restore.import_bundle(bundle, 'demo', self.job, self.digest)
            with self.assertRaises(restore.Refused):
                restore.import_bundle(bundle, 'demo', self.job, self.digest, direct=True)
            self.assertEqual(set(self.folder.iterdir()), original)

    def test_import_requires_private_source_and_free_space(self):
        bundle = self.make_bundle()
        bundle.chmod(0o644)
        with self.assertRaisesRegex(restore.Refused, 'NOT_PRIVATE'):
            restore.import_bundle(bundle, 'demo', self.job, self.digest)
        bundle.chmod(0o600)
        with patch.object(restore.shutil, 'disk_usage', return_value=SimpleNamespace(free=1024)):
            with self.assertRaisesRegex(restore.Refused, 'SPACE_LOW'):
                restore.import_bundle(bundle, 'demo', self.job, self.digest)

    def run_cli(self, *flags):
        result = subprocess.run([sys.executable, '-IB', str(SCRIPT), *flags, str(self.folder), 'demo', self.job, self.digest],
                                capture_output=True, text=True, timeout=15)
        self.assertNotIn(self.fixture.marker, result.stdout + result.stderr)
        return result

    def test_plan_reads_whole_archive_without_writes_then_restore_rechecks(self):
        self.make_backup()
        before = [(path.name, path.stat().st_mtime_ns) for path in self.folder.iterdir()]
        plan = self.run_cli('--plan')
        self.assertEqual(plan.returncode, 0, plan.stderr)
        report = json.loads(plan.stdout)
        self.assertTrue(report['planOnly'] and report['spaceAvailable'] and report['entriesAvailable'])
        self.assertEqual(report['files'], 5)
        self.assertEqual(report['namedVolumes'], 1)
        self.assertGreaterEqual(report['estimatedDiskBytes'], report['bytes'])
        self.assertNotIn('directory', report)
        self.assertNotIn('probe.txt', plan.stdout)
        self.assertEqual(before, [(path.name, path.stat().st_mtime_ns) for path in self.folder.iterdir()])
        self.archive.write_bytes(bytes(self.archive.stat().st_size))
        for flags in [('--plan',), ()]:
            self.assertIn('RESTORE_CHECKSUM_MISMATCH', self.run_cli(*flags).stderr)
        self.assertFalse(list(self.folder.glob('isolated-*')))

    def test_shortage_is_reported_before_a_directory_is_created(self):
        self.make_backup()
        for blocks, entries, message in [(1, 100, 'RESTORE_SPACE_LOW'), (2**24, 2, 'RESTORE_INODES_LOW')]:
            capacity = SimpleNamespace(f_frsize=4096, f_files=10000, f_favail=entries, f_bavail=blocks)
            args = self.folder, 'demo', self.job, self.digest
            with patch.object(restore.os, 'statvfs', return_value=capacity), \
                    patch.object(restore.tempfile, 'mkdtemp', side_effect=AssertionError):
                report = restore.restore(*args, plan_only=True)
                self.assertEqual(report['spaceAvailable'], blocks > 1)
                self.assertEqual(report['entriesAvailable'], entries > 2)
                with self.assertRaisesRegex(restore.Refused, message):
                    restore.restore(*args)
        self.assertFalse(list(self.folder.glob('isolated-*')))

    def test_quiesced_archive_restores_sqlite_and_volume_without_touching_live_files(self):
        source = self.fixture.config / 'data/purchase.sqlite3'
        db = sqlite3.connect(source)
        db.execute('CREATE TABLE orders (id INTEGER, item TEXT)')
        db.execute('INSERT INTO orders VALUES (1, ?)', ('端子排',))
        db.commit()
        db.close()
        self.make_backup('quiesced')
        source.write_bytes(b'current version')
        result = self.run_cli()
        self.assertEqual(result.returncode, 0, result.stderr)
        receipt = json.loads(result.stdout)
        root = self.folder / receipt['directory']
        self.assertEqual(receipt, json.loads((root / 'verified.json').read_bytes()))
        self.assertFalse(receipt['applicationStarted'] or receipt['liveDataReplaced'])
        self.assertEqual(receipt['files'], 6)
        db = sqlite3.connect((root / 'data/purchase.sqlite3').as_uri() + '?mode=ro', uri=True)
        try:
            self.assertEqual(db.execute('PRAGMA integrity_check').fetchone(), ('ok',))
            self.assertEqual(db.execute('SELECT * FROM orders').fetchall(), [(1, '端子排')])
        finally:
            db.close()
        self.assertEqual(source.read_bytes(), b'current version')
        self.assertEqual((root / 'configuration/.env').read_text(), 'KEY=' + self.fixture.marker)
        self.assertEqual((root / 'volumes' / self.fixture.volume_name / 'probe.txt').read_bytes(), b'volume-proof')
        for path in root.rglob('*'):
            self.assertEqual(path.stat().st_mode & 0o777, 0o700 if path.is_dir() else 0o600)
        self.assertNotEqual(self.run_cli().returncode, 0)
        self.assertEqual(len(list(self.folder.glob('isolated-*'))), 1)

    def test_checksum_and_owner_permissions(self):
        self.make_backup()
        self.archive.chmod(0o644)
        self.assertIn('RESTORE_INPUT_NOT_PRIVATE', self.run_cli().stderr)
        self.archive.chmod(0o600)
        self.archive.write_bytes(bytes(self.archive.stat().st_size))
        self.assertIn('RESTORE_CHECKSUM_MISMATCH', self.run_cli().stderr)
        self.assertFalse(list(self.folder.glob('isolated-*')))

    def test_trailer_corruption_and_hidden_records_are_not_accepted(self):
        self.make_backup()
        original = self.archive.read_bytes()
        for raw in (original[:-4], original + gzip.compress(b'unexpected'), original[:-8] + bytes(8)):
            self.archive.write_bytes(raw)
            self.digest = hashlib.sha256(raw).hexdigest()
            data = json.loads(self.meta.read_bytes())
            data.update(checksum=self.digest, sizeBytes=len(raw))
            self.meta.write_text(json.dumps(data))
            self.assertNotEqual(self.run_cli().returncode, 0)
            self.assertFalse(list(self.folder.glob('isolated-*')))

    def test_manifest_identity_and_duplicate_fields(self):
        self.make_backup()
        for manifest in (b'{"slug":"else"}', b'{"slug":"demo","slug":"demo"}'):
            with tarfile.open(self.archive, 'w:gz') as tar:
                for name in restore.CONFIG:
                    body = manifest if name == 'manifest.json' else b'placeholder'
                    item = tarfile.TarInfo('configuration/' + name)
                    item.size = len(body)
                    tar.addfile(item, io.BytesIO(body))
            self.digest = hashlib.sha256(self.archive.read_bytes()).hexdigest()
            data = json.loads(self.meta.read_bytes())
            data.update(checksum=self.digest, sizeBytes=self.archive.stat().st_size, namedVolumes=[], dataIncluded=False)
            self.meta.write_text(json.dumps(data))
            self.assertIn(self.run_cli().stderr.strip(), ['RESTORE_WRONG_APPLICATION', 'RESTORE_DUPLICATE_FIELD'])
            self.assertFalse(list(self.folder.glob('isolated-*')))

    def test_sibling_files_prevent_using_an_existing_instance_as_the_workspace(self):
        self.make_backup()
        other = self.folder / 'compose.yml'
        other.write_text('untouched')
        self.assertIn('RESTORE_DEDICATED_FOLDER_REQUIRED', self.run_cli().stderr)
        self.assertEqual(other.read_text(), 'untouched')
        self.assertFalse(list(self.folder.glob('isolated-*')))

    def test_malformed_members_leave_no_partial_restore(self):
        self.make_backup()
        for name, kind in [('data/../../escape', tarfile.REGTYPE), ('data/x', tarfile.SYMTYPE),
                           ('data/x', tarfile.LNKTYPE), ('data/x', tarfile.FIFOTYPE),
                           ('configuration/.env', tarfile.REGTYPE), ('volumes/extra', tarfile.DIRTYPE),
                           ('data/./x', tarfile.REGTYPE)]:
            with self.subTest(name=name, kind=kind):
                with tarfile.open(self.archive, 'w:gz') as tar:
                    for key in restore.CONFIG:
                        item = tarfile.TarInfo('configuration/' + key)
                        body = b'{"slug":"demo"}'
                        item.size = len(body)
                        tar.addfile(item, io.BytesIO(body))
                    for key in ('data', 'volumes/' + self.fixture.volume_name):
                        item = tarfile.TarInfo(key)
                        item.type = tarfile.DIRTYPE
                        tar.addfile(item)
                    item = tarfile.TarInfo(name)
                    item.type = kind
                    tar.addfile(item)
                self.digest = hashlib.sha256(self.archive.read_bytes()).hexdigest()
                data = json.loads(self.meta.read_bytes())
                data.update(checksum=self.digest, sizeBytes=self.archive.stat().st_size)
                self.meta.write_text(json.dumps(data))
                self.assertNotEqual(self.run_cli().returncode, 0)
                self.assertFalse(list(self.folder.glob('isolated-*')))
                self.assertFalse((self.folder / 'escape').exists())

    def test_cancellation_and_low_space(self):
        self.make_backup()
        for failure in (patch.object(restore, 'RESERVE', 2**62),
                        patch.object(restore, 'write_member', side_effect=restore.cancel)):
            with failure, self.assertRaises(restore.Refused):
                restore.restore(self.folder, 'demo', self.job, self.digest)
            self.assertFalse(list(self.folder.glob('isolated-*')))
            self.assertEqual(hashlib.sha256(self.archive.read_bytes()).hexdigest(), self.digest)
        self.assertEqual(self.run_cli().returncode, 0)

    def test_wrong_application_and_links_rejected(self):
        self.make_backup()
        data = json.loads(self.meta.read_bytes())
        data['slug'] = 'other'
        self.meta.write_text(json.dumps(data))
        self.assertIn('RESTORE_METADATA_MISMATCH', self.run_cli().stderr)
        self.meta.unlink()
        self.meta.symlink_to(self.fixture.target / 'demo' / self.meta.name)
        self.assertIn('RESTORE_INPUT_NOT_PRIVATE', self.run_cli().stderr)
