"""Disposable no-NIC KVM only. Use separate systemd processes for verification and each restore step."""
import hashlib
import io
import json
import os
import re
import signal
from pathlib import Path
import subprocess
import sys
import uuid

from validate_development_archives_native import load, save
from validate_development_archive_helper_native import isolate_text


RUNTIME = Path('/qa-runtime')
PROBE = Path('/probe')
REQUEST = RUNTIME / 'scheduler-test.json'
JOURNALS = Path('/var/lib/whaledeck-development-restore-operations')
VERIFICATIONS = RUNTIME / 'verify-journals'


def guard(run):
    assert __debug__ and os.geteuid() == 0 and str(uuid.UUID(run)) == run
    assert Path(__file__).resolve().parent == PROBE and PROBE.is_mount()
    assert (PROBE / 'run-id').read_text().strip() == run
    assert Path('/sys/class/dmi/id/product_uuid').read_text().strip().lower() == run
    assert {p.name for p in Path('/sys/class/net').iterdir()} == {'lo'}
    assert RUNTIME.is_mount() and Path('/qa-backup').is_mount()


def exercise(run, command, receipt, data, rpc=None):
    guard(run)
    verify = dict(schemaVersion=1, phase='verify', taskId=str(uuid.uuid4()), archiveId=command['operationId'],
                  storage=command['storage'], expectedEpoch=command['expectedEpoch'],
                  planSha256=command['planSha256'], receiptSha256=receipt)
    request = dict(schemaVersion=1, taskId=str(uuid.uuid4()), verification=verify)
    VERIFICATIONS.mkdir(mode=0o700)
    JOURNALS.mkdir(mode=0o700)
    save(REQUEST, request)
    library = Path('/usr/local/libexec')
    library.mkdir(mode=0o755, exist_ok=True)
    assert not library.is_symlink()
    locations = {
        '/var/lib/whaledeck-development-archive-operations': str(VERIFICATIONS),
        '/var/lib/whaledeck-development-disks/layout.json': str(RUNTIME / 'layout.json'),
        '/etc/whaledeck/development-storage.json': str(RUNTIME / 'storage.json'),
        '/var/lib/whaledeck-development': str(RUNTIME / 'registered'),
    }
    for module in PROBE.glob('whaledeck-*'):
        destination = library / module.name
        with destination.open('xb') as output:
            output.write(isolate_text(module.read_text(), locations).encode())
        destination.chmod(0o750)

    def observe(token, expected):
        value = dict(submission=request, requestSha256=token)
        if rpc:
            result = rpc('observe', value)
            if expected is None:
                assert result.returncode == 3 and not result.stdout and 'WD_RPC Unconfirmed' in result.stderr.splitlines()
                return
        else:
            result = subprocess.run([str(library / 'whaledeck-privileged'), 'development-restore-observe', uuid.uuid4().hex],
                input=json.dumps(value), capture_output=True, text=True, timeout=30)
            if expected is None:
                assert result.returncode == 2 and not result.stdout
                assert 'WORKSPACE_STORAGE_DIRECTORY_CONFLICT' in result.stderr.splitlines()
                return
        if result.returncode:
            print('WD_ERROR observer', result.returncode, flush=True)
            for line in result.stderr.splitlines():
                if re.fullmatch(r'WORKSPACE_[A-Z_]{1,100}', line):
                    print('WD_ERROR', line, flush=True)
            raise RuntimeError('Read-only observation failed')
        raw = json.dumps(request, sort_keys=True, separators=(',', ':')).encode('ascii')
        assert json.loads(result.stdout) == dict(taskId=request['taskId'], requestSha256=token,
            submissionSha256=hashlib.sha256(raw).hexdigest(), status=expected)


    def invoke(action, *, reject=False):
        if action in ('submit', 'run', 'recover', 'cleanup', 'cancel', 'release'):
            envelope = dict(submission=request)
            if action != 'submit':
                envelope['requestSha256'] = key
            if rpc:
                result = rpc(action, envelope)
            else:
                result = subprocess.run([str(library / 'whaledeck-privileged'), 'development-restore-' + action, uuid.uuid4().hex],
                                        input=json.dumps(envelope), capture_output=True, text=True, timeout=120)
            if reject:
                assert result.returncode == (3 if rpc else 2) and not result.stdout
                assert ('WD_RPC Unconfirmed' if rpc else 'WORKSPACE_STORAGE_ARCHIVE_TASK_RESTORE_PHASE_CHANGED') in result.stderr.splitlines()
                return
            if result.returncode:
                for line in result.stderr.splitlines():
                    if re.fullmatch(r'WORKSPACE_[A-Z_]{1,100}', line):
                        print('WD_ERROR', action, line, flush=True)
                raise RuntimeError('Restore helper failed: ' + action)
            reply = json.loads(result.stdout)
            raw = json.dumps(request, sort_keys=True, separators=(',', ':')).encode('ascii')
            token = reply['requestSha256']
            assert re.fullmatch('[a-f0-9]{64}', token)
            assert reply == dict(taskId=request['taskId'], requestSha256=token, action=action,
                                 submissionSha256=hashlib.sha256(raw).hexdigest())
            if action == 'submit':
                return token
            assert token == key
            if action in ('cleanup', 'cancel', 'release'):
                return
            return json.loads((JOURNALS / request['taskId'] / 'completed.json').read_bytes())['result']

        kind = 'archive' if action == 'verify' else 'restore'
        unit = f'whaledeck-development-{kind}-run-{uuid.uuid4().hex}.service'
        constraints = []
        if action == 'interrupt':
            constraints = ['--property=CapabilityBoundingSet=CAP_SYS_ADMIN',
                '--property=ProtectSystem=strict', '--property=ReadWritePaths=/qa-runtime/registered',
                '--property=ReadWritePaths=' + str(JOURNALS),
                '--property=SystemCallFilter=@system-service prctl quotactl_fd landlock_create_ruleset landlock_add_rule landlock_restrict_self']
        result = subprocess.run(['systemd-run', *constraints, '--quiet', '--collect', '--wait', '--pipe',
            '--property=UMask=0077', '--property=PrivateNetwork=yes', '--property=NoNewPrivileges=yes',
            '--unit=' + unit, '/usr/bin/python3', '-B', str(Path(__file__).resolve()), run, action],
            stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=120)
        if result.returncode:
            print('WD_ERROR scheduler', action, result.returncode, flush=True)
            for line in result.stderr.splitlines():
                if re.fullmatch(r'WD_ERROR [a-zA-Z0-9_. -]{1,120}', line):
                    print(line, flush=True)
            raise RuntimeError('Scheduler guest step failed')
        return json.loads(result.stdout)

    assert invoke('verify') == 'Finishing'
    key = invoke('submit')
    assert len(key) == 64
    save(RUNTIME / 'scheduler-token.json', dict(token=key))
    observe('0' * 64, None)
    observe(key, 'Pending')
    assert invoke('observe') == 'Pending'
    scratch = RUNTIME / 'registered' / verify['storage']['rootId'] / ('.restore-' + request['taskId'])
    binary = scratch / 'work/测试.bin'
    assert invoke('interrupt') == 'SIGKILL'
    assert binary.read_bytes() == data[:37]
    interrupted = binary.stat()
    observe(key, 'Interrupted')
    proof = invoke('recover')
    assert os.path.samestat(interrupted, binary.stat())
    assert proof['operationId'] == verify['archiveId'] and proof['receiptSha256'] == receipt
    observe(key, 'Succeeded')
    assert invoke('observe') == 'Succeeded'
    assert binary.read_bytes() == data
    original = binary.stat()
    assert invoke('run') == proof and binary.stat().st_ctime_ns == original.st_ctime_ns
    invoke('release', reject=True)
    assert binary.read_bytes() == data
    invoke('cleanup')
    assert not scratch.exists()
    invoke('cleanup')
    invoke('release')
    invoke('release')
    assert invoke('submit') == key and invoke('observe') == 'Cleaned' and not scratch.exists()
    observe(key, 'Cleaned')
    journal = JOURNALS / request['taskId']
    project = json.loads((journal / 'restore.json').read_bytes())['projectId']
    assert not (scratch.parent / f'.quota-{project}.json').exists()
    # A new pending task must cancel independently, without running a copy.
    request = dict(request, taskId=str(uuid.uuid4()))
    key = invoke('submit')
    cancelled = scratch.parent / ('.restore-' + request['taskId'])
    assert cancelled.is_dir() and not any(cancelled.iterdir())
    observe(key, 'Pending')
    invoke('cancel')
    invoke('cancel')
    assert not cancelled.exists()
    observe(key, 'Cancelled')
    invoke('release')
    invoke('release')
    cancelled_journal = JOURNALS / request['taskId']
    cancelled_project = json.loads((cancelled_journal / 'restore.json').read_bytes())['projectId']
    assert not (scratch.parent / f'.quota-{cancelled_project}.json').exists()
    assert not (cancelled_journal / 'started.json').exists()
    return project


def worker(run, action):
    guard(run)
    files, storage, quota, tree, codec, archives, operations, control = (load(PROBE, name) for name in (
        'files', 'development-storage', 'development-project-quota', 'file-tree', 'tree-archive',
        'development-archives', 'development-archive-operations', 'development-archive-control'))
    storage.BASE = RUNTIME / 'registered'
    storage.CONFIG = RUNTIME / 'storage.json'
    archives.LAYOUT = RUNTIME / 'layout.json'
    operations.BASE = VERIFICATIONS
    driver = storage.WorkspaceStorage(files, quota=quota, sandboxed=action == 'interrupt')
    engine = archives.DevelopmentArchives(driver, tree.FileTreeManifest, codec.TreeArchive,
                                          archives.HddArchiveStorage(driver, read_only=action == 'interrupt'))
    tasks = operations.ArchiveOperations(driver, engine, control.Execution(driver))
    value = json.loads(REQUEST.read_bytes())
    if action == 'verify':
        return tasks.run(value['verification'])['status']
    if action == 'interrupt':
        transport, paths, limits = (load(PROBE, name) for name in (
            'development-archive-transport', 'development-archive-guard', 'development-quota-guard'))
        binary = storage.BASE / value['verification']['storage']['rootId'] / ('.restore-' + value['taskId']) / 'work/测试.bin'
        write = os.write
        def interrupt(fd, data):
            if binary.exists() and os.path.samestat(os.fstat(fd), binary.stat()):
                assert write(fd, data[:37]) == 37
                os.fsync(fd)
                os.kill(os.getpid(), signal.SIGKILL)
            return write(fd, data)
        transport.attest_runtime('restore-run')
        envelope = dict(submission=value, requestSha256=json.loads((RUNTIME / 'scheduler-token.json').read_bytes())['token'])
        pid = os.fork()
        if not pid:
            try:
                os.write = interrupt
                transport.restore_action(io.BytesIO(driver.canonical(envelope)), tasks, operations, archives,
                                         'run', paths, limits)
            finally:
                os._exit(97)
        assert os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1]) == -signal.SIGKILL
        return 'SIGKILL'
    with driver.absolute(JOURNALS) as root:
        adapter = operations.RestoreOperations(tasks, archives.RestoreTask, root,
            lambda request, operation: request == value and operation == action)
        token = json.loads((RUNTIME / 'scheduler-token.json').read_bytes())['token']
        return adapter.execute(value, token, action)


if __name__ == '__main__':
    try:
        print(json.dumps(worker(*sys.argv[1:])))
    except Exception as failure:
        import traceback
        code = str(failure) if re.fullmatch(r'(?:WORKSPACE_STORAGE|QUOTA|FILES_ARCHIVE)_[A-Z0-9_]{1,96}', str(failure)) else '-'
        print('WD_ERROR', type(failure).__name__, code, file=sys.stderr)
        for frame in traceback.extract_tb(failure.__traceback__)[-8:]:
            print('WD_ERROR at', Path(frame.filename).name, frame.lineno, file=sys.stderr)
        raise
