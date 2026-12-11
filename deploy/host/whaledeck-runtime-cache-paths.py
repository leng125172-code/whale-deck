#!/usr/bin/env python3
"""Fixed Runner image cache registration; no request-selected host location."""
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
CONFIGURATION = Path('/etc/whaledeck/runtime-image-cache.json')
DATABASE_CONFIGURATION = Path('/etc/database-platform/storage-layout.json')
DATABASE_HELPER = Path('/usr/local/libexec/database-platform-storage-layout.py')
LEGACY = Path('/var/lib/whaledeck-development-images')
FIELDS = {'schemaVersion', 'targetRoot', 'targetInode', 'mode', 'mountPoint',
          'filesystemUuid', 'databaseNamespaceRoot', 'databaseNamespaceInode'}


def registered():
    return any(os.path.lexists(path) for path in (CONFIGURATION, DATABASE_CONFIGURATION, DATABASE_HELPER))


def require(value):
    if not value: raise ValueError('WORKSPACE_RUNTIME_CACHE_REJECTED')


class RuntimeCachePaths:
    def __init__(self, files, driver, storage=None):
        self.f, self.d = files, driver
        self.s = storage

    def reader(self):
        if self.s is None:
            # Runtime callers load their own fixed installed sibling; the
            # explicit installer may load its selected source copy instead.
            path = Path(__file__).with_name('whaledeck-storage-paths.py')
            spec = importlib.util.spec_from_file_location('runtime_cache_storage_paths', path)
            module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
            self.s = module.StoragePaths(self.f)
        return self.s

    def expected(self, value=None):
        profile = self.reader().profile()
        root = profile['runtimeRoot'] + '/whaledeck/development-images'
        managed = self.f.BASE.rstrip('/')
        require(not (root == managed or root.startswith(managed + '/') or managed.startswith(root + '/')))
        facts = dict(targetRoot=root, mode=profile['mode'], mountPoint=profile['runtime']['mountPoint'],
                     filesystemUuid=profile['runtime']['filesystemUuid'], databaseNamespaceRoot=profile['runtimeRoot'],
                     databaseNamespaceInode=profile['namespaceInodes']['runtime'])
        if value is not None: require(all(type(value[k]) is type(v) and value[k] == v for k, v in facts.items()))
        return facts

    def configuration(self):
        with self.d.absolute(CONFIGURATION.parent) as parent:
            self.d.directory(parent)
            value = self.d.read_json(parent, CONFIGURATION.name, 8192)
        require(set(value) == FIELDS and type(value['schemaVersion']) is int and value['schemaVersion'] == 1
                and type(value['targetInode']) is int and 0 < value['targetInode'] < 2**64)
        self.expected(value)
        return value

    def attest(self, value, descriptor, *, read_only=False):
        require(self.configuration() == value)
        self.d.directory(descriptor, private=True)
        self.reader().attest('runtime', descriptor, root=value['targetRoot'], inode=value['targetInode'], read_only=read_only)

    @contextlib.contextmanager
    def directory(self, *, legacy=LEGACY, read_only=False, create=False):
        if registered():
            value = self.configuration()
            with self.d.absolute(value['targetRoot']) as descriptor:
                self.attest(value, descriptor, read_only=read_only)
                yield descriptor, True
                self.attest(value, descriptor, read_only=read_only)
            return
        # Preserve the old physical NVMe import requirement. Existing readers
        # retain the original private-directory and digest verification policy.
        try:
            with self.d.absolute(legacy) as existing:
                self.d.directory(existing, private=True)
                if not read_only:
                    info = os.fstat(existing); self.d.require_nvme(f'{os.major(info.st_dev)}:{os.minor(info.st_dev)}')
        except FileNotFoundError:
            require(create and not read_only)
            with self.d.absolute(legacy.parent) as parent:
                self.d.directory(parent)
                info = os.fstat(parent); self.d.require_nvme(f'{os.major(info.st_dev)}:{os.minor(info.st_dev)}')
                try: os.mkdir(legacy.name, 0o700, dir_fd=parent); os.fsync(parent)
                except FileExistsError: pass
        with self.d.absolute(legacy) as descriptor:
            self.d.directory(descriptor, private=True)
            if not read_only:
                info = os.fstat(descriptor); self.d.require_nvme(f'{os.major(info.st_dev)}:{os.minor(info.st_dev)}')
            yield descriptor, False

    def configure(self, *, check=False, initialize_existing=False):
        require(os.geteuid() == 0)
        if not registered(): return False
        if os.path.lexists(CONFIGURATION):
            with self.directory(read_only=True): pass
            return False
        require(not check)
        facts = self.expected()
        # Never silently strand an existing, unregistered cache at the old
        # location. The operator must explicitly choose the new layout.
        if os.path.lexists(LEGACY) and str(LEGACY) != facts['targetRoot']:
            with self.d.absolute(LEGACY) as old:
                self.d.directory(old, private=True)
                require(initialize_existing or not os.listdir(old))
        with self.d.absolute(CONFIGURATION.parent) as metadata:
            self.d.directory(metadata); fcntl.flock(metadata, fcntl.LOCK_EX)
            if os.path.lexists(CONFIGURATION):
                with self.directory(read_only=True): pass
                return False
            with self.reader().namespace('runtime') as (profile, namespace):
                self.reader().attest('runtime', namespace)
                opened = []
                try:
                    parent = namespace
                    for name, mode in [('whaledeck', 0o755), ('development-images', 0o700)]:
                        made = False
                        try: os.mkdir(name, mode, dir_fd=parent); made = True
                        except FileExistsError: pass
                        child = self.f.open_at(parent, name, os.O_RDONLY | os.O_DIRECTORY); opened.append(child)
                        if made: os.fchmod(child, mode); os.fsync(child); os.fsync(parent)
                        self.d.directory(child, private=mode == 0o700)
                        parent = child
                    require(initialize_existing or not os.listdir(parent))
                    value = dict(schemaVersion=1, targetInode=os.fstat(parent).st_ino, **facts)
                    self.reader().attest('runtime', parent, root=facts['targetRoot'], inode=value['targetInode'])
                    temporary = '.runtime-image-cache-' + uuid.uuid4().hex
                    fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=metadata)
                    try:
                        with os.fdopen(fd, 'wb') as stream:
                            stream.write(json.dumps(value, separators=(',', ':')).encode()); stream.flush(); os.fsync(stream.fileno())
                        self.f.exchange(metadata, temporary, metadata, CONFIGURATION.name, 1); os.fsync(metadata)
                    finally:
                        with contextlib.suppress(FileNotFoundError): os.unlink(temporary, dir_fd=metadata)
                finally:
                    for descriptor in reversed(opened): os.close(descriptor)
        with self.directory(read_only=True): pass
        return True
