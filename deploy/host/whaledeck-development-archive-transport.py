#!/usr/bin/env python3
"""Fixed archive task controller/worker. Only restore submission may allocate quota."""
import contextlib
import importlib.util
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys

RESTORE_ACTIONS = ('submit', 'run', 'recover', 'cancel', 'cleanup', 'release')
RESTORE_MODES = tuple('restore-' + action for action in RESTORE_ACTIONS)
RESTORES = Path('/var/lib/whaledeck-development-restore-operations')
PRIVILEGED = '/usr/local/libexec/whaledeck-privileged'


def attest_runtime(mode, text=None):
    if text is None:
        with Path('/proc/self/status').open(encoding='ascii') as stream:
            text = stream.read(16385)
    names = {'CapEff', 'CapPrm', 'CapBnd', 'NoNewPrivs', 'Seccomp'}
    rows = [line.split(':', 1) for line in text.splitlines() if line.split(':', 1)[0] in names]
    values = {name: value.strip() for name, value in rows}
    caps = (1 << 21) | (1 << 2) if mode == 'run' else 0
    if mode in RESTORE_MODES:
        caps = 1 << 21  # Project quota checks require SYS_ADMIN, never SYS_RESOURCE.
    if (len(text) > 16384 or len(rows) != 5 or set(values) != names or values['NoNewPrivs'] != '1'
            or values['Seccomp'] != '2' or any(not re.fullmatch('[a-fA-F0-9]{16}', values[name])
                or int(values[name], 16) != caps for name in ('CapEff', 'CapPrm', 'CapBnd'))):
        raise RuntimeError('WORKSPACE_ARCHIVE_ISOLATION_UNCONFIRMED')


def load(filename):
    path = Path(__file__).with_name(filename)
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1
            or info.st_mode & 0o7022 or not 0 < info.st_size <= 256 * 1024):
        raise PermissionError()
    spec = importlib.util.spec_from_file_location(filename[:-3], path)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
    return module


def read_request(source, tasks):
    raw = source.read(4097)
    if not 0 < len(raw) <= 4096:
        tasks.refuse('REQUEST_INVALID')
    try:
        value = json.loads(raw, object_pairs_hook=tasks.d.files.unique_object)
    except (ValueError, UnicodeError, RecursionError):
        tasks.refuse('REQUEST_INVALID')
    tasks.validate(value)
    return value


def worker_request(tasks, task):
    unit = 'whaledeck-development-archive-run-' + task + '.service'
    with tasks.d.absolute(Path('/run/credentials') / unit) as credentials:
        tasks.d.directory(credentials)
        value = tasks.d.read_json(credentials, 'archive-task', 4096)
    tasks.validate(value)
    if value['taskId'].replace('-', '') != task:
        tasks.refuse('REQUEST_INVALID')
    with tasks.entry(value, wait=True) as directory:
        tasks.require_dispatch(directory, value)
    return value


def dispatch(tasks, value, quiet=subprocess.DEVNULL):
    if tasks.admit_dispatch(value):
        try:
            # The immutable fence above survives process/RPC loss. Do not
            # remove it or repeat submission after any ambiguous manager reply.
            result = subprocess.run([PRIVILEGED, 'development-archive-run', value['taskId'].replace('-', '')],
                stdin=quiet, stdout=quiet, stderr=quiet, timeout=6, check=False)
            if result.returncode != 0:
                tasks.refuse('DISPATCH_UNCONFIRMED')
        except (OSError, subprocess.TimeoutExpired):
            tasks.refuse('DISPATCH_UNCONFIRMED')
    try:
        return tasks.observe(value)
    except tasks.d.files.Rejected as error:
        if str(error) != 'WORKSPACE_STORAGE_ARCHIVE_TASK_BUSY':
            raise
        return tasks.receipt(value, 'Pending')


def confine(tasks, value, mode, path_guard, operations, control, directory=None):
    d = tasks.d
    with contextlib.ExitStack() as scope:
        writable = []
        if mode != 'observe':
            root = scope.enter_context(d.absolute(operations.BASE))
            d.directory(root, private=True); writable.append(root)
        if mode == 'run':
            configuration = tasks.engine.target.declaration()
            hdd = scope.enter_context(d.absolute(configuration['mountPoint']))
            tasks.engine.target.attest(hdd, configuration); writable.append(hdd)
        elif mode == 'cancel':
            # A pre-start cancellation needs only the journal. Existing
            # execution authority is narrowed to its exact original cgroup.
            if directory is None:
                raise ValueError('Cancellation requires the original task lock')
            proof = tasks.proof(directory)
            if proof is not None and proof['bootId'] == tasks.execution.boot():
                try:
                    group = scope.enter_context(d.absolute(control.CGROUP / proof['path'][1:]))
                except FileNotFoundError:
                    pass
                else:
                    info = os.fstat(group)
                    if (info.st_dev, info.st_ino) != (proof['device'], proof['inode']):
                        tasks.refuse('EXECUTION_CHANGED')
                    writable.append(group)
        path_guard.install(writable)


def cancel(tasks, value, path_guard, quota_guard, quota, operations, control):
    # Keep admission, original proof selection, confinement and the cancellation
    # marker in one task lock. An execution cannot enter between observing
    # a missing proof and installing a journal-only write policy.
    with tasks.entry(value, create=True) as directory:
        confine(tasks, value, 'cancel', path_guard, operations, control, directory)
        quota_guard.install(quota, read_only=True)
        return tasks.state(directory, value, stop=True)


def restore_envelope(source, tasks, *, submit=False):
    raw = source.read(4097)
    if not 0 < len(raw) <= 4096:
        tasks.refuse('RESTORE_INVALID')
    try:
        value = json.loads(raw, object_pairs_hook=tasks.d.files.unique_object)
    except (ValueError, UnicodeError, RecursionError):
        tasks.refuse('RESTORE_INVALID')
    fields = {'submission'} if submit else {'requestSha256', 'submission'}
    if not isinstance(value, dict) or set(value) != fields:
        tasks.refuse('RESTORE_INVALID')
    return value


def observe_restore(source, tasks, operations, archives):
    value = restore_envelope(source, tasks)
    submission = value['submission']
    token = value['requestSha256']
    with tasks.d.absolute(RESTORES) as root:
        adapter = operations.RestoreOperations(tasks, archives.RestoreTask, root,
            lambda request, action: request == submission and action == 'observe')
        status = adapter.execute(submission, token, 'observe')
    return dict(taskId=submission['taskId'], requestSha256=token, status=status,
                submissionSha256=archives.digest(tasks.d, submission))


def restore_action(source, tasks, operations, archives, action, path_guard, quota_guard):
    if action not in RESTORE_ACTIONS:
        tasks.refuse('RESTORE_INVALID')
    envelope = restore_envelope(source, tasks, submit=action == 'submit')
    submission = envelope['submission']
    d = tasks.d
    with d.absolute(RESTORES) as root, contextlib.ExitStack() as scope:
        d.directory(root, private=True)
        adapter = operations.RestoreOperations(tasks, archives.RestoreTask, root,
            lambda request, operation: request == submission and operation == action)
        command = adapter.validate(submission)
        root_id = command['storage']['rootId']
        # Release the discovery lock before the adapter takes its own locks.
        # Landlock pins the original inodes even if names change afterwards.
        with d.locked_root(root_id, exclusive=False) as (parent, config):
            if action == 'submit':
                path_guard.install([root, parent])
            else:
                token = envelope['requestSha256']
                if not isinstance(token, str) or not re.fullmatch(operations.SHA, token):
                    tasks.refuse('RESTORE_INVALID')
                with adapter.entry(submission) as task:
                    d.read_json(task.journal, 'accepted.json', 1024, expected=dict(requestSha256=token))
                    record = task.request(token)
                    adapter._match(record, command, submission)
                    if action == 'release':
                        with task.locked(task.journal) as directory:
                            if task.state(directory, token, record) not in ('Cancelled', 'Cleaned'):
                                tasks.refuse('RESTORE_PHASE_CHANGED')
                        path_guard.restore_removal(task.journal, parent, release=True)
                    elif action in ('cancel', 'cleanup'):
                        # After rmdir a retry can only finish the existing journal.
                        # Never create or adopt a directory on this path.
                        try:
                            scratch = adapter._allocation(task, parent, config, create=False)
                        except FileNotFoundError:
                            scratch = None
                        else:
                            scope.callback(os.close, scratch)
                        path_guard.restore_removal(task.journal, parent, release=False, scratch=scratch)
                    else:
                        scratch = adapter._allocation(task, parent, config, create=False)
                        scope.callback(os.close, scratch)
                        path_guard.install([task.journal, scratch])
        if action == 'release':
            quota_guard.install(d.quota, release_only=True)
        else:
            quota_guard.install(d.quota, read_only=action != 'submit')
        if action == 'submit':
            token = adapter.submit(submission)
        else:
            adapter.execute(submission, token, action)
        return dict(taskId=submission['taskId'], requestSha256=token,
                    submissionSha256=archives.digest(d, submission), action=action)


def main():
    null_fd = None
    try:
        args = sys.argv[1:]
        if os.geteuid() == 0 and args == ['--environment']:
            files, storage, archives = (load(name) for name in (
                'whaledeck-files.py', 'whaledeck-development-storage.py', 'whaledeck-development-archives.py'))
            target = archives.HddArchiveStorage(storage.WorkspaceStorage(files))
            with target.locked(exclusive=False) as (_, proof):
                root = proof['mountPoint']
                if not re.fullmatch(r'/[A-Za-z0-9/_.-]+', root) or os.path.normpath(root) != root: raise ValueError()
                print('WHALEDECK_DEVELOPMENT_ARCHIVE_ROOT\t' + root)
            return 0
        if os.geteuid() != 0 or not args or args[0] not in ('start', 'observe', 'cancel', 'run', 'restore-observe', *RESTORE_MODES):
            raise PermissionError()
        mode = args[0]
        if ((mode != 'run' and len(args) != 1) or (mode == 'run' and (len(args) != 2
                or not re.fullmatch('[a-f0-9]{32}', args[1]) or args[1] == '0' * 32))):
            raise PermissionError()
        attest_runtime(mode)
        files, storage, quota, quota_guard, path_guard, archives, operations, control, tree, codec = (load(name) for name in (
            'whaledeck-files.py', 'whaledeck-development-storage.py', 'whaledeck-development-project-quota.py',
            'whaledeck-development-quota-guard.py', 'whaledeck-development-archive-guard.py',
            'whaledeck-development-archives.py', 'whaledeck-development-archive-operations.py',
            'whaledeck-development-archive-control.py', 'whaledeck-file-tree.py', 'whaledeck-tree-archive.py'))
        driver = storage.WorkspaceStorage(files, sandboxed=True, quota=quota)
        engine = archives.DevelopmentArchives(driver, tree.FileTreeManifest, codec.TreeArchive,
            archives.HddArchiveStorage(driver, read_only=mode.startswith('restore-')))
        tasks = operations.ArchiveOperations(driver, engine, control.Execution(driver))
        if mode in RESTORE_MODES:
            result = restore_action(sys.stdin.buffer, tasks, operations, archives,
                                    mode.removeprefix('restore-'), path_guard, quota_guard)
            print(json.dumps(result, separators=(',', ':')))
            return 0
        if mode == 'restore-observe':
            path_guard.install([])
            quota_guard.install(quota, read_only=True)
            result = observe_restore(sys.stdin.buffer, tasks, operations, archives)
            print(json.dumps(result, separators=(',', ':')))
            return 0
        value = worker_request(tasks, args[1]) if mode == 'run' else read_request(sys.stdin.buffer, tasks)
        if mode == 'start':
            # Landlock also denies new writable opens of /dev/null. Pin this
            # fixed sink before confinement; no source or caller path is opened.
            null_fd = os.open('/dev/null', os.O_RDWR | os.O_CLOEXEC)
        if mode == 'cancel':
            result = cancel(tasks, value, path_guard, quota_guard, quota, operations, control)
        else:
            confine(tasks, value, mode, path_guard, operations, control)
            if mode == 'start':
                result = dispatch(tasks, value, null_fd)
                quota_guard.install(quota, read_only=True)
            else:
                quota_guard.install(quota, read_only=True, archive_flags=mode == 'run')
                result = {'observe': tasks.observe, 'run': tasks.run}[mode](value)
        print(json.dumps(result, separators=(',', ':')))
        return 0
    except Exception as error:
        code = str(error)
        if not re.fullmatch('WORKSPACE_(?:STORAGE|ARCHIVE)_[A-Z_]{1,80}', code):
            code = 'WORKSPACE_ARCHIVE_HELPER_UNCONFIRMED'
        print(code, file=sys.stderr)
        return 2
    finally:
        if null_fd is not None:
            os.close(null_fd)


if __name__ == '__main__':
    raise SystemExit(main())
