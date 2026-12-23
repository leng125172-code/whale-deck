"""Disposable no-NIC KVM only. Use separate systemd processes for verification and each restore step."""
import hashlib
import json
import os
import re
from pathlib import Path
import subprocess
import sys
import uuid

from validate_development_archives_native import load, save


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


def exercise(run, command, receipt, data):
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
    for module in PROBE.glob('whaledeck-*'):
        destination = library / module.name
        with destination.open('xb') as output:
            output.write(module.read_bytes())
        destination.chmod(0o750)

    def observe(token, expected):
        value = dict(submission=request, requestSha256=token)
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


    def invoke(action):
        kind = 'archive' if action == 'verify' else 'restore'
        unit = f'whaledeck-development-{kind}-run-{uuid.uuid4().hex}.service'
        result = subprocess.run(['systemd-run', '--quiet', '--collect', '--wait', '--pipe',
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
    proof = invoke('run')
    assert proof['operationId'] == verify['archiveId'] and proof['receiptSha256'] == receipt
    observe(key, 'Succeeded')
    assert invoke('observe') == 'Succeeded'
    scratch = RUNTIME / 'registered' / verify['storage']['rootId'] / ('.restore-' + request['taskId'])
    binary = scratch / 'work/测试.bin'
    assert binary.read_bytes() == data
    original = binary.stat()
    assert invoke('run') == proof and binary.stat().st_ctime_ns == original.st_ctime_ns
    assert invoke('cleanup') == 'Cleaned' and not scratch.exists()
    assert invoke('release') is None
    assert invoke('submit') == key and invoke('observe') == 'Cleaned' and not scratch.exists()
    observe(key, 'Cleaned')
    journal = JOURNALS / request['taskId']
    project = json.loads((journal / 'restore.json').read_bytes())['projectId']
    assert not (scratch.parent / f'.quota-{project}.json').exists()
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
    driver = storage.WorkspaceStorage(files, quota=quota)
    engine = archives.DevelopmentArchives(driver, tree.FileTreeManifest, codec.TreeArchive,
                                          archives.HddArchiveStorage(driver))
    tasks = operations.ArchiveOperations(driver, engine, control.Execution(driver))
    value = json.loads(REQUEST.read_bytes())
    if action == 'verify':
        return tasks.run(value['verification'])['status']
    with driver.absolute(JOURNALS) as root:
        adapter = operations.RestoreOperations(tasks, archives.RestoreTask, root,
            lambda request, operation: request == value and operation == action)
        if action == 'submit':
            return adapter.submit(value)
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
