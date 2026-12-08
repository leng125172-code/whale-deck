"""Provision a private PostgreSQL test database inside one delegated Runner unit."""

import contextlib
import os
from pathlib import Path
import socket
import stat
import struct
import subprocess
import time

UID = 10002
CPU_MILLIS = 500
MEMORY_MIB = 256
PIDS = 32
BIN = '/usr/lib/postgresql/18/bin'
CLIENT_SOCKET = '/tmp/whaledeck-postgres'
SOCKET_FILE = '.s.PGSQL.5432'
USER = 'whaledeck'
DATABASE = 'postgres'
PASSWD = b'root:x:0:0:root:/root:/usr/sbin/nologin\nwhaledeck-pg:x:10002:10002:PostgreSQL:/work:/usr/sbin/nologin\n'
SERVER_SYSCALLS = ('shmget', 'shmat', 'shmdt', 'shmctl', 'signalfd', 'signalfd4')


class ServiceError(Exception):
    """A bounded service startup or cleanup failure."""


def socket_path(directory):
    return f'/proc/self/fd/{directory}/{SOCKET_FILE}'


def ready(directory):
    address = socket_path(directory)
    try:
        info = os.stat(SOCKET_FILE, dir_fd=directory, follow_symlinks=False)
        if not stat.S_ISSOCK(info.st_mode) or info.st_uid != UID or info.st_gid != UID:
            return False
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
            connection.settimeout(0.4)
            connection.connect(address)
            peer = connection.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, struct.calcsize('3i'))
            _, uid, gid = struct.unpack('3i', peer)
            if uid != UID or gid != UID:
                return False
            parameters = f'user\0{USER}\0database\0{DATABASE}\0\0'.encode('ascii')
            connection.sendall(struct.pack('!II', len(parameters) + 8, 196608) + parameters)
            with connection.makefile('rb') as reply:
                budget = 8192
                authenticated = False
                while budget >= 5:
                    header = reply.read(5)
                    if len(header) != 5:
                        return False
                    length, = struct.unpack('!I', header[1:])
                    if not 4 <= length < budget or header[:1] == b'E':
                        return False
                    data = reply.read(length - 4)
                    if len(data) != length - 4:
                        return False
                    budget -= length + 1
                    if header[:1] == b'R':
                        authenticated = data == b'\0\0\0\0'
                        if not authenticated:
                            return False
                    if header[:1] == b'Z':
                        return authenticated and data == b'I' and os.path.samestat(
                            info, os.stat(SOCKET_FILE, dir_fd=directory, follow_symlinks=False))
    except OSError:
        return False
    return False


def mount_client(config, directory):
    info = os.fstat(directory)
    path = os.readlink(f'/proc/self/fd/{directory}')
    if (not os.path.isabs(path) or not stat.S_ISDIR(info.st_mode) or info.st_uid != UID or info.st_gid != UID
            or stat.S_IMODE(info.st_mode) != 0o755 or not os.path.samestat(info, os.stat(path, follow_symlinks=False))):
        raise ServiceError('POSTGRES_SOCKET_CHANGED')
    config['mounts'].append({
        'destination': CLIENT_SOCKET, 'type': 'bind', 'source': path,
        'options': ['bind', 'ro', 'nosuid', 'nodev', 'noexec', 'rprivate'],
    })
    config['process']['env'].extend([
        'PGHOST=' + CLIENT_SOCKET, 'PGPORT=5432', 'PGDATABASE=' + DATABASE, 'PGUSER=' + USER,
    ])


def configuration(isolation, rootfs, files, bundle, projected, image, parent, argv, cgroup):
    config = isolation.oci_config(files, bundle, projected, argv, UID, CPU_MILLIS, MEMORY_MIB,
                                  rootfs_policy=rootfs, runtime_image=image)
    config['linux']['cgroupsPath'] = parent + '/' + cgroup
    config['linux']['resources']['pids']['limit'] = PIDS
    config['linux']['seccomp']['syscalls'].append({'names': list(SERVER_SYSCALLS), 'action': 'SCMP_ACT_ALLOW'})
    config['mounts'].append({
        'destination': '/etc/passwd', 'type': 'bind',
        'source': os.path.join(os.readlink(f'/proc/self/fd/{bundle}'), 'postgres-passwd'),
        'options': ['bind', 'ro', 'nosuid', 'nodev', 'noexec', 'rprivate'],
    })
    return config


@contextlib.contextmanager
def launch(isolation, rootfs, files, bundle, projected, image, parent, sockets, run_id):
    bundle_path = Path(os.readlink(f'/proc/self/fd/{bundle}'))
    name = 'whaledeck-dev-postgres-' + run_id
    state = bundle_path / '.postgres-state'
    state.mkdir(mode=0o700)
    prefix = ['/usr/bin/runc', '--root', str(state)]
    env = {'PATH': '/usr/bin:/bin', 'LANG': 'C'}
    options = {'stdin': subprocess.DEVNULL, 'stdout': subprocess.DEVNULL, 'stderr': subprocess.DEVNULL, 'env': env}
    passwd = os.open('postgres-passwd', os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC,
                     0o644, dir_fd=bundle)
    with os.fdopen(passwd, 'wb') as stream:
        os.fchmod(stream.fileno(), 0o644)
        stream.write(PASSWD)

    def remove(container):
        try:
            subprocess.run(prefix + ['delete', '--force', container], timeout=12, check=True, **options)
        except (OSError, subprocess.SubprocessError):
            raise ServiceError('CLEANUP_UNCONFIRMED') from None
        if any(state.iterdir()):
            raise ServiceError('CLEANUP_UNCONFIRMED')

    initialize = [
        f'{BIN}/initdb', '--pgdata=/work/data', '--username=' + USER, '--auth-local=trust', '--auth-host=reject',
        '--no-locale', '--encoding=UTF8', '--no-instructions', '-c', 'shared_buffers=16MB', '-c', 'max_connections=12',
    ]
    config = configuration(isolation, rootfs, files, bundle, projected, image, parent, initialize, 'postgres-init')
    rootfs.write_metadata(bundle, 'config.json', config)
    try:
        subprocess.run(prefix + ['run', '--bundle', str(bundle_path), name + '-init'], timeout=60, check=True, **options)
    except (OSError, subprocess.SubprocessError):
        remove(name + '-init')
        raise ServiceError('POSTGRES_INITIALIZATION_FAILED') from None
    if any(state.iterdir()):
        remove(name + '-init')

    os.unlink('config.json', dir_fd=bundle)
    server = [f'{BIN}/postgres', '-D', '/work/data', '-c', 'listen_addresses=',
              '-c', 'unix_socket_directories=/work/socket', '-c', 'unix_socket_permissions=0777',
              '-c', 'logging_collector=off', '-c', 'fsync=on', '-c', 'max_parallel_workers=0']
    config = configuration(isolation, rootfs, files, bundle, projected, image, parent, server, 'postgres')
    rootfs.write_metadata(bundle, 'config.json', config)
    process = subprocess.Popen(prefix + ['run', '--bundle', str(bundle_path), name], **options)
    try:
        deadline = time.monotonic() + 20
        while not ready(sockets):
            if process.poll() is not None:
                raise ServiceError('POSTGRES_START_FAILED')
            if time.monotonic() >= deadline:
                raise ServiceError('POSTGRES_READY_TIMEOUT')
            time.sleep(0.1)
        yield sockets
    finally:
        if process.poll() is None:
            try:
                subprocess.run(prefix + ['kill', name, 'TERM'], timeout=3, check=True, **options)
                process.wait(timeout=5)
            except (OSError, subprocess.SubprocessError):
                remove(name)
                process.wait(timeout=5)
        if any(state.iterdir()):
            remove(name)
