#!/usr/bin/env python3
"""Attest registered database namespaces inside hardened host services.

No CLI or caller-selected registration. Consumers select their own fixed child
names. A writable systemd bind is accepted only for the same filesystem subtree
and directory object; mount disappearance never selects an OS-disk fallback.
"""
import contextlib
import importlib.util
import os
from pathlib import Path, PurePosixPath
import re
import stat
import sys

sys.dont_write_bytecode = True
DATABASE_HELPER = Path('/usr/local/libexec/database-platform-storage-layout.py')
MOUNTINFO = Path('/proc/self/mountinfo')
FDINFO = Path('/proc/self/fdinfo')
UDEV = Path('/run/udev/data')
OWNER = 0
DIRECTORY = os.O_RDONLY | os.O_DIRECTORY


class StoragePaths:
    def __init__(self, files):
        self.f = files
        self.module = None
        self.helper_identity = None

    def require(self, value, code='FILES_BACKUP_MOUNT_MISMATCH'):
        if not value: raise self.f.Rejected(code)

    @contextlib.contextmanager
    def absolute(self, path):
        slash = os.open('/', DIRECTORY | os.O_CLOEXEC)
        try: descriptor = self.f.open_at(slash, str(path).lstrip('/') or '.', DIRECTORY, cross_mount=True)
        finally: os.close(slash)
        try: yield descriptor
        finally: os.close(descriptor)

    def database_module(self):
        # Execute only the fixed Root-installed copy, never the registered
        # user-owned checkout. Pin its identity for the lifetime of this reader.
        path = DATABASE_HELPER
        self.require(path.resolve(strict=True) == path, 'FILES_BACKUP_METADATA_UNSAFE')
        parent = path.parent.stat(follow_symlinks=False)
        self.require(stat.S_ISDIR(parent.st_mode) and parent.st_uid == OWNER and not parent.st_mode & 0o022,
                     'FILES_BACKUP_METADATA_UNSAFE')
        descriptor = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
        try:
            info = os.fstat(descriptor)
            self.require(stat.S_ISREG(info.st_mode) and info.st_uid == OWNER and info.st_nlink == 1
                         and not info.st_mode & 0o022 and 0 < info.st_size <= 131072, 'FILES_BACKUP_METADATA_UNSAFE')
            identity = info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns
            if self.module is not None:
                self.require(identity == self.helper_identity, 'FILES_BACKUP_TARGET_CHANGED')
                return self.module
            raw = os.read(descriptor, 131073)
            after = os.fstat(descriptor)
            self.require(len(raw) == info.st_size and identity ==
                         (after.st_dev, after.st_ino, after.st_size, after.st_mtime_ns, after.st_ctime_ns),
                         'FILES_BACKUP_METADATA_UNSAFE')
            spec = importlib.util.spec_from_loader('database_storage_reader', loader=None, origin=str(path))
            module = importlib.util.module_from_spec(spec)
            module.__file__ = str(path)
            exec(compile(raw, str(path), 'exec'), module.__dict__)
            self.module, self.helper_identity = module, identity
            return module
        finally: os.close(descriptor)

    def profile(self):
        try:
            module = self.database_module()
            value = module.profile()
            self.require(value is not None and module.is_ready(value), 'FILES_BACKUP_CONFIGURATION_INVALID')
            return value
        except (ValueError, TypeError, KeyError, RecursionError):
            raise self.f.Rejected('FILES_BACKUP_CONFIGURATION_INVALID') from None

    @staticmethod
    def beneath(path, parent):
        return path == parent or path.startswith(parent.rstrip('/') + '/')

    @staticmethod
    def unescape(value):
        return re.sub(r'\\([0-7]{3})', lambda match: chr(int(match[1], 8)), value)

    def mount_entry(self, descriptor):
        with (FDINFO / str(descriptor)).open(encoding='ascii') as stream:
            identity = stream.read(4097)
        ids = re.findall(r'(?m)^mnt_id:\s+([0-9]+)$', identity)
        self.require(len(identity) <= 4096 and len(ids) == 1)
        with MOUNTINFO.open(encoding='utf-8') as stream:
            raw = stream.read(1024 * 1024 + 1)
        self.require(len(raw) <= 1024 * 1024)
        rows = [row.split() for row in raw.splitlines() if row.startswith(ids[0] + ' ')]
        self.require(len(rows) == 1 and len(rows[0]) >= 10 and '-' in rows[0])
        row = rows[0]; separator = row.index('-')
        self.require(separator >= 6 and separator + 3 < len(row)
                     and row[separator + 1] in ('ext4', 'xfs'), 'FILES_BACKUP_FILESYSTEM_UNSUPPORTED')
        device = os.fstat(descriptor).st_dev
        self.require(row[2] == f'{os.major(device)}:{os.minor(device)}')
        source, mount = self.unescape(row[3]), self.unescape(row[4])
        for path in (source, mount):
            self.require(path.startswith('/') and os.path.normpath(path) == path
                         and not any(ord(c) < 32 for c in path))
        return row[2], source, mount

    def device_uuid(self, device, expected):
        with self.absolute(UDEV) as parent:
            info = os.fstat(parent)
            self.require(info.st_uid == OWNER and not info.st_mode & 0o022, 'FILES_BACKUP_DEVICE_METADATA_UNSAFE')
            descriptor = self.f.open_at(parent, 'b' + device, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
            try:
                info = os.fstat(descriptor)
                self.require(stat.S_ISREG(info.st_mode) and info.st_uid == OWNER and info.st_nlink == 1
                             and not info.st_mode & 0o022 and 0 < info.st_size <= 65536,
                             'FILES_BACKUP_DEVICE_METADATA_UNSAFE')
                raw = os.read(descriptor, 65537)
                self.require(len(raw) == info.st_size, 'FILES_BACKUP_DEVICE_METADATA_UNSAFE')
                lines = raw.decode('utf-8').splitlines()
                self.require([line for line in lines if line.startswith('E:ID_FS_UUID=')] == ['E:ID_FS_UUID=' + expected]
                             and lines.count('E:ID_FS_USAGE=filesystem') == 1, 'FILES_BACKUP_DEVICE_MISMATCH')
            finally: os.close(descriptor)

    def attest_mount(self, value, kind, descriptor, path, device=None):
        info = os.fstat(descriptor)
        self.require(stat.S_ISDIR(info.st_mode) and (device is None or info.st_dev == device))
        facts = value[kind]; approved = facts['mountPoint']
        self.require(self.beneath(path, approved))
        actual_device, source, mount = self.mount_entry(descriptor)
        self.require(self.beneath(path, mount))
        # mountinfo's root is filesystem-relative, including for systemd's
        # ReadWritePaths bind. Prove the same subtree, not just the same st_dev.
        actual = str(PurePosixPath(source) / os.path.relpath(path, mount))
        expected = str(PurePosixPath('/') / os.path.relpath(path, approved))
        self.require(actual == expected)
        self.device_uuid(actual_device, facts['filesystemUuid'])

    @contextlib.contextmanager
    def namespace(self, kind):
        self.require(kind in ('runtime', 'backup'), 'FILES_BACKUP_CONFIGURATION_INVALID')
        value = self.profile()
        with self.absolute(value[kind + 'Root']) as descriptor:
            self.require(os.fstat(descriptor).st_ino == value['namespaceInodes'][kind], 'FILES_BACKUP_TARGET_CHANGED')
            self.attest_mount(value, kind, descriptor, value[kind + 'Root'])
            yield value, descriptor

    def attest(self, kind, descriptor, *, root=None, inode=None, read_only=False):
        """Attest an already-open directory; no mkdir/chmod/chown or disk I/O."""
        path = os.readlink('/proc/self/fd/' + str(descriptor))
        self.require(path.startswith('/') and os.path.normpath(path) == path and not path.endswith(' (deleted)'))
        with self.namespace(kind) as (value, namespace):
            namespace_path = value[kind + 'Root']
            self.require(self.beneath(path, namespace_path))
            if root is not None: self.require(self.beneath(path, root))
            relative = os.path.relpath(path, namespace_path)
            current = self.f.open_at(namespace, relative, DIRECTORY, cross_mount=True)
            try:
                self.require(os.path.samestat(os.fstat(current), os.fstat(descriptor)), 'FILES_BACKUP_TARGET_CHANGED')
                if inode is not None:
                    self.require(type(inode) is int and inode > 0 and os.fstat(current).st_ino == inode,
                                 'FILES_BACKUP_TARGET_CHANGED')
                self.attest_mount(value, kind, descriptor, path, os.fstat(namespace).st_dev)
                self.attest_mount(value, kind, current, path, os.fstat(namespace).st_dev)
                if not read_only:
                    self.require(not os.fstatvfs(descriptor).f_flag & os.ST_RDONLY, 'FILES_BACKUP_READ_ONLY')
            finally: os.close(current)
            return value
