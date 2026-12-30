"""Guest only. Two disposable ext4 filesystems, no host block devices or network."""
import errno
import hashlib
import re
import sys
import json
import os
from pathlib import Path
import signal
import stat
import tempfile
import uuid

from validate_development_archives_native import command, identity, load, physical, save, writer, SIZE


def exercise(runtime, backup, run):
    modules = Path(__file__).resolve().parent
    files, storage, quota, lifecycle, tree, codec, archives = (load(modules, name) for name in (
        'files', 'development-storage', 'development-project-quota', 'development-lifecycle',
        'file-tree', 'tree-archive', 'development-archives'))
    driver = storage.WorkspaceStorage(files, quota=quota)
    cut = (modules / 'power-cut').exists()
    partial = (modules / 'partial-file').exists()
    cleanup_cut = (modules / 'cleanup-cut').exists()
    assert not (partial and cleanup_cut) and (cut or not (partial or cleanup_cut))
    cut_size = 65536 + 137
    recovering = len(sys.argv) == 2
    assert len(sys.argv) == 1 or (cut and recovering)
    boot = str(uuid.UUID(Path('/proc/sys/kernel/random/boot_id').read_text().strip()))
    journal = runtime / 'interruption.json'
    task_root = runtime / 'restore-task'
    task_id = str(uuid.uuid5(uuid.UUID(run), 'restore-task'))

    def stop_vm():
        sha = hashlib.sha256(journal.read_bytes()).hexdigest()
        os.sync()
        print('WD_CUT_READY', run, boot, sha, 'END', flush=True)
        os.kill(os.getpid(), signal.SIGSTOP)
        raise AssertionError('Unexpected resume')

    def authorize(expected, action):
        return expected == task_id and action in ('submit', 'observe', 'recover' if recovering else 'run', 'cleanup', 'release')
    project = None
    evidence = dict(boot=boot)
    for path, check in [(runtime, driver.require_nvme), (backup, driver.require_hdd)]:
        assert path.is_mount()
        check(identity(driver, path)['device'])
        if recovering:
            assert stat.S_IMODE(path.stat().st_mode) == 0o700
        else:
            assert {p.name for p in path.iterdir()} == {'lost+found'}
            path.chmod(0o700)
    assert runtime.stat().st_dev != backup.stat().st_dev
    root = 'restore-test'
    storage.BASE = runtime / 'registered'
    storage.CONFIG = runtime / 'storage.json'
    pending = storage.BASE / root / ('.restore-' + task_id)
    data = bytes(range(256)) * 4097
    timestamp = 1712345678123456789
    target = backup / 'mount'
    image = backup / '.whaledeck-development-disks' / 'archive.ext4'
    archives.LAYOUT = runtime / 'layout.json'
    if recovering:
        raw = journal.read_bytes()
        assert hashlib.sha256(raw).hexdigest() == sys.argv[1]
        state = json.loads(raw)
        assert state['run'] == run and state['boot'] != boot and 1600000000 <= state['project'] <= 1600000031
        project = state['project']
        command_data, result, before = state['command'], state['result'], state['before']
        request = command_data['storage']
        workspace = storage.BASE / root / str(uuid.UUID(request['workspaceId']))
        payload = workspace / 'data'
        assert not workspace.exists() and workspace.with_name('retained').is_dir()
    else:
        storage.BASE.mkdir(mode=0o700)
        (storage.BASE / root).mkdir(mode=0o700)
        save(storage.CONFIG, dict(schemaVersion=2, roots={root: dict(mountPoint=str(runtime),
            filesystemUuid=run, reserveMiB=512, projectIdStart=1600000000, projectIdEnd=1600000031)}))
        request = dict(schemaVersion=1, rootId=root, workspaceId=str(uuid.uuid4()),
                       environmentSha256='a' * 64, diskMiB=256)
        driver.allocate(request)
        workspace = storage.BASE / root / request['workspaceId']
        payload = workspace / 'data'
        work = payload / 'work'
        work.mkdir(mode=0o700)
        os.chown(work, 65534, 65534)
        with driver.absolute(work) as fd:
            writer(fd, 'too-large', 260 * 1024**2, errno.EDQUOT)
        (work / 'too-large').unlink()
        binary = work / '测试.bin'
        binary.write_bytes(data)
        binary.chmod(0o750)
        os.chown(binary, 65534, 65534)
        os.utime(binary, ns=(timestamp, timestamp))
        (work / 'empty').mkdir()
        (work / '.env').write_bytes(b'qa-only')
        stop = dict(storage=request, action='stop', expectedEpoch=1, operationId='', planSha256='', storageProofSha256='')
        manager = lifecycle.Lifecycle(driver)
        plan = manager.run(stop)
        manager.run(dict(stop, operationId=str(uuid.uuid4()), planSha256=plan['planSha256'],
                         storageProofSha256=plan['storageProofSha256']), apply=True)
        before = physical(driver, quota, request, payload)
        target.mkdir(mode=0o700)
        original = identity(driver, target)
        image.parent.mkdir(mode=0o700)
        with image.open('xb') as stream:
            os.posix_fallocate(stream.fileno(), 0, SIZE)
            os.fsync(stream.fileno())
        # Match the deployed archive volume's allocation and initialization flags.
        command('mkfs.ext4', '-q', '-F', '-m', '0', '-O', 'project,quota', '-E',
                'quotatype=prjquota,nodiscard,lazy_itable_init=0,lazy_journal_init=0', str(image))
        with image.open('rb') as stream:
            os.fsync(stream.fileno())
            info = os.fstat(stream.fileno())
            assert info.st_size == SIZE and info.st_blocks * 512 >= SIZE
        outer = command('blkid', '-s', 'UUID', '-o', 'value', '/dev/vdb')
        inner = command('blkid', '-p', '-s', 'UUID', '-o', 'value', str(image))
        archive = dict(target=str(target), image=str(image), original=original, filesystemUuid=outer, sizeBytes=SIZE)
        layout = dict(runtime={}, archive=archive)
        save(archives.LAYOUT, dict(schemaVersion=1, plan=layout, phase='ready', planSha256=archives.digest(driver, layout),
            images=dict(runtime={}, archive=dict(inode=image.stat().st_ino, uuid=inner, phase='mounted'))))
    command('mount', '-o', 'loop,nodev,nosuid,noexec', str(image), str(target))
    try:
        command('udevadm', 'settle', '--timeout=20')
        target.chmod(0o700)
        engine = archives.DevelopmentArchives(driver, tree.FileTreeManifest, codec.TreeArchive,
                                              archives.HddArchiveStorage(driver))
        if not recovering:
            command_data = dict(storage=request, expectedEpoch=2, operationId=str(uuid.uuid4()),
                                planSha256=engine.plan(request, 2)['planSha256'])
            result = engine.capture(command_data)
        receipt = result['receiptSha256']
        assert engine.verify(command_data, receipt) == result
        retained = workspace.with_name('retained')
        if not recovering:
            workspace.rename(retained)
        if cut and not recovering and not cleanup_cut:
            pending.mkdir(mode=0o700)
            task_root.mkdir(mode=0o700)
            with driver.absolute(pending) as fd, driver.absolute(task_root) as task_dir:
                task = archives.RestoreTask(engine, task_id, task_dir, authorize)
                request_sha = task.submit_managed(command_data, receipt, fd)
                project = task.request(request_sha)['projectId']
                assert 1600000000 <= project <= 1600000031
                assert project == quota.read_attributes(fd)[3]
                assert task.submit_managed(command_data, receipt, fd) == request_sha
                assert task.observe(request_sha) == 'Pending'
                save(journal, dict(run=run, boot=boot, command=command_data, result=result, taskSha256=request_sha,
                                   before=before, project=project, inode=os.fstat(fd).st_ino))
                if partial:
                    write = os.write
                    def cut_write(output, block):
                        file = pending / 'work/测试.bin'
                        if not file.exists() or not os.path.samestat(file.stat(), os.fstat(output)):
                            return write(output, block)
                        left = cut_size - os.fstat(output).st_size
                        assert left > 0
                        count = write(output, block[:left])
                        if count == left:
                            stop_vm()
                        return count
                    os.write = cut_write
                else:
                    inspect = codec.TreeArchive.inspect
                    def halt(self, *args, **kwargs):
                        answer = inspect(self, *args, **kwargs)
                        if kwargs.get('write_file') and (pending / 'work/测试.bin').is_file():
                            stop_vm()
                        return answer
                    codec.TreeArchive.inspect = halt
                task.run(request_sha, fd)
                raise AssertionError('Restore interruption missed')
        if recovering and not cleanup_cut:
            with driver.absolute(pending) as fd:
                binary = pending / 'work/测试.bin'
                previous = binary.stat()
                assert previous.st_size == (cut_size if partial else len(data))
                assert binary.read_bytes() == data[:previous.st_size]
                with driver.absolute(task_root) as task_dir:
                    task = archives.RestoreTask(engine, task_id, task_dir, authorize)
                    request_sha = state['taskSha256']
                    assert task.observe(request_sha) == 'Interrupted'
                    if not partial:
                        binding = task.request(request_sha)['binding']
                        interrupted = engine.inspect_interrupted_restore(command_data, receipt, fd, project, binding)
                        assert interrupted == dict(operationId=command_data['operationId'], state='Interrupted',
                                                   entryCount=result['entryCount'], totalBytes=result['totalBytes'])
                        evidence.update(interrupted=interrupted)
                    proof = task.run(request_sha, fd, recover=True)
                    assert task.observe(request_sha) == 'Succeeded'
                    version = files.version(binary.stat())
                    assert task.run(request_sha, fd, recover=True) == proof
                    assert files.version(binary.stat()) == version
                    evidence.update(taskStates=['Pending', 'Interrupted', 'Succeeded'], replayUnchanged=True)
                assert proof == {k: result[k] for k in ('operationId', 'receiptSha256', 'archiveSha256',
                                                        'archiveIndexSha256', 'entryCount', 'totalBytes')}
                assert os.path.samestat(previous, binary.stat())
                assert binary.stat().st_mtime_ns == timestamp and stat.S_IMODE(binary.stat().st_mode) == 0o750
                evidence.update(sameInode=True, resumedBytes=len(data) - previous.st_size)
                assert os.fstat(fd).st_ino == state['inode']
                quota.verify(fd, project, 256)
                assert quota.read_quota(fd, project)[2] >= len(data)
                assert (pending / 'work/测试.bin').read_bytes() == data
                evidence.update(journal=sys.argv[1], interruptedBytes=previous.st_size)
            with driver.absolute(task_root) as task_dir, driver.absolute(runtime) as mount:
                task = archives.RestoreTask(engine, task_id, task_dir, authorize)
                assert task.cleanup(request_sha, cancel=False) == 'Cleaned'
                assert not pending.exists()
                task.release(request_sha)
                task.release(request_sha)
                quota.require_unused(mount, project)
                assert not (pending.parent / f'.quota-{project}.json').exists()
                evidence.update(managedRelease=True)
            assert engine.verify(command_data, receipt) == result
        if not cut:
            from workspace_restore_scheduler_guest import exercise as exercise_scheduler
            from workspace_restore_rpc_guest import agent
            with agent(run) as rpc:
                project = exercise_scheduler(run, command_data, receipt, data, rpc)
                evidence['agentRpcPassed'] = rpc is not None
            with driver.absolute(runtime) as mount:
                quota.require_unused(mount, project)
            assert engine.verify(command_data, receipt) == result
            evidence.update(schedulerPassed=True, restoreRemovalPassed=True, restoreObserverPassed=True, transportRetainedPrefixBytes=37)
        # A second private copy is cancelled after a partial file. Kill
        # cleanup after one unlink and reopen the journal before retrying.
        cancel_id = str(uuid.uuid5(uuid.UUID(run), 'cancel-copy'))
        cancel_path = storage.BASE / root / ('.restore-' + cancel_id)
        cancel_journal = runtime / 'cancel-task'
        def allowed(expected, action):
            return expected == cancel_id and action in ('submit', 'run', 'cancel', 'observe', 'release')
        binary = cancel_path / 'work/测试.bin'
        remaining = cancel_path / 'work/.env'
        if cleanup_cut and recovering:
            token, number = state['taskSha256'], project
            assert cancel_path.stat().st_ino == state['inode'] and not binary.exists()
            assert remaining.stat().st_ino == state['retainedInode'] and remaining.read_bytes() == b'qa-only'
            with driver.absolute(cancel_journal) as log, driver.absolute(cancel_path) as scratch:
                quota.verify(scratch, number, 256)
                observer = archives.RestoreTask(engine, cancel_id, log,
                    lambda expected, action: expected == cancel_id and action == 'observe')
                assert observer.observe(token) == 'Cleaning'
                try:
                    observer.cleanup(token, cancel=True)
                except files.Rejected as exc:
                    assert str(exc) == 'WORKSPACE_STORAGE_ARCHIVE_RESTORE_DENIED'
                else:
                    raise AssertionError('Cleanup ran without renewed authorization')
                assert remaining.stat().st_ino == state['retainedInode'] and remaining.read_bytes() == b'qa-only'
                evidence.update(journal=sys.argv[1], cleanupRestarted=True, unauthorizedCleanupDenied=True)
        else:
            cancel_path.mkdir(mode=0o700)
            cancel_journal.mkdir(mode=0o700)
            with driver.absolute(cancel_journal) as log, driver.absolute(cancel_path) as scratch:
                cancel_task = archives.RestoreTask(engine, cancel_id, log, allowed)
                token = cancel_task.submit_managed(command_data, receipt, scratch)
                number = cancel_task.request(token)['projectId']
                child = os.fork()
                if child == 0:
                    write = os.write
                    def stop_write(output, block):
                        if binary.exists() and os.path.samestat(binary.stat(), os.fstat(output)):
                            assert write(output, block[:37]) == 37
                            os.fsync(output)
                            os.kill(os.getpid(), signal.SIGKILL)
                        return write(output, block)
                    try:
                        os.write = stop_write
                        cancel_task.run(token, scratch)
                    except Exception as error:
                        diagnostic(error)
                    finally:
                        os._exit(9)
                assert os.waitstatus_to_exitcode(os.waitpid(child, 0)[1]) == -signal.SIGKILL
                assert binary.read_bytes() == data[:37] and cancel_task.observe(token) == 'Interrupted'
            with driver.absolute(cancel_journal) as log:
                cancel_task = archives.RestoreTask(engine, cancel_id, log, allowed)
                if cleanup_cut:
                    save(journal, dict(run=run, boot=boot, command=command_data, result=result,
                                       before=before, taskSha256=token, project=number, inode=cancel_path.stat().st_ino,
                                       retainedInode=remaining.stat().st_ino))
                child = os.fork()
                if child == 0:
                    unlink = os.unlink
                    def stop_unlink(leaf, *, dir_fd):
                        assert os.path.samestat(binary.stat(), os.stat(leaf, dir_fd=dir_fd, follow_symlinks=False))
                        unlink(leaf, dir_fd=dir_fd)
                        os.fsync(dir_fd)
                        if cleanup_cut:
                            stop_vm()
                        os.kill(os.getpid(), signal.SIGKILL)
                    try:
                        os.unlink = stop_unlink
                        cancel_task.cleanup(token, cancel=True)
                    except Exception as error:
                        diagnostic(error)
                    finally:
                        os._exit(9)
                assert os.waitstatus_to_exitcode(os.waitpid(child, 0)[1]) == -signal.SIGKILL
                assert not binary.exists() and cancel_task.observe(token) == 'Cleaning'
            assert not cleanup_cut
        with driver.absolute(cancel_journal) as log, driver.absolute(runtime) as mount:
            cancel_task = archives.RestoreTask(engine, cancel_id, log, allowed)
            assert cancel_task.cleanup(token, cancel=True) == 'Cancelled'
            assert cancel_task.observe(token) == 'Cancelled' and not cancel_path.exists()
            cancel_task.release(token)
            assert cancel_task.cleanup(token, cancel=True) == 'Cancelled'
            cancel_task.release(token)
            quota.require_unused(mount, number)
            assert not (cancel_path.parent / f'.quota-{number}.json').exists()
            assert engine.verify(command_data, receipt) == result
            evidence.update(cancelCleanupResumed=True)
        try:
            for interrupt in (True, False):
                with (tempfile.TemporaryDirectory(dir=runtime) as name, driver.absolute(Path(name)) as fd,
                      driver.absolute(runtime) as volume):
                    scratch = Path(name)
                    quota.attach(fd, project, 256)
                    if interrupt:
                        local, device = os.fstatvfs(fd), os.fstatvfs(volume)
                        print('WD_STAGE capacity', local.f_bavail * local.f_frsize,
                              device.f_bavail * device.f_frsize, flush=True)
                        if local.f_bavail * local.f_frsize < archives.RESERVE_BYTES:
                            try:
                                engine.rehearse_restore(command_data, receipt, fd)
                            except files.Rejected as failure:
                                assert str(failure).endswith('RESTORE_CAPACITY_REQUIRED')
                            else:
                                raise AssertionError('Missing volume descriptor accepted')
                        child = os.fork()
                        if child == 0:
                            # Stop after the codec writes a file but before it can certify the copy.
                            try:
                                inspect = codec.TreeArchive.inspect
                                def cut(self, *args, **kwargs):
                                    answer = inspect(self, *args, **kwargs)
                                    if kwargs.get('write_file'):
                                        os.kill(os.getpid(), signal.SIGKILL)
                                    return answer
                                codec.TreeArchive.inspect = cut
                                engine.rehearse_restore(command_data, receipt, fd, volume=volume)
                            except Exception as failure:
                                print('WD_ERROR child', type(failure).__name__, str(failure)[:64], flush=True)
                            finally:
                                os._exit(9)
                        assert os.waitstatus_to_exitcode(os.waitpid(child, 0)[1]) == -signal.SIGKILL
                    else:
                        proof = engine.rehearse_restore(command_data, receipt, fd, volume=volume)
                        assert proof == {k: result[k] for k in ('operationId', 'receiptSha256', 'archiveSha256',
                                                               'archiveIndexSha256', 'entryCount', 'totalBytes')}
                    restored = scratch / 'work/测试.bin'
                    assert restored.read_bytes() == data and (scratch / 'work/.env').read_bytes() == b'qa-only'
                    assert (scratch / 'work/empty').is_dir() and not any((scratch / 'work/empty').iterdir())
                    info = restored.stat()
                    assert info.st_uid == info.st_gid == 0 and info.st_mtime_ns == timestamp
                    assert stat.S_IMODE(info.st_mode) == 0o750
                    quota.verify(fd, project, 256)
                    assert quota.read_quota(fd, project)[2] >= len(data)
                    assert not workspace.exists()
                assert not scratch.exists()
                with driver.absolute(runtime) as mount:
                    quota.release_empty(mount, project, 256)
                    quota.require_unused(mount, project)
                assert engine.verify(command_data, receipt) == result
        finally:
            retained.rename(workspace)
        assert physical(driver, quota, request, payload) == before
        if recovering:
            journal.unlink()
        return dict(**evidence, entries=result['entryCount'], totalBytes=result['totalBytes'], sourceUnchanged=True,
                    kernelQuotaDenied=True, killedCopyCleaned=True, retryVerified=True, quotaReleased=True)
    except Exception:
        info = image.lstat()
        print('WD_ERROR archive-image', info.st_size, info.st_blocks * 512, stat.S_IMODE(info.st_mode),
              info.st_nlink, info.st_uid == info.st_gid == 0, flush=True)
        raise
    finally:
        command('umount', str(target))


def main():
    assert __debug__ and os.geteuid() == 0
    os.umask(0o077)
    run = Path(__file__).with_name('run-id').read_text().strip()
    assert str(uuid.UUID(run)) == run
    assert Path('/sys/class/dmi/id/product_uuid').read_text().strip().lower() == run
    assert {p.name for p in Path('/sys/class/net').iterdir()} == {'lo'}
    print('WD_STAGE disks', flush=True)
    runtime, backup = Path('/qa-runtime'), Path('/qa-backup')
    for path, dev, identifier in [(runtime, '/dev/nvme0n1', run), (backup, '/dev/vdb', str(uuid.uuid5(uuid.UUID(run), 'backup')))]:
        assert command('blkid', '-s', 'UUID', '-o', 'value', dev) == identifier
        path.mkdir()
        command('mount', '-t', 'ext4', '-o', 'prjquota,nodev,nosuid,noexec', dev, str(path))
    command('udevadm', 'settle', '--timeout=20')
    print('WD_STAGE exercise', flush=True)
    result = exercise(runtime, backup, run)
    for path in (backup, runtime):
        command('umount', str(path))
    print('WD_RESTORE_OK ' + json.dumps(dict(result, run=run, noNic=True, unmounted=True)), flush=True)


def diagnostic(failure):
    import traceback
    code = str(failure) if re.fullmatch(r'(?:WORKSPACE_STORAGE|QUOTA|FILES_ARCHIVE)_[A-Z0-9_]{1,96}', str(failure)) else '-'
    print('WD_ERROR', type(failure).__name__, getattr(failure, 'errno', None), code, flush=True)
    for frame in traceback.extract_tb(failure.__traceback__)[-8:]:
        print('WD_ERROR at', Path(frame.filename).name, frame.lineno, flush=True)


if __name__ == '__main__':
    try:
        main()
    except Exception as failure:
        diagnostic(failure)
        raise
