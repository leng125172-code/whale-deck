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
