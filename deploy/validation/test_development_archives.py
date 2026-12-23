"""Real FD/codec/crash tests; quota and HDD attestation are explicit doubles.

The opt-in native proof separately exercises actual ext4 and physical HDD/NVMe.
No installed source, private configuration or production workspace is changed.
"""
import contextlib
import fcntl
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import stat
import struct
import tarfile
import tempfile
import unittest
import uuid
from types import SimpleNamespace
from unittest.mock import patch

import test_development_storage as fixture

archives = fixture.load('workspace_archive_test', 'whaledeck-development-archives.py')
lifecycle = fixture.load('workspace_archive_lifecycle_test', 'whaledeck-development-lifecycle.py')
tree = fixture.load('workspace_archive_tree_test', 'whaledeck-file-tree.py')
codec = fixture.load('workspace_archive_codec_test', 'whaledeck-tree-archive.py')


class TargetDouble:
    def __init__(self, directory):
        self.directory = directory
        self.full = False
        info = directory.stat()
        self.proof = dict(schemaVersion=1, rootInode=info.st_ino, device=str(info.st_dev),
            filesystemUuid='e9e5dd67-5a82-43f6-a051-f48badc7c441', mountId='unit-first-mount', declared='unit-test-double')

    @contextlib.contextmanager
    def locked(self, *, exclusive):
        with fixture.storage.WorkspaceStorage(fixture.files).absolute(self.directory) as fd:
            yield fd, dict(self.proof)

    def recheck(self, _, proof):
        assert proof == self.proof

    def capacity(self, _, expected):
        assert 0 < expected <= archives.MAX_ARCHIVE_BYTES
        if self.full:
            raise fixture.files.Rejected('WORKSPACE_STORAGE_ARCHIVE_CAPACITY_REQUIRED')


@unittest.skipUnless(os.geteuid() == 0, 'Requires root-owned private layout fixture')
class ArchiveDeclarationTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(); self.addCleanup(directory.cleanup)
        self.directory = Path(directory.name); self.layout = self.directory / 'layout.json'
        self.driver = fixture.storage.WorkspaceStorage(fixture.files)
        self.store = archives.HddArchiveStorage(self.driver)
        token = 'cbead2f5-0b02-448a-96bf-81a2649412e2'
        self.record = dict(schemaVersion=1, phase='ready', plan=dict(runtime={}, archive=dict(
            target='/data/DevSpace', sizeBytes=300 * 10**9, image='/data/.whaledeck-development-disks/archive.ext4',
            filesystemUuid=token, original=dict(device='8:1', inode=1, uid=0, gid=0, mode=0o700, mountId='1'))),
            images=dict(runtime={}, archive=dict(inode=1, uuid=token, phase='mounted')))
        patcher = patch.object(archives, 'LAYOUT', self.layout); patcher.start(); self.addCleanup(patcher.stop)

    def write(self, value=None):
        value = self.record if value is None else value
        value['planSha256'] = archives.digest(self.driver, value['plan'])
        self.layout.write_bytes(self.driver.canonical(value)); self.layout.chmod(0o600)

    def test_exact_bounded_ready_image_declaration_is_required(self):
        self.write(); self.assertEqual(300 * 10**9, self.store.declaration()['diskImage']['sizeBytes'])
        for key, value in [('sizeBytes', 300 * 10**9 + 512), ('sizeBytes', True), ('target', '/data/../DevSpace'),
                           ('target', '/data/.hidden/mount'), ('image', '/data/unrelated.ext4'), ('filesystemUuid', 'invalid')]:
            record = json.loads(json.dumps(self.record)); record['plan']['archive'][key] = value; self.write(record)
            with self.subTest(key=key, value=value), self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_LAYOUT_INVALID'):
                self.store.declaration()
        self.write(); record = json.loads(self.layout.read_bytes()); record['planSha256'] = 'f' * 64
        self.layout.write_bytes(self.driver.canonical(record))
        with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_LAYOUT_INVALID'): self.store.declaration()

    def test_unpublished_layout_and_image_phase_are_refused(self):
        for path in ('layout', 'image'):
            record = json.loads(json.dumps(self.record))
            if path == 'layout': record['phase'] = 'planned'
            else: record['images']['archive']['phase'] = 'formatted'
            self.write(record)
            with self.subTest(path=path), self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_LAYOUT_INVALID'): self.store.declaration()

    def test_layout_metadata_symlinks_hardlinks_and_nonprivate_files_are_refused(self):
        self.write(); retained = self.directory / 'retained'; self.layout.rename(retained)
        self.layout.symlink_to(retained)
        with self.assertRaises((fixture.files.Rejected, OSError)): self.store.declaration()
        self.layout.unlink(); os.link(retained, self.layout)
        with self.assertRaises(fixture.files.Rejected): self.store.declaration()
        self.layout.unlink(); retained.rename(self.layout); self.layout.chmod(0o644)
        with self.assertRaises(fixture.files.Rejected): self.store.declaration()


@unittest.skipUnless(os.geteuid() == 0, 'Requires disposable private root fixtures')
class ArchiveTests(unittest.TestCase):
    write_config = fixture.DevelopmentStorageTests.write_config
    write_mountinfo = fixture.DevelopmentStorageTests.write_mountinfo
    enable_quota = fixture.DevelopmentStorageTests.enable_quota

    def setUp(self):
        fixture.DevelopmentStorageTests.setUp(self)
        self.enable_quota()
        self.engine.allocate(self.request)
        self.payload = self.target / 'data'
        (self.payload / '代码').mkdir(mode=0o750)
        self.file = self.payload / '代码/二进制.bin'
        self.file.write_bytes(bytes(range(256)) * 257)
        self.file.chmod(0o751)
        os.chown(self.file, 65534, 65534)
        os.utime(self.file, ns=(1712345678123456789, 1712345678123456789))
        (self.payload / '.env').write_bytes(b'private-fixture-value')
        (self.payload / 'empty').mkdir(mode=0o710)
        self.control = lifecycle.Lifecycle(self.engine)
        self.stop()
        target = tempfile.TemporaryDirectory(dir='/dev/shm')
        self.addCleanup(target.cleanup)
        self.hdd = Path(target.name)
        self.store = TargetDouble(self.hdd)
        self.capture = archives.DevelopmentArchives(self.engine, tree.FileTreeManifest, codec.TreeArchive, self.store)

    def stop(self):
        command = dict(storage=self.request, action='stop', expectedEpoch=1, operationId='', planSha256='', storageProofSha256='')
        with patch.object(lifecycle, 'GIT_CGROUP', self.mount / 'no-git-cgroup'):
            planned = self.control.run(command)
            self.control.run(dict(command, operationId=str(uuid.uuid4()),
                planSha256=planned['planSha256'], storageProofSha256=planned['storageProofSha256']), apply=True)

    def command(self):
        plan = self.capture.plan(self.request, 2)
        return dict(storage=self.request, expectedEpoch=2, operationId=str(uuid.uuid4()), planSha256=plan['planSha256'])

    def entry(self, command):
        return self.hdd / archives.NAMESPACE / command['operationId']

    def snapshot(self):
        return {str(p.relative_to(self.payload)): (fixture.files.version(p.stat()),
            hashlib.sha256(p.read_bytes()).hexdigest() if p.is_file() else None)
            for p in [self.payload, *self.payload.rglob('*')]}

    def test_real_codec_captures_private_unicode_binary_and_metadata_without_source_changes(self):
        command = self.command(); before = self.snapshot(); quotas = dict(self.quota.projects)
        result = self.capture.capture(command)
        self.assertEqual(result, self.capture.verify(command, result['receiptSha256']))
        self.assertEqual(result, self.capture.capture(command))
        self.assertEqual(before, self.snapshot()); self.assertEqual(quotas, self.quota.projects)
        self.assertEqual(5, result['entryCount'])
        archive = self.entry(command) / 'payload.tar.gz'
        self.assertEqual((0, 0o600, 1), (archive.stat().st_uid, stat.S_IMODE(archive.stat().st_mode), archive.stat().st_nlink))
        with tarfile.open(archive) as stream:
            self.assertEqual(self.file.read_bytes(), stream.extractfile('代码/二进制.bin').read())
            self.assertEqual(b'private-fixture-value', stream.extractfile('.env').read())
            self.assertEqual((65534, 65534, 0o751), (stream.getmember('代码/二进制.bin').uid, stream.getmember('代码/二进制.bin').gid, stream.getmember('代码/二进制.bin').mode))
        self.assertNotIn('private-fixture-value', json.dumps(result))
        self.assertNotIn('二进制', json.dumps(result, ensure_ascii=False))

    def test_late_content_change_invalidates_plan_without_hdd_bytes(self):
        command = self.command(); self.file.write_bytes(b'late edit')
        with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_PLAN_CHANGED'):
            self.capture.capture(command)
        self.assertEqual([], list(self.hdd.iterdir()))
        self.assertEqual(b'late edit', self.file.read_bytes())

    def test_live_attested_reader_blocks_capture_before_hdd_mutation(self):
        command = self.command()
        with self.engine.attested_payload(self.request):
            with self.assertRaisesRegex(fixture.files.Rejected, 'STORAGE_BUSY'):
                self.capture.capture(command)
        self.assertEqual([], list(self.hdd.iterdir()))

    def test_active_epoch_and_invalid_commands_are_refused_without_publication(self):
        command = self.command()
        for change in ({'expectedEpoch': True}, {'expectedEpoch': 1}, {'expectedEpoch': 4},
                       {'operationId': '../other'}, {'operationId': archives.ZERO},
                       {'planSha256': 'x' * 64}, {'unknown': True}):
            with self.subTest(change=change), self.assertRaises(fixture.files.Rejected):
                self.capture.capture(dict(command, **change))
        marker = self.root / (fixture.storage.LIFECYCLE + self.request['workspaceId'] + '.json')
        marker.unlink()
        with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_NOT_STOPPED'):
            self.capture.capture(command)
        self.assertEqual([], list(self.hdd.iterdir()))

    def test_partial_archive_is_retained_without_rewrite_or_source_deletion(self):
        command = self.command(); entry = self.entry(command)
        entry.mkdir(mode=0o700, parents=True); entry.parent.chmod(0o700)
        partial = entry / 'archive.partial'; partial.write_bytes(b'incomplete retained stream'); partial.chmod(0o600)
        inode = partial.stat().st_ino; before = self.snapshot()
        with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_INCOMPLETE'):
            self.capture.capture(command)
        self.assertEqual((inode, b'incomplete retained stream'), (partial.stat().st_ino, partial.read_bytes()))
        self.assertFalse((entry / 'receipt.json').exists()); self.assertEqual(before, self.snapshot())

    def test_real_process_death_on_both_sides_of_archive_rename_recovers_original_bytes(self):
        original = fixture.files.exchange
        for after in (False, True):
            command = self.command(); before = self.snapshot()
            def interrupted(source, name, target, leaf, flags):
                selected = name == 'archive.partial' and leaf == 'payload.tar.gz'
                if selected and not after: os.kill(os.getpid(), signal.SIGSTOP)
                result = original(source, name, target, leaf, flags)
                if selected and after: os.kill(os.getpid(), signal.SIGSTOP)
                return result
            child = os.fork()
            if child == 0:
                try:
                    with patch.object(fixture.files, 'exchange', interrupted): self.capture.capture(command)
                finally: os._exit(3)
            _, status = os.waitpid(child, os.WUNTRACED)
            self.assertTrue(os.WIFSTOPPED(status))
            os.kill(child, signal.SIGKILL); os.waitpid(child, 0)
            old = self.entry(command) / ('payload.tar.gz' if after else 'archive.partial')
            identity, content = old.stat().st_ino, hashlib.sha256(old.read_bytes()).hexdigest()
            result = self.capture.capture(command); archive = self.entry(command) / 'payload.tar.gz'
            self.assertEqual((identity, content), (archive.stat().st_ino, hashlib.sha256(archive.read_bytes()).hexdigest()))
            self.assertEqual(result, self.capture.verify(command, result['receiptSha256']))
            self.assertEqual(before, self.snapshot())

    def test_metadata_prefix_recovers_and_conflicting_staging_is_preserved(self):
        command = self.command(); result = self.capture.capture(command)
        receipt = self.entry(command) / 'receipt.json'; raw = receipt.read_bytes(); receipt.unlink()
        pending = self.entry(command) / '.receipt.json.pending'
        pending.write_bytes(raw[:11]); pending.chmod(0o600)
        self.assertEqual(result, self.capture.capture(command)); self.assertFalse(pending.exists())
        receipt.unlink(); pending.write_bytes(b'foreign prefix'); pending.chmod(0o600)
        with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_METADATA_CONFLICT'):
            self.capture.capture(command)
        self.assertEqual(b'foreign prefix', pending.read_bytes()); self.assertTrue(self.file.exists())

    def test_independent_hdd_verification_does_not_need_the_source_or_free_copy_capacity(self):
        command = self.command(); result = self.capture.capture(command)
        self.store.full = True
        self.assertEqual(result, self.capture.capture(command))
        self.target.rename(self.root / 'retained-in-unit-fixture')
        with patch.object(self.engine, 'locked_root', side_effect=AssertionError('must not open source')):
            self.assertEqual(result, self.capture.verify(command, result['receiptSha256']))

    def test_restore_without_source_rehashes_private_files_and_does_not_trust_tar_owners(self):
        command = self.command(); result = self.capture.capture(command)
        original = self.snapshot(); quotas = dict(self.quota.projects)
        retained = self.root / 'retained-in-unit-fixture'
        self.target.rename(retained)
        with (tempfile.TemporaryDirectory() as folder, self.engine.absolute(Path(folder)) as fd,
              patch.object(os, 'fstatvfs', fixture.real_fstatvfs)):
            with patch.object(self.engine, 'locked_root', side_effect=AssertionError('must not open source')):
                proof = self.capture.rehearse_restore(command, result['receiptSha256'], fd)
            self.assertEqual({k: result[k] for k in ('operationId', 'receiptSha256', 'archiveSha256',
                'archiveIndexSha256', 'entryCount', 'totalBytes')}, proof)
            restored = Path(folder)
            self.assertEqual(set(original), {str(p.relative_to(restored)) for p in [restored, *restored.rglob('*')]})
            for name, (_, checksum) in original.items():
                path = restored / name
                if checksum:
                    self.assertEqual(checksum, hashlib.sha256(path.read_bytes()).hexdigest())
                self.assertEqual((0, 0), (path.stat().st_uid, path.stat().st_gid))
                if name != '.':
                    source = retained / 'data' / name
                    self.assertEqual(stat.S_IMODE(source.stat().st_mode), stat.S_IMODE(path.stat().st_mode))
                    self.assertEqual(source.stat().st_mtime_ns, path.stat().st_mtime_ns)
            self.assertEqual(0o700, stat.S_IMODE(restored.stat().st_mode))
        retained.rename(self.target)
        self.assertEqual(original, self.snapshot()); self.assertEqual(quotas, self.quota.projects)
        self.assertEqual(result, self.capture.verify(command, result['receiptSha256']))

    @contextlib.contextmanager
    def bound_copy(self):
        command = self.command()
        result = self.capture.capture(command)
        receipt = result['receiptSha256']
        project = 1600000100
        with (tempfile.TemporaryDirectory(dir=self.mount) as folder, self.engine.absolute(Path(folder)) as fd,
              patch.object(os, 'fstatvfs', fixture.real_fstatvfs)):
            self.quota.attach(fd, project, 256)
            args = (command, receipt, fd, project)
            binding = self.capture.bind_restore_scratch(*args)
            self.capture.rehearse_restore(command, receipt, fd)
            yield Path(folder), args, binding, result

    @contextlib.contextmanager
    def partial_copy(self, size=65536 + 17):
        with self.bound_copy() as (folder, args, binding, result):
            output = folder / '代码/二进制.bin'
            output.chmod(0o600)
            os.truncate(output, size)
            flags = fixture.quota_module.PROJINHERIT
            with (patch.object(self.quota, 'PROJINHERIT', flags, create=True),
                  patch.object(self.quota, 'REALTIME_FLAGS', fixture.quota_module.REALTIME_FLAGS, create=True),
                  patch.object(self.quota, 'read_attributes', create=True, return_value=(flags, 0, 0, args[3], 0))):
                yield folder, output, (*args, binding), result

    @contextlib.contextmanager
    def managed_task(self, task_id=None):
        command = self.command()
        receipt = self.capture.capture(command)['receiptSha256']
        task_id = task_id or str(uuid.uuid4())
        path = self.root / ('.restore-' + task_id)
        path.mkdir(mode=0o700)
        with (tempfile.TemporaryDirectory(dir=self.mount) as journal,
              self.engine.absolute(Path(journal)) as directory,
              self.engine.absolute(path) as scratch,
              patch.object(os, 'fstatvfs', fixture.real_fstatvfs)):
            task = archives.RestoreTask(self.capture, task_id, directory, lambda *_: True)
            yield task, (command, receipt, scratch), path

    @contextlib.contextmanager
    def cleanup_task(self):
        with self.managed_task() as (task, args, path):
            token = task.submit_managed(*args)
            project = task.request(token)['projectId']
            flags = fixture.quota_module.PROJINHERIT
            with (patch.object(self.quota, 'PROJINHERIT', flags, create=True),
                  patch.object(self.quota, 'REALTIME_FLAGS', fixture.quota_module.REALTIME_FLAGS, create=True),
                  patch.object(self.quota, 'read_attributes', create=True, return_value=(flags, 0, 0, project, 0))):
                yield task, token, args[2], path

    def test_cancel_pending_requires_permission_and_empty_original_target(self):
        with self.cleanup_task() as (task, key, scratch, path):
            with patch.object(task, 'authorize', return_value=False):
                with self.assertRaisesRegex(fixture.files.Rejected, 'DENIED'):
                    task.cleanup(key, cancel=True)
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                task.cleanup(key, cancel=False)
            unexpected = path / 'extra'
            unexpected.write_bytes(b'unrelated')
            with self.assertRaises(fixture.files.Rejected):
                task.cleanup(key, cancel=True)
            self.assertEqual(b'unrelated', unexpected.read_bytes())
            unexpected.unlink()
            self.assertEqual('Cancelled', task.cleanup(key, cancel=True))
            self.assertFalse(path.exists())
            self.assertEqual('Cancelled', task.cleanup(key, cancel=True))
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                task.run(key, scratch)

    def test_cleanup_success_checks_bytes_and_refuses_cancel_or_link(self):
        with self.cleanup_task() as (task, key, scratch, path):
            task.run(key, scratch)
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                task.cleanup(key, cancel=True)
            binary = path / '代码/二进制.bin'
            outside = self.mount / 'alias'
            os.link(binary, outside)
            with self.assertRaises(fixture.files.Rejected):
                task.cleanup(key, cancel=False)
            outside.unlink()
            with binary.open('r+b') as stream:
                stream.write(b'!')
            os.utime(binary, ns=(self.file.stat().st_mtime_ns,) * 2)
            with self.assertRaises(fixture.files.Rejected):
                task.cleanup(key, cancel=False)
            self.assertTrue((path / '.env').exists())
            self.assertEqual('Succeeded', task.observe(key))

    def test_cancel_partial_reopens_after_first_unlink_and_rejects_recovery(self):
        with self.cleanup_task() as (task, key, scratch, path):
            binary = path / '代码/二进制.bin'
            write = os.write
            def interrupt(fd, block):
                if binary.exists() and os.path.samestat(binary.stat(), os.fstat(fd)):
                    write(fd, block[:12])
                    raise InterruptedError
                return write(fd, block)
            with patch.object(os, 'write', interrupt), self.assertRaises(InterruptedError):
                task.run(key, scratch)
            self.assertEqual(self.file.read_bytes()[:12], binary.read_bytes())
            unlink = os.unlink
            def stop(leaf, *, dir_fd):
                unlink(leaf, dir_fd=dir_fd)
                raise InterruptedError
            with patch.object(os, 'unlink', stop), self.assertRaises(InterruptedError):
                task.cleanup(key, cancel=True)
            self.assertFalse(binary.exists())
            self.assertEqual('Cleaning', task.observe(key))
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                task.run(key, scratch, recover=True)
            self.assertEqual('Cancelled', task.cleanup(key, cancel=True))
            self.assertFalse(path.exists())
            self.assertTrue(self.file.exists())

    def test_cleanup_rechecks_permission_after_intent_and_refuses_unrecorded_loss(self):
        with self.cleanup_task() as (task, key, scratch, path):
            task.run(key, scratch)
            original = task.authorize
            save = self.capture.durable_json
            def revoke(directory, name, value):
                save(directory, name, value)
                if name == 'cleanup.json':
                    task.authorize = lambda _, action: action != 'cleanup'
            with patch.object(self.capture, 'durable_json', revoke), self.assertRaisesRegex(fixture.files.Rejected, 'DENIED'):
                task.cleanup(key, cancel=False)
            self.assertEqual('Cleaning', task.observe(key))
            task.authorize = original
            (path / '代码/二进制.bin').unlink()
            with self.assertRaises((FileNotFoundError, fixture.files.Rejected)):
                task.cleanup(key, cancel=False)
            self.assertTrue((path / '.env').exists())
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                task.release(key)

    def test_cleanup_rejects_replacement_with_identical_contents_after_interruption(self):
        with self.cleanup_task() as (task, key, scratch, path):
            task.run(key, scratch)
            with patch.object(os, 'unlink', side_effect=InterruptedError), self.assertRaises(InterruptedError):
                task.cleanup(key, cancel=False)
            binary = path / '代码/二进制.bin'
            original = binary.stat()
            replacement = path / 'replacement'
            shutil.copyfile(binary, replacement)
            replacement.chmod(stat.S_IMODE(original.st_mode))
            os.utime(replacement, ns=(original.st_atime_ns, original.st_mtime_ns))
            os.replace(replacement, binary)
            self.assertNotEqual(original.st_ino, binary.stat().st_ino)
            with self.assertRaisesRegex(fixture.files.Rejected, 'DIRECTORY_CONFLICT'):
                task.cleanup(key, cancel=False)
            self.assertTrue(binary.exists())
            self.assertTrue((path / '.env').exists())

    def test_cleanup_refuses_missing_target_without_root_intent(self):
        with self.cleanup_task() as (task, key, scratch, path):
            with patch.object(os, 'unlink', side_effect=InterruptedError), self.assertRaises(InterruptedError):
                task.run(key, scratch)
                task.cleanup(key, cancel=False)
            retained = self.root / 'retained-copy'
            path.rename(retained)
            with self.assertRaises(FileNotFoundError):
                task.cleanup(key, cancel=False)
            self.assertEqual('Cleaning', task.observe(key))
            self.assertTrue((retained / '.env').exists())

    def test_cleanup_recovers_after_root_removal_before_receipt(self):
        with self.cleanup_task() as (task, key, scratch, path):
            task.run(key, scratch)
            save = self.capture.durable_json
            def interrupt(directory, name, value):
                if name == 'cleaned.json':
                    raise InterruptedError
                save(directory, name, value)
            with patch.object(self.capture, 'durable_json', interrupt), self.assertRaises(InterruptedError):
                task.cleanup(key, cancel=False)
            self.assertFalse(path.exists())
            self.assertEqual('Cleaning', task.observe(key))
            self.assertEqual('Cleaned', task.cleanup(key, cancel=False))
            self.assertEqual('Cleaned', task.observe(key))

    def test_managed_restore_reserves_separately_and_replays_after_attach_failure(self):
        original, = self.quota.projects
        # Deliberately collide with the workspace's first candidate.
        with self.managed_task(self.request['workspaceId']) as (task, args, path):
            self.quota.interrupt = True
            with self.assertRaisesRegex(self.quota.QuotaError, 'ATTACH_FAILED'):
                task.submit_managed(*args)
            self.quota.interrupt = False
            self.assertEqual(2, len(self.quota.projects))
            key = task.submit_managed(*args)
            self.assertEqual(key, task.submit_managed(*args))
            project = task.request(key)['projectId']
            self.assertNotEqual(original, project)
            self.assertEqual(2, len(self.quota.projects))
            with self.engine.attested_payload(self.request) as (_, bound):
                self.assertEqual(original, bound['projectId'])
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                task.release(key)
            claim = self.root / f'.quota-{project}.json'
            claim.write_bytes(self.engine.canonical(dict(task.request(key)['claim'], payloadInode=1)))
            with self.assertRaisesRegex(fixture.files.Rejected, 'DIRECTORY_CONFLICT'):
                task.run(key, args[2])
            self.assertFalse(any(path.iterdir()))

    def test_managed_restore_refuses_wrong_directory_busy_root_and_exhaustion(self):
        with self.managed_task() as (task, args, path):
            with tempfile.TemporaryDirectory(dir=self.mount) as other, self.engine.absolute(Path(other)) as target:
                with self.assertRaisesRegex(fixture.files.Rejected, 'TARGET_INVALID'):
                    task.submit_managed(*args[:2], target)
            with self.engine.locked_root(self.root_id, exclusive=False):
                with self.assertRaisesRegex(fixture.files.Rejected, 'BUSY'):
                    task.submit_managed(*args)
            with patch.object(self.quota, 'require_unused', side_effect=self.quota.QuotaError('QUOTA_ID_IN_USE')):
                with self.assertRaisesRegex(fixture.files.Rejected, 'PROJECT_IDS_BUSY'):
                    task.submit_managed(*args)
            self.assertEqual(1, len(self.quota.projects))
            self.assertFalse(any(path.iterdir()))

    def test_managed_restore_checks_storage_and_authority_before_use(self):
        with self.managed_task() as (task, args, path):
            with patch.object(task, 'authorize', return_value=False):
                with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_DENIED'):
                    task.submit_managed(*args)
            self.assertEqual(1, len(self.quota.projects))
            key = task.submit_managed(*args)
            config = self.config.read_bytes()
            changed = json.loads(config)
            changed['roots'][self.root_id]['reserveMiB'] += 1
            self.config.write_bytes(self.engine.canonical(changed))
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_CLAIM_CHANGED'):
                task.run(key, args[2])
            self.config.write_bytes(config)
            self.assertEqual('Pending', task.observe(key))
            self.assertFalse(any(path.iterdir()))
            self.assertEqual(key, task.submit_managed(*args))

    def test_managed_restore_release_survives_interruption_and_never_releases_reused_id(self):
        with self.managed_task() as (task, args, path):
            key = task.submit_managed(*args)
            project = task.request(key)['projectId']
            claim = self.root / f'.quota-{project}.json'
            flags = fixture.quota_module.PROJINHERIT
            with (patch.object(self.quota, 'PROJINHERIT', flags, create=True),
                  patch.object(self.quota, 'REALTIME_FLAGS', fixture.quota_module.REALTIME_FLAGS, create=True),
                  patch.object(self.quota, 'read_attributes', create=True, return_value=(flags, 0, 0, project, 0))):
                task.run(key, args[2])
            with self.assertRaisesRegex(fixture.files.Rejected, 'TARGET_PRESENT'):
                task.release(key)
            shutil.rmtree(path)
            with patch.object(task, 'authorize', return_value=False):
                with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_DENIED'):
                    task.release(key)
            original = claim.read_bytes()
            claim.write_bytes(self.engine.canonical(dict(restoreTaskId=str(uuid.uuid4()), projectId=project)))
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_CLAIM_CHANGED'):
                task.release(key)
            claim.write_bytes(original)
            with (patch.object(self.quota, 'release_empty', create=True,
                               side_effect=self.quota.QuotaError('QUOTA_STILL_REFERENCED')),
                  self.assertRaisesRegex(self.quota.QuotaError, 'STILL_REFERENCED')):
                task.release(key)
            self.assertTrue(claim.exists())
            def release(_, number, size):
                self.assertEqual((project, 256), (number, size))
                self.quota.projects.pop(number)
            with (patch.object(self.quota, 'release_empty', create=True, side_effect=release) as cleanup,
                  patch.object(os, 'unlink', side_effect=InterruptedError), self.assertRaises(InterruptedError)):
                task.release(key)
            cleanup.assert_called_once()
            self.assertTrue(claim.exists())
            task.release(key)
            self.assertFalse(claim.exists())
            claim.write_bytes(self.engine.canonical(dict(workspaceId=str(uuid.uuid4()), projectId=project)))
            claim.chmod(0o600)
            self.quota.projects[project] = (42, 512)
            task.release(key)
            self.assertTrue(claim.exists())
            self.assertEqual((42, 512), self.quota.projects[project])

    @contextlib.contextmanager
    def restore_task(self):
        command = self.command()
        receipt = self.capture.capture(command)['receiptSha256']
        project = 1600000100
        flags = fixture.quota_module.PROJINHERIT
        with (tempfile.TemporaryDirectory(dir=self.mount) as folder,
              tempfile.TemporaryDirectory(dir=self.mount) as journal,
              self.engine.absolute(Path(folder)) as scratch, self.engine.absolute(Path(journal)) as directory,
              patch.object(os, 'fstatvfs', fixture.real_fstatvfs),
              patch.object(self.quota, 'PROJINHERIT', flags, create=True),
              patch.object(self.quota, 'REALTIME_FLAGS', fixture.quota_module.REALTIME_FLAGS, create=True),
              patch.object(self.quota, 'read_attributes', create=True, return_value=(flags, 0, 0, project, 0))):
            self.quota.attach(scratch, project, 256)
            task_id = str(uuid.uuid4())
            granted = {'submit', 'observe', 'run', 'recover'}
            task = archives.RestoreTask(self.capture, task_id, directory,
                                        lambda key, action: key == task_id and action in granted)
            key = task.submit(command, receipt, scratch, project)
            self.assertEqual(key, task.submit(command, receipt, scratch, project))
            self.assertEqual('Pending', task.observe(key))
            try:
                yield task, key, scratch, Path(folder), Path(journal), granted
            finally:
                self.quota.projects.pop(project)

    def test_restore_task_survives_kill_and_requires_explicit_reauthorized_recovery(self):
        with self.restore_task() as (task, key, scratch, folder, journal, permissions):
            binary = folder / '代码/二进制.bin'
            pid = os.fork()
            if pid == 0:
                write = os.write
                def stop(fd, block):
                    if binary.exists() and os.path.samestat(os.fstat(fd), binary.stat()):
                        write(fd, block[:37])
                        os.fsync(fd)
                        os.kill(os.getpid(), signal.SIGKILL)
                    return write(fd, block)
                try:
                    with patch.object(os, 'write', stop):
                        task.run(key, scratch)
                finally:
                    os._exit(9)
            self.assertEqual(-signal.SIGKILL, os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1]))
            self.assertEqual(binary.read_bytes(), self.file.read_bytes()[:37])
            previous = binary.stat()
            with self.engine.absolute(journal) as fresh:
                new = archives.RestoreTask(self.capture, task.task_id, fresh, task.authorize)
                with new.locked(fresh, observe=True):
                    self.assertEqual('Interrupted', new.observe(key))
                with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                    new.run(key, scratch)
                permissions.remove('recover')
                with self.assertRaisesRegex(fixture.files.Rejected, 'DENIED'):
                    new.run(key, scratch, recover=True)
                self.assertEqual(binary.stat().st_size, 37)
                permissions.add('recover')
                result = new.run(key, scratch, recover=True)
                self.assertEqual('Succeeded', new.observe(key))
                self.assertTrue(os.path.samestat(previous, binary.stat()))
                self.assertEqual(self.file.read_bytes(), binary.read_bytes())
                with patch.object(self.capture, 'resume_restore', side_effect=AssertionError('replayed write')):
                    self.assertEqual(result, new.run(key, scratch, recover=True))
                    self.assertEqual(result, new.run(key, scratch))
                self.assertNotIn('private-fixture-value', (journal / 'completed.json').read_text())

    def test_restore_task_refuses_parallel_writer_and_mistaken_recovery(self):
        with self.restore_task() as (task, key, scratch, folder, journal, _):
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                task.run(key, scratch, recover=True)
            with task.locked(scratch), self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_BUSY'):
                task.run(key, scratch)
            self.assertEqual('Pending', task.observe(key))
            actual = codec.TreeArchive.resume_private_copy
            def concurrent(owner, *args, **kwargs):
                self.assertEqual('Running', task.observe(key))
                with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_BUSY'):
                    task.run(key, scratch, recover=True)
                return actual(owner, *args, **kwargs)
            with patch.object(codec.TreeArchive, 'resume_private_copy', concurrent):
                task.run(key, scratch)
            self.assertEqual('Succeeded', task.observe(key))

    def test_restore_task_rechecks_authority_before_bytes_and_receipt(self):
        for late in (False, True):
            with self.subTest(late=late), self.restore_task() as (task, key, scratch, folder, journal, permissions):
                old = task.authorize
                def authorize(task_id, action):
                    if action == 'run' and (journal / 'started.json').exists():
                        if not late or (folder / '.env').exists():
                            return False
                    return old(task_id, action)
                task.authorize = authorize
                with self.assertRaisesRegex(fixture.files.Rejected, 'DENIED'):
                    task.run(key, scratch)
                self.assertEqual('Interrupted', task.observe(key))
                self.assertEqual(late, (folder / '.env').exists())
                self.assertFalse((journal / 'completed.json').exists())
                task.authorize = old
                task.run(key, scratch, recover=True)
                permissions.remove('observe')
                with self.assertRaisesRegex(fixture.files.Rejected, 'DENIED'):
                    task.observe(key)

    def test_restore_task_checks_identity_before_starting(self):
        with self.restore_task() as (task, key, scratch, folder, journal, _):
            other = archives.RestoreTask(self.capture, str(uuid.uuid4()), task.journal, lambda *_: True)
            with self.assertRaisesRegex(fixture.files.Rejected, 'REQUEST_CHANGED'):
                other.run(key, scratch)
            with tempfile.TemporaryDirectory(dir=self.mount) as tmp, self.engine.absolute(Path(tmp)) as target:
                with self.assertRaisesRegex(self.quota.QuotaError, 'QUOTA_BINDING_CHANGED'):
                    task.run(key, target)
                project = task.request(key)['projectId']
                with patch.dict(self.quota.projects, {project: (os.fstat(target).st_ino, 256)}):
                    with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_BINDING_CHANGED'):
                        task.run(key, target)
                self.assertFalse(any(Path(tmp).iterdir()))
            self.assertFalse(any(folder.iterdir()))
            self.assertFalse((journal / 'started.json').exists())
            self.assertEqual('Pending', task.observe(key))

    def test_restore_task_refuses_completion_without_start_or_permission(self):
        with self.restore_task() as (task, key, scratch, folder, journal, permissions):
            permissions.remove('observe')
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_DENIED'):
                task.observe(key)
            permissions.add('observe')
            permissions.remove('run')
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_DENIED'):
                task.run(key, scratch)
            permissions.add('run')
            completed = journal / 'completed.json'
            record = dict(schemaVersion=1, taskId=task.task_id, requestSha256=key,
                          result=task.request(key)['expected'])
            completed.write_bytes(self.engine.canonical(record))
            completed.chmod(0o600)
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_JOURNAL_INVALID'):
                task.observe(key)
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_JOURNAL_INVALID'):
                task.run(key, scratch)
            self.assertFalse(any(folder.iterdir()))
            self.assertFalse((journal / 'started.json').exists())

    def test_restore_task_interrupted_receipt_requires_matching_prefix(self):
        with self.restore_task() as (task, key, scratch, folder, journal, _):
            pending = journal / '.completed.json.pending'
            save = self.capture.durable_json

            def interrupt(directory, name, value):
                if name != 'completed.json':
                    return save(directory, name, value)
                pending.write_bytes(self.engine.canonical(value)[:19])
                pending.chmod(0o600)
                raise InterruptedError

            with patch.object(self.capture, 'durable_json', interrupt), self.assertRaises(InterruptedError):
                task.run(key, scratch)
            binary = folder / '代码/二进制.bin'
            version = fixture.files.version(binary.stat())
            self.assertEqual('Interrupted', task.observe(key))
            prefix = pending.read_bytes()
            pending.write_bytes(b'!')
            with self.assertRaisesRegex(fixture.files.Rejected, 'METADATA_CONFLICT'):
                task.run(key, scratch, recover=True)
            self.assertEqual(b'!', pending.read_bytes())
            self.assertFalse((journal / 'completed.json').exists())
            pending.write_bytes(prefix)
            task.run(key, scratch, recover=True)
            self.assertFalse(pending.exists())
            self.assertEqual('Succeeded', task.observe(key))
            self.assertEqual(version, fixture.files.version(binary.stat()))

    def test_restore_task_rejects_changed_request_or_receipt(self):
        with self.restore_task() as (task, key, scratch, folder, journal, _):
            with self.assertRaisesRegex(fixture.files.Rejected, 'REQUEST_CHANGED'):
                task.run('0' * 64, scratch)
            self.assertFalse(any(folder.iterdir()))
            task.run(key, scratch)
            completed = journal / 'completed.json'
            record = json.loads(completed.read_bytes())
            record['result']['totalBytes'] += 1
            completed.write_bytes(self.engine.canonical(record))
            with self.assertRaises(fixture.files.Rejected):
                task.observe(key)
            with self.assertRaises(fixture.files.Rejected):
                task.run(key, scratch)

    def test_resume_appends_only_the_missing_bytes_even_after_another_interruption(self):
        with self.partial_copy() as (folder, output, args, result):
            original = self.file.read_bytes()
            first = output.stat()
            other = (folder / '.env').stat()
            write = os.write
            def stop(fd, block):
                self.assertEqual(block, original[first.st_size:])
                write(fd, block[:3])
                raise InterruptedError()
            with patch.object(os, 'write', stop), self.assertRaises(InterruptedError):
                self.capture.resume_restore(*args)
            self.assertEqual(output.read_bytes(), original[:first.st_size + 3])
            proof = self.capture.resume_restore(*args)
            self.assertEqual(result['archiveSha256'], proof['archiveSha256'])
            self.assertEqual(output.read_bytes(), original)
            self.assertTrue(os.path.samestat(first, output.stat()))
            self.assertEqual(self.file.stat().st_mtime_ns, output.stat().st_mtime_ns)
            self.assertEqual(0o751, stat.S_IMODE(output.stat().st_mode))
            self.assertEqual(other.st_ctime_ns, (folder / '.env').stat().st_ctime_ns)
            with patch.object(os, 'write', side_effect=AssertionError('must not rewrite files')):
                self.assertEqual(proof, self.capture.resume_restore(*args))

    def test_resume_finishes_directory_creation_only_in_original_order(self):
        with self.partial_copy() as (folder, output, args, _):
            output.unlink()
            (folder / '.env').unlink()
            (folder / 'empty').rmdir()
            with self.assertRaisesRegex(fixture.files.Rejected, 'CONTENT_INVALID'):
                self.capture.resume_restore(*args)
            self.assertFalse((folder / 'empty').exists())
            (folder / '代码').rmdir()
            self.capture.resume_restore(*args)
            self.assertTrue((folder / 'empty').is_dir())
            self.assertEqual(output.read_bytes(), self.file.read_bytes())

    def test_resume_rechecks_binding_after_reading_before_appending(self):
        with self.partial_copy() as (_, output, args, _):
            before = output.read_bytes()
            with (patch.object(self.capture, '_scratch_identity', side_effect=[args[-1], '0' * 64]),
                  self.assertRaisesRegex(fixture.files.Rejected, 'BINDING_CHANGED')):
                self.capture.resume_restore(*args)
            self.assertEqual(output.read_bytes(), before)

    def test_resume_writes_missing_files_in_archive_order(self):
        with self.partial_copy() as (folder, output, args, _):
            output.unlink()
            first = folder / '.env'
            os.truncate(first, 4)
            first.chmod(0o600)
            self.capture.resume_restore(*args)
            self.assertEqual(first.read_bytes(), b'private-fixture-value')
            self.assertEqual(output.read_bytes(), self.file.read_bytes())

    def test_resume_refuses_out_of_order_or_changed_prefix_without_writing(self):
        with self.partial_copy() as (folder, output, args, _):
            before = output.read_bytes()
            output.write_bytes(before[:-1] + bytes([before[-1] ^ 1]))
            damaged = output.read_bytes()
            with self.assertRaisesRegex(fixture.files.Rejected, 'CONTENT_INVALID'):
                self.capture.resume_restore(*args)
            self.assertEqual(output.read_bytes(), damaged)
            output.write_bytes(before)
            (folder / '.env').unlink()
            with self.assertRaisesRegex(fixture.files.Rejected, 'CONTENT_INVALID'):
                self.capture.resume_restore(*args)
            self.assertFalse((folder / '.env').exists())
            self.assertEqual(output.read_bytes(), before)

    def test_resume_refuses_wrong_project_binding_hardlink_extra_and_no_headroom(self):
        with self.partial_copy(0) as (folder, output, args, _):
            with self.assertRaisesRegex(fixture.files.Rejected, 'BINDING_CHANGED'):
                self.capture.resume_restore(*args[:-1], '0' * 64)
            for flags, project in [(self.quota.PROJINHERIT, 7), (0, args[3]),
                                   (self.quota.PROJINHERIT | self.quota.REALTIME_FLAGS, args[3])]:
                with (patch.object(self.quota, 'read_attributes', return_value=(flags, 0, 0, project, 0)),
                      self.assertRaisesRegex(fixture.files.Rejected, 'PROJECT_CHANGED')):
                    self.capture.resume_restore(*args)
            with (patch.object(os, 'fstatvfs', return_value=SimpleNamespace(
                    f_flag=0, f_bavail=0, f_frsize=4096, f_favail=100)),
                  self.assertRaisesRegex(fixture.files.Rejected, 'CAPACITY_REQUIRED')):
                self.capture.resume_restore(*args)
            extra = folder / 'unexpected'
            extra.symlink_to(self.file)
            with self.assertRaisesRegex(fixture.files.Rejected, 'CONTENT_INVALID'):
                self.capture.resume_restore(*args)
            self.assertTrue(extra.is_symlink())
            extra.unlink()
            os.link(output, self.mount / 'linked')
            with self.assertRaisesRegex(fixture.files.Rejected, 'TARGET_UNSAFE'):
                self.capture.resume_restore(*args)
            self.assertEqual(b'', output.read_bytes())

    def test_interrupted_inspection_accepts_pending_directory_metadata_without_finalizing(self):
        with self.bound_copy() as (folder, args, binding, result):
            code = folder / '代码'
            code.chmod(0o700)
            os.utime(code, ns=(42, 42))
            before = code.stat()
            self.assertEqual(dict(operationId=result['operationId'], state='Interrupted',
                                  entryCount=result['entryCount'], totalBytes=result['totalBytes']),
                             self.capture.inspect_interrupted_restore(*args, binding))
            self.assertEqual(before.st_ctime_ns, code.stat().st_ctime_ns)
            self.assertEqual(42, code.stat().st_mtime_ns)
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_TARGET_NOT_EMPTY'):
                self.capture.bind_restore_scratch(*args)

    def test_interrupted_inspection_rejects_replacement_quota_and_changed_registration(self):
        with self.bound_copy() as (folder, args, binding, _):
            command, receipt, fd, project = args
            for invalid in [None, 'invalid', '0' * 64]:
                with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_BINDING'):
                    self.capture.inspect_interrupted_restore(*args, invalid)
            with self.assertRaises(self.quota.QuotaError):
                self.capture.inspect_interrupted_restore(command, receipt, fd, project + 1, binding)
            with (tempfile.TemporaryDirectory(dir=self.mount) as other,
                  self.engine.absolute(Path(other)) as replacement):
                self.quota.projects[project] = (os.fstat(replacement).st_ino, 256)
                with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_BINDING_CHANGED'):
                    self.capture.inspect_interrupted_restore(command, receipt, replacement, project, binding)
                self.quota.projects[project] = (os.fstat(fd).st_ino, 256)
            self.root_config['reserveMiB'] = 1024
            self.write_config(quota=True)
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_BINDING_CHANGED'):
                self.capture.inspect_interrupted_restore(*args, binding)
            self.assertEqual(b'private-fixture-value', (folder / '.env').read_bytes())

    def test_interrupted_inspection_rechecks_mount_project_and_hdd_before_returning(self):
        with self.bound_copy() as (folder, args, binding, _):
            for method, change, error in [
                ('attest_mount', patch.object(self.engine, 'attest_mount', return_value='other-mount'),
                 'RESTORE_VOLUME_MISMATCH'),
                ('quota', patch.object(self.quota, 'verify', side_effect=[None, fixture.files.Rejected('QUOTA_CHANGED')]),
                 'QUOTA_CHANGED'),
                ('hdd', patch.object(self.store, 'recheck', side_effect=fixture.files.Rejected('HDD_CHANGED')),
                 'HDD_CHANGED'),
            ]:
                with self.subTest(method=method), change, self.assertRaisesRegex(fixture.files.Rejected, error):
                    self.capture.inspect_interrupted_restore(*args, binding)
            self.assertEqual(b'private-fixture-value', (folder / '.env').read_bytes())

    def test_interrupted_inspection_preserves_unknown_and_damaged_files(self):
        with self.bound_copy() as (folder, args, binding, _):
            extra = folder / 'extra'
            extra.symlink_to(self.file)
            with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_CONTENT_INVALID'):
                self.capture.inspect_interrupted_restore(*args, binding)
            self.assertTrue(extra.is_symlink())
            extra.unlink()
            output = folder / '.env'
            stamp = output.stat().st_mtime_ns
            broken = b'x' * output.stat().st_size
            output.write_bytes(broken)
            os.utime(output, ns=(stamp, stamp))
            with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_CONTENT_INVALID'):
                self.capture.inspect_interrupted_restore(*args, binding)
            self.assertEqual(broken, output.read_bytes())
            output.unlink()
            with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_CONTENT_INVALID'):
                self.capture.inspect_interrupted_restore(*args, binding)
            self.assertFalse(output.exists())

    def test_restore_refuses_bad_binding_same_disk_nonprivate_full_and_nonempty_targets(self):
        command = self.command(); result = self.capture.capture(command)
        receipt = result['receiptSha256']
        with self.engine.absolute(self.hdd) as fd, self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_TARGET_INVALID'):
            self.capture.rehearse_restore(command, receipt, fd)
        with (tempfile.TemporaryDirectory() as folder, self.engine.absolute(Path(folder)) as fd,
              patch.object(os, 'fstatvfs', fixture.real_fstatvfs)):
            with self.assertRaisesRegex(fixture.files.Rejected, 'RECEIPT_CHANGED'):
                self.capture.rehearse_restore(command, '0' * 64, fd)
            os.fchmod(fd, 0o755)
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_TARGET_INVALID'):
                self.capture.rehearse_restore(command, receipt, fd)
            os.fchmod(fd, 0o700)
            with patch.object(archives, 'RESERVE_BYTES', 2**80), self.assertRaisesRegex(
                    fixture.files.Rejected, 'RESTORE_CAPACITY_REQUIRED'):
                self.capture.rehearse_restore(command, receipt, fd)
            self.assertFalse(os.listdir(fd))
            sentinel = Path(folder) / 'keep'; sentinel.write_bytes(b'untouched')
            with self.assertRaisesRegex(fixture.files.Rejected, 'TARGET_NOT_EMPTY'):
                self.capture.rehearse_restore(command, receipt, fd)
            self.assertEqual(['keep'], os.listdir(fd)); self.assertEqual(b'untouched', sentinel.read_bytes())

    def test_restore_checks_project_and_filesystem_space_separately_on_same_mount(self):
        command = self.command(); result = self.capture.capture(command)
        receipt = result['receiptSha256']
        with (tempfile.TemporaryDirectory(dir=self.mount) as folder, self.engine.absolute(Path(folder)) as fd,
              self.engine.absolute(Path(folder).parent) as volume, self.engine.absolute(self.hdd) as other):
            with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_VOLUME_MISMATCH'):
                self.capture.rehearse_restore(command, receipt, fd, volume=other)
            def space(descriptor):
                self.assertIn(descriptor, (fd, volume))
                return SimpleNamespace(f_bavail=blocks[descriptor], f_frsize=4096, f_favail=65536)
            with patch.object(os, 'fstatvfs', space):
                for local, disk in [(1, 262144), (65536, 131072)]:
                    blocks = {fd: local, volume: disk}
                    with self.assertRaisesRegex(fixture.files.Rejected, 'RESTORE_CAPACITY_REQUIRED'):
                        self.capture.rehearse_restore(command, receipt, fd, volume=volume)
                    self.assertFalse(os.listdir(fd))
                blocks = {fd: 65536, volume: 262144}
                proof = self.capture.rehearse_restore(command, receipt, fd, volume=volume)
                self.assertEqual(result['archiveSha256'], proof['archiveSha256'])

    def test_restore_rejects_damaged_output_and_a_changed_hdd_after_copy(self):
        command = self.command(); result = self.capture.capture(command)
        original = self.snapshot()
        for fault in ('content', 'hdd'):
            with (self.subTest(fault=fault), tempfile.TemporaryDirectory() as folder,
                  self.engine.absolute(Path(folder)) as fd, patch.object(os, 'fstatvfs', fixture.real_fstatvfs)):
                inspect = codec.TreeArchive.inspect
                def damage(engine, *args, **kwargs):
                    value = inspect(engine, *args, **kwargs)
                    if kwargs.get('write_file'):
                        output = Path(folder) / '代码/二进制.bin'
                        with output.open('r+b') as dest:
                            dest.write(b'X')
                        os.utime(output, ns=(1712345678123456789, 1712345678123456789))
                    return value
                if fault == 'content':
                    with patch.object(codec.TreeArchive, 'inspect', damage), self.assertRaisesRegex(
                            fixture.files.Rejected, 'FILES_ARCHIVE_CONTENT_INVALID'):
                        self.capture.rehearse_restore(command, result['receiptSha256'], fd)
                else:
                    with patch.object(self.store, 'recheck', side_effect=fixture.files.Rejected('HDD_CHANGED')), self.assertRaisesRegex(
                            fixture.files.Rejected, 'HDD_CHANGED'):
                        self.capture.rehearse_restore(command, result['receiptSha256'], fd)
                self.assertTrue((Path(folder) / '代码/二进制.bin').exists())
            self.assertFalse(Path(folder).exists())
        self.assertEqual(original, self.snapshot())

    def test_corrupt_archive_or_wrong_receipt_digest_is_rejected(self):
        command = self.command(); result = self.capture.capture(command)
        with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_RECEIPT_CHANGED'):
            self.capture.verify(command, 'f' * 64)
        archive = self.entry(command) / 'payload.tar.gz'
        body = archive.read_bytes(); archive.write_bytes(body[:-10])
        with self.assertRaises(fixture.files.Rejected): self.capture.verify(command, result['receiptSha256'])
        self.assertTrue(self.file.exists())

    def test_durable_binding_does_not_pin_transient_mount_id_or_loop_number(self):
        command = self.command(); result = self.capture.capture(command)
        self.store.proof.update(mountId='unit-remounted', device='unit-new-loop')
        self.assertEqual(result, self.capture.verify(command, result['receiptSha256']))
        self.assertEqual(result, self.capture.capture(command))

    def test_symlink_hardlink_and_nonprivate_archive_are_refused_without_external_changes(self):
        command = self.command(); result = self.capture.capture(command)
        archive = self.entry(command) / 'payload.tar.gz'; retained = archive.with_name('retained')
        archive.rename(retained); external = self.mount / 'external'; external.write_bytes(b'outside')
        archive.symlink_to(external)
        with self.assertRaises((fixture.files.Rejected, OSError)): self.capture.verify(command, result['receiptSha256'])
        self.assertEqual(b'outside', external.read_bytes()); archive.unlink(); os.link(retained, archive)
        with self.assertRaises(fixture.files.Rejected): self.capture.verify(command, result['receiptSha256'])
        archive.unlink(); retained.rename(archive); archive.chmod(0o644)
        with self.assertRaises(fixture.files.Rejected): self.capture.verify(command, result['receiptSha256'])

    def test_extended_metadata_and_special_objects_are_not_silently_lost(self):
        for special in ('xattr', 'setgid', 'symlink', 'inode-flag'):
            with self.subTest(special=special):
                if special == 'xattr': os.setxattr(self.file, 'user.qa-fixture', b'value')
                elif special == 'setgid': self.file.chmod(0o2751)
                elif special == 'symlink': (self.payload / 'link').symlink_to(self.file)
                else:
                    with self.file.open('rb') as stream:
                        original = fcntl.ioctl(stream.fileno(), archives.GET_FLAGS, bytes(8))
                        fcntl.ioctl(stream.fileno(), 0x40086602, struct.pack('=Q', struct.unpack('=I', original[:4])[0] | 0x40))
                with self.assertRaises(fixture.files.Rejected): self.capture.plan(self.request, 2)
                if special == 'xattr': os.removexattr(self.file, 'user.qa-fixture')
                elif special == 'setgid': self.file.chmod(0o751)
                elif special == 'symlink': (self.payload / 'link').unlink()
                else:
                    with self.file.open('rb') as stream: fcntl.ioctl(stream.fileno(), 0x40086602, original)
        self.assertEqual([], list(self.hdd.iterdir()))

    def test_full_target_fails_before_archive_creation_and_allows_same_operation_retry(self):
        command = self.command(); self.store.full = True
        with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_CAPACITY_REQUIRED'):
            self.capture.capture(command)
        self.assertFalse((self.entry(command) / 'archive.partial').exists()); self.assertTrue(self.file.exists())
        self.store.full = False
        result = self.capture.capture(command)
        self.assertEqual(result, self.capture.verify(command, result['receiptSha256']))

    def test_history_bound_allows_original_replay_but_not_a_new_capture(self):
        command = self.command(); result = self.capture.capture(command)
        with patch.object(archives, 'MAX_CAPTURES', 1):
            self.assertEqual(result, self.capture.capture(command))
            with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_HISTORY_LIMIT'):
                self.capture.capture(dict(command, operationId=str(uuid.uuid4())))

    def test_changed_hdd_proof_or_quota_claim_blocks_capture(self):
        command = self.command(); self.store.proof['declared'] = 'changed'
        with self.assertRaisesRegex(fixture.files.Rejected, 'ARCHIVE_PLAN_CHANGED'): self.capture.capture(command)
        self.store.proof['declared'] = 'unit-test-double'
        project = next(iter(self.quota.projects)); self.quota.projects[project] = (1, 1)
        with self.assertRaises(fixture.quota_module.QuotaError): self.capture.capture(command)
        self.assertEqual([], list(self.hdd.iterdir()))


if __name__ == '__main__':
    unittest.main()
