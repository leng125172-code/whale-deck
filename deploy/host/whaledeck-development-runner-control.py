"""Stop and reclaim an attested Runner invocation through its cgroup v2 identity."""

import contextlib
import errno
import os
from pathlib import Path
import re
import stat
import time

CGROUP_ROOT = Path('/sys/fs/cgroup')
BOOT_ID = Path('/proc/sys/kernel/random/boot_id')
UNIT_PATH = re.compile(r'/system\.slice/whaledeck-development-run-start-[a-f0-9]{32}\.service\Z')
WORKSPACE_UNIT_PATH = re.compile(
    r'(/whaledeck\.slice/whaledeck-workspace\.slice/whaledeck-workspace-(?P<workspace>[a-f0-9]{32})\.slice)'
    r'/whaledeck-development-run-start-(?P=workspace)-(?P<slot>ide|task|branch[12])\.service\Z')
UUID = re.compile(r'[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\Z')
EXECUTION = 'execution.json'
CANCEL = 'cancel'
DIR = os.O_RDONLY | os.O_DIRECTORY
STOP_SECONDS = 12
WORKSPACE_TASKS_MAX = 192
LARGE_WORKSPACE_TASKS_MAX = 256
LARGE_WORKSPACE_MEMORY_MIB = 4096


def valid_scope(path, workspace=None, slot=None):
    if not isinstance(path, str):
        return False
    if UNIT_PATH.fullmatch(path):
        return slot not in ('branch1', 'branch2')
    match = WORKSPACE_UNIT_PATH.fullmatch(path)
    return (match is not None and workspace is not None and match['workspace'] == workspace.replace('-', '')
            and match['slot'] == slot)


def shared_budget(driver, path, request, *, slot, refuse):
    if not valid_scope(path, request['storage']['workspaceId'], slot):
        refuse('DELEGATION_UNAVAILABLE')
    if UNIT_PATH.fullmatch(path):
        return False
    parent = WORKSPACE_UNIT_PATH.fullmatch(path)[1]
    expected = {
        'cpu.max': f"{request['cpuMillis'] * 100} 100000",
        'memory.max': str(request['memoryMiB'] * 1024 * 1024),
        'memory.swap.max': '0',
        'pids.max': str(LARGE_WORKSPACE_TASKS_MAX if request['memoryMiB'] >= LARGE_WORKSPACE_MEMORY_MIB
                        else WORKSPACE_TASKS_MAX),
    }
    with driver.absolute(CGROUP_ROOT) as root, driver.opened(root, parent[1:], DIR) as group:
        for name, value in expected.items():
            with driver.opened(group, name, os.O_RDONLY) as fd:
                if os.read(fd, 129).decode('ascii').strip() != value:
                    refuse('BUDGET_MISMATCH')
    return True


def boot_identity():
    value = BOOT_ID.read_text(encoding='ascii').strip()
    if not UUID.fullmatch(value):
        raise PermissionError('Invalid boot identifier')
    return value


@contextlib.contextmanager
def open_scope(driver, path, *, workspace=None, slot=None):
    if not valid_scope(path, workspace, slot):
        raise PermissionError('Invalid Runner cgroup path')
    with driver.absolute(CGROUP_ROOT) as root:
        with driver.opened(root, path[1:], DIR) as group:
            yield group


def record(driver, rootfs, directory, path, *, workspace=None, slot=None):
    with open_scope(driver, path, workspace=workspace, slot=slot) as group:
        info = os.fstat(group)
    rootfs.write_metadata(directory, EXECUTION,
                          {'bootId': boot_identity(), 'path': path, 'device': info.st_dev, 'inode': info.st_ino})
    fd = os.open(CANCEL, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC, 0o600, dir_fd=directory)
    with os.fdopen(fd, 'wb') as stream:
        stream.write(b'0')
        stream.flush()
        os.fsync(stream.fileno())
    os.fsync(directory)


def populate_state(driver, group):
    with driver.opened(group, 'cgroup.events', os.O_RDONLY) as fd:
        data = os.read(fd, 513)
    if not data:
        raise FileNotFoundError(errno.ENODEV, 'Runner cgroup events no longer available')
    values = [line.split() for line in data.splitlines() if line.startswith(b'populated ')]
    if len(data) > 512 or values not in ([[b'populated', b'0']], [[b'populated', b'1']]):
        raise PermissionError('Unknown Runner cgroup population')
    return values[0][1] == b'1'


def cancel_state(directory, *, mark=False):
    flags = os.O_RDWR if mark else os.O_RDONLY
    fd = os.open(CANCEL, flags | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=directory)
    try:
        info = os.fstat(fd)
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1
                or stat.S_IMODE(info.st_mode) != 0o600 or info.st_size != 1):
            raise PermissionError('Invalid Runner cancellation record')
        state = os.pread(fd, 2, 0)
        if state not in (b'0', b'1'):
            raise PermissionError('Unknown Runner cancellation state')
        if mark:
            if state == b'0' and os.pwrite(fd, b'1', 0) != 1:
                raise OSError('Incomplete Runner cancellation record')
            os.fsync(fd)
        return mark or state == b'1'
    finally:
        os.close(fd)


def scope_gone(driver, root, relative, identity, refuse):
    try:
        with driver.opened(root, relative, DIR) as current:
            if not os.path.samestat(identity, os.fstat(current)):
                refuse('EXECUTION_PROOF_CHANGED')
    except FileNotFoundError:
        return True
    return False


def scope_empty(driver, root, group, relative, identity, refuse):
    try:
        return not populate_state(driver, group)
    except OSError as error:
        # kernfs can remove cgroup.events before the pinned directory FD
        # reports removal. Reopen only the original path under the same root.
        if error.errno not in (errno.ENOENT, errno.ENODEV):
            refuse('CLEANUP_UNCONFIRMED')
        return scope_gone(driver, root, relative, identity, refuse)


def execution_record(driver, directory, *, refuse, workspace=None, slot=None):
    try:
        record = driver.read_json(directory, EXECUTION, 512)
    except FileNotFoundError:
        refuse('EXECUTION_PROOF_MISSING')
    if (set(record) != {'bootId', 'path', 'device', 'inode'}
            or not isinstance(record['bootId'], str) or not UUID.fullmatch(record['bootId'])
            or not valid_scope(record['path'], workspace, slot)
            or any(type(record[key]) is not int or record[key] <= 0 for key in ('device', 'inode'))):
        refuse('EXECUTION_PROOF_INVALID')
    return record


def active_workload(driver, directory, *, refuse, workspace, slot):
    record = execution_record(driver, directory, refuse=refuse, workspace=workspace, slot=slot)
    if record['bootId'] != boot_identity() or cancel_state(directory):
        return False
    try:
        with open_scope(driver, record['path'], workspace=workspace, slot=slot) as group:
            identity = os.fstat(group)
            if (identity.st_dev, identity.st_ino) != (record['device'], record['inode']):
                return False
            with driver.opened(group, 'workload', DIR) as workload:
                return populate_state(driver, workload)
    except OSError as error:
        if error.errno in (errno.ENOENT, errno.ENODEV):
            return False
        raise


def settle(driver, directory, *, stop, refuse, workspace=None, slot=None):
    record = execution_record(driver, directory, refuse=refuse, workspace=workspace, slot=slot)
    cancelled = cancel_state(directory)
    if record['bootId'] != boot_identity():
        return 'Cancelled' if cancelled else 'Interrupted'

    with contextlib.ExitStack() as stack:
        root = stack.enter_context(driver.absolute(CGROUP_ROOT))
        if os.fstat(root).st_dev != record['device']:
            refuse('EXECUTION_PROOF_CHANGED')
        relative = record['path'][1:]
        try:
            group = stack.enter_context(driver.opened(root, relative, DIR))
        except FileNotFoundError:
            return 'Cancelled' if cancelled else 'Interrupted'
        identity = os.fstat(group)
        if (identity.st_dev, identity.st_ino) != (record['device'], record['inode']):
            refuse('EXECUTION_PROOF_CHANGED')
        if scope_empty(driver, root, group, relative, identity, refuse):
            return 'Cancelled' if cancelled else 'Interrupted'
        if not stop:
            refuse('BUSY')
        cancel_state(directory, mark=True)
        try:
            fd = os.open('cgroup.kill', os.O_WRONLY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=group)
            try:
                if os.write(fd, b'1') != 1:
                    refuse('CLEANUP_UNCONFIRMED')
            finally:
                os.close(fd)
        except OSError as error:
            if error.errno not in (errno.ENOENT, errno.ENODEV) or not scope_empty(
                    driver, root, group, relative, identity, refuse):
                refuse('CLEANUP_UNCONFIRMED')
        deadline = time.monotonic() + STOP_SECONDS
        while not scope_empty(driver, root, group, relative, identity, refuse):
            if time.monotonic() >= deadline:
                refuse('CLEANUP_UNCONFIRMED')
            time.sleep(0.05)
        return 'Cancelled'
