#!/usr/bin/env python3
"""Fixed application archive namespace; no caller-selected paths or migrations."""
import contextlib
import fcntl
import importlib.util
import json
import os
from pathlib import Path
import stat
import sys
import uuid

sys.dont_write_bytecode = True
CONFIGURATION = Path('/etc/whaledeck/application-backups.json')
DATABASE_CONFIGURATION = Path('/etc/database-platform/storage-layout.json')
DATABASE_HELPER = Path('/usr/local/libexec/database-platform-storage-layout.py')
LEGACY_TARGET = Path('/data/DockerData/whaledeck/application-backups')
LEGACY_FILE_TARGET = Path('/data/DockerData/whaledeck/file-backups')
LIBEXEC = Path('/usr/local/libexec')
FIELDS = {'schemaVersion', 'targetRoot', 'targetInode', 'mode', 'mountPoint',
          'filesystemUuid', 'databaseNamespaceRoot', 'databaseNamespaceInode'}


class Rejected(ValueError):
    def __init__(self): super().__init__('APPLICATION_BACKUP_STORAGE_REJECTED')


def require(value):
    if not value: raise Rejected()


def root_module(name):
    require(name in ('whaledeck-files.py', 'whaledeck-file-backups.py', 'whaledeck-storage-paths.py'))
    path = LIBEXEC / name
    require(path.resolve(strict=True) == path)
    parent = path.parent.stat(follow_symlinks=False)
    require(stat.S_ISDIR(parent.st_mode) and parent.st_uid == 0 and not parent.st_mode & 0o022)
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    try:
        before = os.fstat(fd)
        require(stat.S_ISREG(before.st_mode) and before.st_uid == 0 and before.st_nlink == 1
                and not before.st_mode & 0o022 and 0 < before.st_size <= 131072)
        raw = os.read(fd, 131073); after = os.fstat(fd)
        require(len(raw) == before.st_size and (before.st_ino, before.st_size, before.st_mtime_ns, before.st_ctime_ns)
                == (after.st_ino, after.st_size, after.st_mtime_ns, after.st_ctime_ns))
    finally: os.close(fd)
    spec = importlib.util.spec_from_loader('application_storage_' + name.replace('-', '_').replace('.', '_'), loader=None)
    module = importlib.util.module_from_spec(spec); module.__file__ = str(path)
    sys.modules[spec.name] = module
    exec(compile(raw, str(path), 'exec'), module.__dict__)
    return module


def installed():
    return ApplicationStorage(*(root_module(name) for name in
        ('whaledeck-files.py', 'whaledeck-file-backups.py', 'whaledeck-storage-paths.py')))


class ApplicationStorage:
    def __init__(self, files, backups, storage):
        self.f, self.b = files, backups
        self.reader = storage.StoragePaths(files)

    def configuration(self):
        with self.reader.absolute(CONFIGURATION.parent) as parent:
            info = os.fstat(parent)
            require(info.st_uid == 0 and not info.st_mode & 0o022)
            value = self.b.FileBackups(self.f).read_json(parent, CONFIGURATION.name, maximum=8192)
        require(set(value) == FIELDS and type(value['schemaVersion']) is int and value['schemaVersion'] == 1
                and type(value['targetInode']) is int and 0 < value['targetInode'] < 2**64)
        self.expected(value)
        return value

    def expected(self, value=None):
        legacy = value is not None and value.get('mode') == 'legacy-hdd'
        if value is None:
            legacy = not (os.path.lexists(DATABASE_CONFIGURATION) or os.path.lexists(DATABASE_HELPER))
        if legacy:
            policy = self.b.FileBackups(self.f).configuration()
            require(policy['schemaVersion'] == 1 and self.b.FileBackups.location(policy) == str(LEGACY_FILE_TARGET))
            facts = dict(targetRoot=str(LEGACY_TARGET), mode='legacy-hdd', mountPoint=policy['mountPoint'],
                         filesystemUuid=policy['filesystemUuid'], databaseNamespaceRoot=None, databaseNamespaceInode=None)
        else:
            profile = self.reader.profile()
            facts = dict(targetRoot=profile['backupRoot'] + '/whaledeck/application-backups', mode=profile['mode'],
                         mountPoint=profile['backup']['mountPoint'], filesystemUuid=profile['backup']['filesystemUuid'],
                         databaseNamespaceRoot=profile['backupRoot'], databaseNamespaceInode=profile['namespaceInodes']['backup'])
        self.b.FileBackups(self.f).approved_location(facts['targetRoot'])
        if value is not None: require(all(type(value[k]) is type(v) and value[k] == v for k, v in facts.items()))
        return facts

    def attest(self, value, descriptor, *, read_only=False):
        self.expected(value)
        info = os.fstat(descriptor)
        require(stat.S_ISDIR(info.st_mode) and info.st_uid == 0 and stat.S_IMODE(info.st_mode) == 0o700
                and info.st_ino == value['targetInode'])
        with self.reader.absolute(value['targetRoot']) as current:
            require(os.path.samestat(os.fstat(current), info))
        if value['mode'] == 'legacy-hdd':
            backup = self.b.FileBackups(self.f)
            backup.attest(backup.configuration(), descriptor, read_only=read_only)
        else:
            self.reader.attest('backup', descriptor, root=value['targetRoot'], inode=value['targetInode'], read_only=read_only)

    @contextlib.contextmanager
    def target(self, *, read_only=False):
        try:
            value = self.configuration()
            with self.reader.absolute(value['targetRoot']) as descriptor:
                self.attest(value, descriptor, read_only=read_only)
                yield value, descriptor
        except self.f.Rejected:
            raise Rejected() from None

    def configure(self, *, initialize_existing=False, check=False):
        require(os.geteuid() == 0)
        if os.path.lexists(CONFIGURATION):
            with self.target(read_only=True): pass
            return False
        require(not check)
        facts = self.expected()
        with self.reader.absolute(CONFIGURATION.parent) as metadata:
            info = os.fstat(metadata); require(info.st_uid == 0 and not info.st_mode & 0o022)
            fcntl.flock(metadata, fcntl.LOCK_EX)
            if os.path.lexists(CONFIGURATION):
                with self.target(read_only=True): pass
                return False
            if facts['mode'] == 'legacy-hdd':
                backup = self.b.FileBackups(self.f)
                with backup.target(create_namespace=False, read_only=True): pass
                base_path = str(LEGACY_TARGET.parent)
                parent_context = self.reader.absolute(base_path)
            else:
                base_path = facts['databaseNamespaceRoot']
                parent_context = self.reader.namespace('backup')
            with parent_context as opened:
                parent = opened if facts['mode'] == 'legacy-hdd' else opened[1]
                info = os.fstat(parent); require(info.st_uid == 0 and not info.st_mode & 0o022)
                ancestor = None
                try:
                    if facts['mode'] != 'legacy-hdd':
                        self.reader.attest('backup', parent)
                        made = False
                        try: os.mkdir('whaledeck', 0o755, dir_fd=parent); made = True
                        except FileExistsError: pass
                        ancestor = self.f.open_at(parent, 'whaledeck', os.O_RDONLY | os.O_DIRECTORY)
                        if made: os.fchmod(ancestor, 0o755); os.fsync(ancestor); os.fsync(parent)
                        info = os.fstat(ancestor); require(info.st_uid == 0 and not info.st_mode & 0o022)
                        parent = ancestor
                    made = False
                    try: os.mkdir('application-backups', 0o700, dir_fd=parent); made = True
                    except FileExistsError: pass
                    descriptor = self.f.open_at(parent, 'application-backups', os.O_RDONLY | os.O_DIRECTORY)
                    try:
                        if made: os.fchmod(descriptor, 0o700); os.fsync(descriptor); os.fsync(parent)
                        value = dict(schemaVersion=1, targetInode=os.fstat(descriptor).st_ino, **facts)
                        self.attest(value, descriptor)
                        require(facts['mode'] == 'legacy-hdd' or initialize_existing or not os.listdir(descriptor))
                        temporary = '.application-backups-' + uuid.uuid4().hex
                        fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=metadata)
                        try:
                            with os.fdopen(fd, 'wb') as stream:
                                stream.write(json.dumps(value, separators=(',', ':')).encode()); stream.flush(); os.fsync(stream.fileno())
                            self.f.exchange(metadata, temporary, metadata, CONFIGURATION.name, 1)
                            os.fsync(metadata)
                        finally:
                            with contextlib.suppress(FileNotFoundError): os.unlink(temporary, dir_fd=metadata)
                    finally: os.close(descriptor)
                finally:
                    if ancestor is not None: os.close(ancestor)
        with self.target(read_only=True): pass
        return True
