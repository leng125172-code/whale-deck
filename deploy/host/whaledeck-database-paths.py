#!/usr/bin/env python3
"""Fixed database backup scope and FD-based capacity; no path-selection API."""
import contextlib
import importlib.util
import json
import os
from pathlib import Path
import stat
import sys

sys.dont_write_bytecode = True
LIBEXEC = Path('/usr/local/libexec')
DATABASE_CONFIGURATION = Path('/etc/database-platform/storage-layout.json')
DATABASE_HELPER = LIBEXEC / 'database-platform-storage-layout.py'
LEGACY_ROOT = Path('/data/DockerData')


def require(value):
    if not value: raise ValueError('DATABASE_STORAGE_REJECTED')


def root_module(name):
    require(name in ('whaledeck-files.py', 'whaledeck-file-backups.py', 'whaledeck-storage-paths.py'))
    path = LIBEXEC / name
    require(path.resolve(strict=True) == path)
    parent = path.parent.stat(follow_symlinks=False)
    require(stat.S_ISDIR(parent.st_mode) and parent.st_uid == 0 and not parent.st_mode & 0o022)
    descriptor = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    try:
        before = os.fstat(descriptor)
        require(stat.S_ISREG(before.st_mode) and before.st_uid == 0 and before.st_nlink == 1
                and not before.st_mode & 0o022 and 0 < before.st_size <= 131072)
        raw = os.read(descriptor, 131073); after = os.fstat(descriptor)
        require(len(raw) == before.st_size and (before.st_dev, before.st_ino, before.st_size, before.st_mtime_ns, before.st_ctime_ns)
                == (after.st_dev, after.st_ino, after.st_size, after.st_mtime_ns, after.st_ctime_ns))
    finally: os.close(descriptor)
    specification = importlib.util.spec_from_loader('database_paths_' + name.replace('-', '_').replace('.', '_'), loader=None)
    module = importlib.util.module_from_spec(specification); module.__file__ = str(path)
    sys.modules[specification.name] = module
    exec(compile(raw, str(path), 'exec'), module.__dict__)
    return module


class DatabasePaths:
    def __init__(self, files, backups, storage):
        self.f, self.b = files, backups
        self.reader = storage.StoragePaths(files)

    def registered(self):
        # A lost policy/helper is an error, including a dangling symlink. It
        # must never silently turn an installed instance into the legacy path.
        return os.path.lexists(DATABASE_CONFIGURATION) or os.path.lexists(DATABASE_HELPER)

    @contextlib.contextmanager
    def namespace(self, kind):
        require(kind in ('runtime', 'backup'))
        try:
            if self.registered():
                with self.reader.namespace(kind) as (value, descriptor):
                    yield value[kind + 'Root'], value['mode'], descriptor
            else:
                require(kind == 'backup')
                backup = self.b.FileBackups(self.f); policy = backup.configuration()
                require(policy['schemaVersion'] == 1 and backup.location(policy) == str(LEGACY_ROOT / 'whaledeck/file-backups'))
                with self.reader.absolute(LEGACY_ROOT) as descriptor:
                    # The original workstation's parent can be user-owned/0775.
                    # Preserve it; legacy authority is the fixed path and existing
                    # Root policy's mounted UUID/HDD proof, not a new chown rule.
                    require(stat.S_ISDIR(os.fstat(descriptor).st_mode))
                    backup.attest(policy, descriptor, read_only=True)
                    yield str(LEGACY_ROOT), 'legacy-hdd', descriptor
        except self.f.Rejected:
            raise ValueError('DATABASE_STORAGE_REJECTED') from None

    @staticmethod
    def capacity(descriptor):
        value = os.fstatvfs(descriptor)
        require(value.f_frsize > 0 and value.f_blocks > 0 and 0 <= value.f_bavail <= value.f_bfree <= value.f_blocks)
        used = value.f_blocks - value.f_bfree
        denominator = used + value.f_bavail
        # df's ceiling includes space available to ordinary writes and excludes
        # filesystem-reserved blocks. No path is reopened after attestation.
        percent = (100 * used + denominator - 1) // denominator if denominator else 100
        return dict(totalBytes=value.f_blocks * value.f_frsize, freeBytes=value.f_bfree * value.f_frsize,
                    availableBytes=value.f_bavail * value.f_frsize, usedPercent=percent)

    def backup_root(self):
        with self.namespace('backup') as (root, _, descriptor):
            self.capacity(descriptor)
            return root

    def usage(self):
        with self.namespace('backup') as (_, _, descriptor): return self.capacity(descriptor)['usedPercent']

    def diagnostics(self):
        result = []
        for kind in (('runtime', 'backup') if self.registered() else ('backup',)):
            with self.namespace(kind) as (root, mode, descriptor):
                result.append(dict(domain=kind, path=root, mode=mode, **self.capacity(descriptor)))
        return dict(storage=result)


def installed():
    return DatabasePaths(*(root_module(name) for name in
        ('whaledeck-files.py', 'whaledeck-file-backups.py', 'whaledeck-storage-paths.py')))


def main():
    require(os.geteuid() == 0 and tuple(sys.argv[1:]) in (('environment',), ('usage',), ('diagnostics',)))
    engine = installed()
    if sys.argv[1] == 'environment': print('WHALEDECK_DATABASE_BACKUP_ROOT\t' + engine.backup_root())
    elif sys.argv[1] == 'usage': print(engine.usage())
    else: print(json.dumps(engine.diagnostics()))


if __name__ == '__main__':
    try: main()
    except (OSError, ValueError, TypeError, KeyError, RecursionError):
        print(json.dumps(dict(storage='failed', code='DATABASE_STORAGE_REJECTED')), file=sys.stderr)
        raise SystemExit(2) from None
