"""Publish cgroup-bound IDE and preview sockets under the root-owned registry."""

import contextlib
import fcntl
import grp
import os
import re
import shutil
import signal
import socket
import stat
import struct
import uuid

IMAGE = 'sha256:d79d40986afbbfc859d9879536f3e22f03135b69886d378b54067ab3a5d50d1f'
PYTHON_IMAGE = 'sha256:a11b7a72ac9ab85c844d04bab1aa9dff8467d1ad2236cb78216e90c0c6802ae8'
DOTNET_IMAGE = 'sha256:3aea9039bf65db1139e30795840422850bc461e50767f1bee927a2f162cb28da'
NODE_IMAGE = 'sha256:b983699e50e3dfb70a9a69202a257f9729c13c45d1fadeb790b4f5da99796b17'
DOTNET_NODE_IMAGE = 'sha256:9569d0f664e3f897efea29c4cf90ee41fdbc514016939d0ed5515a06603eadef'
DOTNET_IMAGES = frozenset((DOTNET_IMAGE, DOTNET_NODE_IMAGE))
DEBUGGER_IMAGES = DOTNET_IMAGES | {PYTHON_IMAGE, NODE_IMAGE}
APPROVED_IMAGES = DEBUGGER_IMAGES | {IMAGE}
MOUNT = '/tmp/whaledeck-ide'
OPTIONAL_FILES = (
    ('whaledeck-development-preview.cjs', 'whaledeck-preview'),
    ('whaledeck-development-local-ide.cjs', 'whaledeck-local-ide'),
    ('whaledeck-development-local-ide-debug.cjs', 'whaledeck-development-local-ide-debug.cjs'),
)
DEBUGPY_ENDPOINTS = '/usr/lib/code-server/lib/vscode/extensions/ms-python.debugpy/.noConfigDebugAdapterEndpoints'
ARGV = ['/usr/bin/code-server', '--socket', MOUNT + '/ide.sock', '--socket-mode', '0600',
        '--auth', 'none', '--disable-telemetry', '--disable-update-check', '--disable-proxy',
        '--disable-file-downloads', '--user-data-dir', '/tmp/whaledeck-code-server/data',
        '--extensions-dir', '/tmp/whaledeck-code-server/extensions', '/work']
REGISTRY_PARENT = '/run/whaledeck'
REGISTRY = 'workspace-ide'
DIR = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
HANDLE = os.O_PATH | os.O_NOFOLLOW | os.O_CLOEXEC
MAX_REGISTRY_BYTES = 8 * 1024**2
MAX_REGISTRY_INODES = 4096
PREVIEW_SLOTS = range(9)  # Slot zero is reserved for the desktop IDE transport.
PREVIEW_INTERVAL = 3
COMBINED_IDE_TASKS_MAX = 144


def configure_debugger(config, digest):
    if digest not in DEBUGGER_IMAGES:
        return
    # Leave room for language tooling and the debuggee under pids.max.
    config['process']['env'].extend(('UV_THREADPOOL_SIZE=2', 'NODE_OPTIONS=--v8-pool-size=1'))
    if digest == DOTNET_NODE_IMAGE:
        # The combined editor starts both language toolchains and preview relays.
        # The parent enforces the workspace-wide task limit across both slots.
        config['linux']['resources']['pids']['limit'] = COMBINED_IDE_TASKS_MAX
    if digest == PYTHON_IMAGE:
        # The Python extension keeps its per-session rendezvous files here.
        destination, capacity = DEBUGPY_ENDPOINTS, '1m'
    elif digest in DOTNET_IMAGES:
        # The managed debugger uses POSIX semaphores to coordinate CLR startup.
        destination, capacity = '/dev/shm', '4m'
    else:
        return

    user = config['process']['user']
    config['mounts'].append({
        'destination': destination, 'type': 'tmpfs', 'source': 'tmpfs',
        'options': ['nosuid', 'nodev', 'noexec', 'mode=0700', f'size={capacity}', 'nr_inodes=128',
                    f"uid={user['uid']}", f"gid={user['gid']}"],
    })
def require_bounded_registry(parent, registry):
    # Publishing hard-links the socket. Its writable staging directory must
    # live on the same bounded mount, never on the workstation's shared /run.
    if os.fstat(parent).st_dev == os.fstat(registry).st_dev:
        raise PermissionError('Workspace IDE registry needs a separate bounded mount')
    limits = os.fstatvfs(registry)
    if (not 0 < limits.f_blocks * limits.f_frsize <= MAX_REGISTRY_BYTES or
            not 0 < limits.f_files <= MAX_REGISTRY_INODES):
        raise PermissionError('Workspace IDE registry exceeds its capacity limit')


@contextlib.contextmanager
def workspace_directory(workspace_id, *, create=False):
    name = uuid.UUID(workspace_id).hex
    with contextlib.ExitStack() as stack:
        try:
            parent = os.open(REGISTRY_PARENT, DIR)
        except FileNotFoundError:
            if create:
                raise
            yield None
            return
        stack.callback(os.close, parent)
        for component in (REGISTRY, name):
            if create and component == name:
                with contextlib.suppress(FileExistsError):
                    os.mkdir(component, 0o755, dir_fd=parent)
            try:
                child = os.open(component, DIR, dir_fd=parent)
            except FileNotFoundError:
                if create:
                    raise
                yield None
                return
            stack.callback(os.close, child)
            info = os.fstat(child)
            if info.st_uid != 0 or info.st_mode & 0o022:
                raise PermissionError('Invalid workspace IDE registry directory')
            if component == REGISTRY and create:
                require_bounded_registry(parent, child)
            if component == name and info.st_dev != os.fstat(parent).st_dev:
                raise PermissionError('Unexpected workspace IDE submount')
            if create and not info.st_mode & stat.S_IXOTH:
                os.fchmod(child, 0o755)
            parent = child
        yield parent


@contextlib.contextmanager
def registry_lock(directory):
    fcntl.flock(directory, fcntl.LOCK_EX)
    try:
        yield
    finally:
        fcntl.flock(directory, fcntl.LOCK_UN)


def names(instance):
    if not re.fullmatch(r'[a-f0-9]{32}', instance) or instance == '0' * 32:
        raise ValueError('Invalid workspace IDE instance')
    return '.staging-' + instance, instance + '.sock'


def interrupt_execution(_number, _frame):
    raise InterruptedError('Workspace IDE launcher stopped')


def withdraw(workspace_id, instance):
    staging, endpoint = names(instance)
    with workspace_directory(workspace_id) as directory:
        if directory is None:
            return
        with registry_lock(directory):
            with contextlib.suppress(FileNotFoundError):
                if os.readlink('active', dir_fd=directory) == instance:
                    os.unlink('active', dir_fd=directory)
            with contextlib.suppress(FileNotFoundError):
                os.unlink(endpoint, dir_fd=directory)
            with contextlib.suppress(FileNotFoundError):
                os.unlink('.active-' + instance, dir_fd=directory)
            with contextlib.suppress(FileNotFoundError):
                shutil.rmtree('preview-' + instance, dir_fd=directory)
            with contextlib.suppress(FileNotFoundError):
                shutil.rmtree(staging, dir_fd=directory)


class Instance:
    def __init__(self, directory, staging, previews, instance, uid, group):
        self.directory = directory
        self.staging = staging
        self.previews = previews
        self.instance = instance
        self.uid = uid
        self.group = group
        self.ready = False
        self.published_previews = {}
        self.next_preview_check = 0

    def configure(self, config):
        source = os.readlink(f'/proc/self/fd/{self.staging}')
        if not os.path.samestat(os.fstat(self.staging), os.stat(source, follow_symlinks=False)):
            raise PermissionError('Workspace IDE staging changed')
        config['mounts'].append({'destination': MOUNT, 'type': 'bind', 'source': source,
                                 'options': ['bind', 'rw', 'nosuid', 'nodev', 'noexec', 'rprivate']})
        for installed_name, runtime_name in OPTIONAL_FILES:
            path = '/usr/local/libexec/' + installed_name
            try:
                info = os.stat(path, follow_symlinks=False)
            except FileNotFoundError:
                continue
            if not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_mode & 0o022:
                raise PermissionError('Workspace IDE command is not root-owned')
            config['mounts'].append({'destination': '/usr/local/bin/' + runtime_name, 'type': 'bind', 'source': path,
                                     'options': ['bind', 'ro', 'nosuid', 'nodev', 'rprivate']})

    def publish_if_ready(self, cgroup):
        try:
            endpoint = os.open('ide.sock', HANDLE, dir_fd=self.staging)
        except FileNotFoundError:
            return False
        try:
            original = os.fstat(endpoint)
            if not stat.S_ISSOCK(original.st_mode) or original.st_uid != self.uid or original.st_mode & 0o007:
                raise PermissionError('Invalid workspace IDE socket')
            if not self.healthy(endpoint, cgroup):
                return False
            _, name = names(self.instance)
            with registry_lock(self.directory):
                os.link('ide.sock', name, src_dir_fd=self.staging, dst_dir_fd=self.directory, follow_symlinks=False)
                try:
                    current = os.stat(name, dir_fd=self.directory, follow_symlinks=False)
                    if not os.path.samestat(original, current):
                        raise PermissionError('Workspace IDE socket changed')
                    # Both the trusted name and this descriptor pin the checked inode.
                    os.chown(f'/proc/self/fd/{endpoint}', self.uid, self.group)
                    os.chmod(f'/proc/self/fd/{endpoint}', 0o660)
                    pending = '.active-' + self.instance
                    os.symlink(self.instance, pending, dir_fd=self.directory)
                    try:
                        os.replace(pending, 'active', src_dir_fd=self.directory, dst_dir_fd=self.directory)
                    finally:
                        with contextlib.suppress(FileNotFoundError):
                            os.unlink(pending, dir_fd=self.directory)
                except BaseException:
                    os.unlink(name, dir_fd=self.directory)
                    raise
            self.ready = True
            return True
        finally:
            os.close(endpoint)

    def refresh_previews(self, cgroup, now):
        if now < self.next_preview_check:
            return
        self.next_preview_check = now + PREVIEW_INTERVAL
        for slot in PREVIEW_SLOTS:
            try:
                self.refresh_preview(slot, cgroup)
            except OSError:
                # One user-owned socket may disappear or reject the probe.
                # This must not disrupt the editor or the other services.
                with registry_lock(self.directory):
                    self.remove_preview(slot)

    def refresh_preview(self, slot, cgroup):
        source = f'preview-{slot}.sock'
        with contextlib.ExitStack() as stack:
            endpoint = os.open(source, HANDLE, dir_fd=self.staging)
            stack.callback(os.close, endpoint)
            original = os.fstat(endpoint)
            if (not stat.S_ISSOCK(original.st_mode) or original.st_uid != self.uid or
                    original.st_mode & 0o007 or not self.healthy(endpoint, cgroup, http=False)):
                raise PermissionError('Invalid workspace preview socket')
            identity = original.st_dev, original.st_ino
            with registry_lock(self.directory):
                current = self.published_previews.get(slot)
                if current is not None and current[1] == identity:
                    return
                self.remove_preview(slot)
                instance = uuid.uuid4().hex
                name = instance + '.sock'
                os.link(source, name, src_dir_fd=self.staging, dst_dir_fd=self.previews, follow_symlinks=False)
                try:
                    actual = os.stat(name, dir_fd=self.previews, follow_symlinks=False)
                    if not os.path.samestat(original, actual):
                        raise PermissionError('Workspace preview socket changed')
                    os.chown(f'/proc/self/fd/{endpoint}', self.uid, self.group)
                    os.chmod(f'/proc/self/fd/{endpoint}', 0o660)
                    os.symlink(instance, f'active-{slot}', dir_fd=self.previews)
                except BaseException:
                    os.unlink(name, dir_fd=self.previews)
                    raise
                self.published_previews[slot] = name, identity

    def remove_preview(self, slot):
        current = self.published_previews.pop(slot, None)
        if current is None:
            return
        for name in (f'active-{slot}', current[0]):
            with contextlib.suppress(FileNotFoundError):
                os.unlink(name, dir_fd=self.previews)

    def healthy(self, endpoint, cgroup, *, http=True):
        try:
            with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as client:
                client.settimeout(0.25)
                client.connect(f'/proc/self/fd/{endpoint}')
                pid, uid, _ = struct.unpack('3i', client.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
                if pid <= 0 or uid != self.uid:
                    raise PermissionError('Invalid workspace IDE peer')
                with open(f'/proc/{pid}/cgroup', encoding='ascii') as peer:
                    if peer.read(4097).strip() != '0::' + cgroup:
                        raise PermissionError('Invalid workspace IDE cgroup')
                if not http:
                    return True
                client.sendall(b'GET /healthz HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n')
                with client.makefile('rb') as stream:
                    return stream.readline(128).startswith(b'HTTP/1.1 200 ')
        except (ConnectionRefusedError, ConnectionResetError, FileNotFoundError, TimeoutError):
            return False


@contextlib.contextmanager
def stage(workspace_id, instance, uid):
    staging, _ = names(instance)
    group = grp.getgrnam('whaledeck').gr_gid
    with workspace_directory(workspace_id, create=True) as directory:
        os.mkdir(staging, 0o700, dir_fd=directory)
        try:
            with contextlib.ExitStack() as stack:
                preview_path = 'preview-' + instance
                os.mkdir(preview_path, 0o755, dir_fd=directory)
                previews = os.open(preview_path, DIR, dir_fd=directory)
                stack.callback(os.close, previews)
                os.fchmod(previews, 0o755)
                fd = os.open(staging, DIR, dir_fd=directory)
                stack.callback(os.close, fd)
                os.fchown(fd, uid, uid)
                previous = signal.signal(signal.SIGTERM, interrupt_execution)
                try:
                    yield Instance(directory, fd, previews, instance, uid, group)
                finally:
                    signal.signal(signal.SIGTERM, previous)
        finally:
            withdraw(workspace_id, instance)
