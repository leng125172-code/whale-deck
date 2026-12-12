#!/usr/bin/env python3
"""Read deployment layout declarations without executing the selected source.

Git reads immutable revision objects, not a mutable checkout declaration.
The archive declaration is bound to the verified release's source revision.
"""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys

sys.dont_write_bytecode = True
SOURCE_CONTRACT = 'deploy/host/managed-layout.json'
RELEASE_CONTRACT = 'capabilities/managed-layout.json'
DATABASE_SOURCE_CONTRACT = 'bootstrap/storage-layout-support.json'
DATABASE_RELEASE_CONTRACT = 'capabilities/database-storage-layout.json'
DATABASE_CONFIGURATION = Path('/etc/database-platform/storage-layout.json')
DATABASE_BOOT_HELPER = Path('/usr/local/libexec/database-platform-storage-layout.py')
FILE_BACKUP_CONFIGURATION = Path('/etc/whaledeck/file-backups.json')
APPLICATION_BACKUP_CONFIGURATION = Path('/etc/whaledeck/application-backups.json')
APPLICATION_STORAGE_HELPER = Path('/usr/local/libexec/whaledeck-application-storage.py')
RUNTIME_CACHE_CONFIGURATION = Path('/etc/whaledeck/runtime-image-cache.json')
DEVELOPMENT_CONFIGURATION = Path('/etc/whaledeck/development-storage.json')
DEVELOPMENT_LAYOUT = Path('/var/lib/whaledeck-development-disks/layout.json')
DEVELOPMENT_READINESS_ROOT = Path('/etc/systemd/system')
CONFIGURATION_OWNER = 0
MAXIMUM = 4096
REVISION = re.compile(r'[a-f0-9]{40}\Z')


class Rejected(ValueError):
    pass


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result: raise Rejected('LAYOUT_CONTRACT_INVALID')
        result[key] = value
    return result


def contract(raw, *, revision=None, database=False):
    if not 0 < len(raw) <= MAXIMUM: raise Rejected('LAYOUT_CONTRACT_INVALID')
    value = json.loads(raw, object_pairs_hook=unique)
    versions_key = 'storageLayoutVersions' if database else 'managedDataLayoutVersions'
    revision_key = 'databaseRevision' if database else 'sourceRevision'
    fields = {'schemaVersion', versions_key} | ({revision_key} if revision is not None else set())
    optional = ({'serviceMountNamespaceVersions'} if database else
                {'fileBackupLayoutVersions', 'applicationBackupLayoutVersions', 'runtimeImageCacheLayoutVersions',
                 'developmentStorageLayoutVersions'})
    allowed = optional
    if isinstance(value, dict): extra = set(value) - fields
    else: extra = {'invalid'}
    if (not isinstance(value, dict) or not fields <= set(value) or not extra <= allowed or type(value['schemaVersion']) is not int
            or value['schemaVersion'] != 1 or revision is not None and value[revision_key] != revision):
        raise Rejected('LAYOUT_CONTRACT_INVALID')
    for key in (versions_key, *(sorted(optional & set(value)))):
        versions = value[key]
        if (not isinstance(versions, list) or not 1 <= len(versions) <= 8
                or any(type(v) is not int or not 1 <= v <= 32 for v in versions) or len(set(versions)) != len(versions)):
            raise Rejected('LAYOUT_CONTRACT_INVALID')
    return value


def git(repository, *args):
    result = subprocess.run(['/usr/bin/git', '--no-pager', '-c', 'safe.directory=' + str(repository),
                             '-c', 'core.hooksPath=/dev/null', '-c', 'core.fsmonitor=false',
                             '-C', str(repository), *args], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=10,
                            env={'PATH': '/usr/bin:/bin', 'HOME': '/nonexistent', 'LANG': 'C',
                                 'GIT_OPTIONAL_LOCKS': '0', 'GIT_CONFIG_NOSYSTEM': '1',
                                 'GIT_NO_REPLACE_OBJECTS': '1',
                                 'GIT_CONFIG_GLOBAL': '/dev/null'}, cwd='/')
    return result


def source_contract(repository, revision, *, database=False):
    source_path = DATABASE_SOURCE_CONTRACT if database else SOURCE_CONTRACT
    repository = Path(repository)
    if (not REVISION.fullmatch(revision) or not repository.is_absolute()
            or repository.resolve(strict=True) != repository):
        raise Rejected('LAYOUT_SOURCE_INVALID')
    probe = git(repository, 'cat-file', '-t', revision)
    if probe.returncode or probe.stdout != b'commit\n': raise Rejected('LAYOUT_SOURCE_INVALID')
    row = git(repository, 'ls-tree', revision, '--', source_path)
    if row.returncode: raise Rejected('LAYOUT_SOURCE_INVALID')
    if not row.stdout: return None
    if len(row.stdout) > 256: raise Rejected('LAYOUT_SOURCE_INVALID')
    match = re.fullmatch(rb'100644 blob ([a-f0-9]{40})\t' + re.escape(source_path.encode()) + rb'\n', row.stdout)
    if match is None: raise Rejected('LAYOUT_SOURCE_INVALID')
    oid = match[1].decode()
    size = git(repository, 'cat-file', '-s', oid)
    if size.returncode or not re.fullmatch(rb'[0-9]{1,5}\n', size.stdout): raise Rejected('LAYOUT_SOURCE_INVALID')
    length = int(size.stdout)
    if not 0 < length <= MAXIMUM: raise Rejected('LAYOUT_CONTRACT_INVALID')
    blob = git(repository, 'cat-file', 'blob', oid)
    if blob.returncode or len(blob.stdout) != length: raise Rejected('LAYOUT_SOURCE_INVALID')
    return contract(blob.stdout, database=database)


def release_contract(root, revision, *, database=False):
    if not REVISION.fullmatch(revision): raise Rejected('LAYOUT_SOURCE_INVALID')
    root = Path(root)
    if not root.is_absolute() or root.resolve(strict=True) != root: raise Rejected('LAYOUT_SOURCE_INVALID')
    parent = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        try: child = os.open('capabilities', os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=parent)
        except FileNotFoundError: return None
        try:
            filename = Path(DATABASE_RELEASE_CONTRACT if database else RELEASE_CONTRACT).name
            try: fd = os.open(filename, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=child)
            except FileNotFoundError: return None
            try:
                info = os.fstat(fd)
                if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_mode & 0o022
                        or not 0 < info.st_size <= MAXIMUM): raise Rejected('LAYOUT_CONTRACT_INVALID')
                raw = os.read(fd, MAXIMUM + 1)
                if len(raw) != info.st_size: raise Rejected('LAYOUT_CONTRACT_INVALID')
                return contract(raw, revision=revision, database=database)
            finally: os.close(fd)
        finally: os.close(child)
    finally: os.close(parent)


def require_compatible(profile, declaration, *, backup_version=1, application_version=0, runtime_cache_version=0,
                       development_version=0):
    if not (declaration is None and profile['dataRoot'] == '/data/WhaleDeck') and (
            declaration is None or profile['schemaVersion'] not in declaration['managedDataLayoutVersions']):
        raise Rejected('LAYOUT_UNSUPPORTED')
    if (type(backup_version) is not int or not 1 <= backup_version <= 32
            or backup_version not in ((declaration or {}).get('fileBackupLayoutVersions', [1]))):
        raise Rejected('FILE_BACKUP_LAYOUT_UNSUPPORTED')
    if (type(application_version) is not int or not 0 <= application_version <= 32 or application_version
            and application_version not in ((declaration or {}).get('applicationBackupLayoutVersions', []))):
        raise Rejected('APPLICATION_BACKUP_LAYOUT_UNSUPPORTED')
    if (type(runtime_cache_version) is not int or not 0 <= runtime_cache_version <= 32 or runtime_cache_version
            and runtime_cache_version not in ((declaration or {}).get('runtimeImageCacheLayoutVersions', []))):
        raise Rejected('RUNTIME_IMAGE_CACHE_LAYOUT_UNSUPPORTED')
    if (type(development_version) is not int or not 0 <= development_version <= 32 or development_version
            and development_version not in ((declaration or {}).get('developmentStorageLayoutVersions', [1, 2]))):
        raise Rejected('DEVELOPMENT_STORAGE_LAYOUT_UNSUPPORTED')


def database_layout_version():
    """Read only the compatibility requirement, without executing a checkout.

    Device, namespace, credentials and directory validation belong to the
    database storage helper. A registered layout always needs explicit target
    support, including at the old default paths: an old target must not silently
    ignore the registration's missing-volume/empty-directory protections.
    """
    return layout_version(DATABASE_CONFIGURATION, missing_guard=DATABASE_BOOT_HELPER)


def layout_version(path, *, missing_guard=None, maximum=8192, modes=(0o600, 0o644)):
    try: fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    except FileNotFoundError:
        if os.path.lexists(path) or path.parent.is_symlink() or missing_guard is not None and os.path.lexists(missing_guard):
            raise Rejected('DATABASE_LAYOUT_CONFIGURATION_MISSING')
        return None
    try:
        info = os.fstat(fd)
        parent = path.parent.stat(follow_symlinks=False)
        if (path.parent.resolve(strict=True) != path.parent or not stat.S_ISDIR(parent.st_mode)
                or parent.st_uid != CONFIGURATION_OWNER or parent.st_mode & 0o022
                or not stat.S_ISREG(info.st_mode) or info.st_uid != CONFIGURATION_OWNER
                or info.st_nlink != 1 or stat.S_IMODE(info.st_mode) not in modes
                or not 0 < info.st_size <= maximum):
            raise Rejected('DATABASE_LAYOUT_CONFIGURATION_INVALID')
        raw = os.read(fd, maximum + 1)
        after = os.fstat(fd)
        if len(raw) != info.st_size or (info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns) != (
                after.st_ino, after.st_size, after.st_mtime_ns, after.st_ctime_ns):
            raise Rejected('DATABASE_LAYOUT_CONFIGURATION_CHANGED')
        value = json.loads(raw, object_pairs_hook=unique)
        version = value.get('schemaVersion') if isinstance(value, dict) else None
        if type(version) is not int or not 1 <= version <= 32:
            raise Rejected('DATABASE_LAYOUT_CONFIGURATION_INVALID')
        return version
    finally: os.close(fd)


def file_backup_layout_version():
    # Registered database namespaces require the integrated reader even before
    # the first file policy is published. A lost policy cannot select old code.
    required = 2 if database_layout_version() is not None else 1
    selected = layout_version(FILE_BACKUP_CONFIGURATION, maximum=16384,
                              modes=(0o400, 0o440, 0o444, 0o600, 0o640, 0o644))
    return max(required, selected or 1)


def application_backup_layout_version():
    selected = layout_version(APPLICATION_BACKUP_CONFIGURATION, missing_guard=APPLICATION_STORAGE_HELPER)
    return selected or (1 if database_layout_version() is not None else 0)


def runtime_cache_layout_version():
    selected = layout_version(RUNTIME_CACHE_CONFIGURATION)
    # Registration requires the new reader before the first cache policy too.
    return selected or (1 if database_layout_version() is not None else 0)


def development_storage_layout_version():
    selected = layout_version(DEVELOPMENT_CONFIGURATION, maximum=16384)
    provision = layout_version(DEVELOPMENT_LAYOUT, maximum=65536)
    readiness = any(os.path.lexists(DEVELOPMENT_READINESS_ROOT / ('whaledeck-development-' + key + '-ready.service'))
                    for key in ('runtime', 'archive'))
    # Capability4 also covers the generated readiness units and --mounted
    # helper protocol. The stored data schema stays3. An older schema3 reader
    # must not replace this helper while leaving new units/drop-ins behind.
    return max(selected or 0, 4 if database_layout_version() is not None or provision == 2 or readiness else 0)


def require_database_compatible(version, declaration, *, required=False):
    if version is None and not required: return
    expected = 1 if version is None else version
    if declaration is None or expected not in declaration['storageLayoutVersions']:
        raise Rejected('DATABASE_LAYOUT_UNSUPPORTED')
    # Registration requires the reader used by strict Agent services, even at
    # legacy paths and before any backup runs. The private data schema remains1;
    # it does not distinguish older readers that cannot attest service binds.
    if 1 not in declaration.get('serviceMountNamespaceVersions', []):
        raise Rejected('DATABASE_SERVICE_MOUNT_NAMESPACE_UNSUPPORTED')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('operation', choices=('source', 'release', 'emit-release',
                                             'database-source', 'database-release', 'emit-database-release'))
    parser.add_argument('--repository', type=Path)
    parser.add_argument('--release-root', type=Path)
    parser.add_argument('--revision', required=True)
    parser.add_argument('--data-root')
    parser.add_argument('--require-database-layout', action='store_true')
    parser.add_argument('--require-registered-storage', action='store_true')
    args = parser.parse_args()
    database = args.operation in ('database-source', 'database-release', 'emit-database-release')
    if args.require_database_layout and not database or database and args.data_root is not None:
        raise Rejected('LAYOUT_SOURCE_INVALID')
    if args.require_registered_storage and (database or args.operation not in ('source', 'release')):
        raise Rejected('LAYOUT_SOURCE_INVALID')
    if args.operation in ('source', 'emit-release', 'database-source', 'emit-database-release'):
        if args.repository is None: raise Rejected('LAYOUT_SOURCE_INVALID')
        declaration = source_contract(args.repository, args.revision, database=database)
    else:
        if args.release_root is None: raise Rejected('LAYOUT_SOURCE_INVALID')
        declaration = release_contract(args.release_root, args.revision, database=database)
    if args.operation in ('emit-release', 'emit-database-release'):
        if declaration is None: raise Rejected('LAYOUT_CONTRACT_MISSING')
        print(json.dumps({**declaration, ('databaseRevision' if database else 'sourceRevision'): args.revision}, sort_keys=True))
        return
    if database:
        version = database_layout_version()
        require_database_compatible(version, declaration, required=args.require_database_layout)
        print(json.dumps({'compatible': True, 'databaseStorageLayoutVersion': version,
                          'declared': declaration is not None}))
        return
    specification = importlib.util.spec_from_file_location('managed_paths', Path(__file__).with_name('whaledeck-managed-paths.py'))
    paths = importlib.util.module_from_spec(specification); specification.loader.exec_module(paths)
    profile = paths.resolve(args.data_root)
    backup_version = file_backup_layout_version()
    application_version = application_backup_layout_version()
    runtime_cache_version = runtime_cache_layout_version()
    development_version = development_storage_layout_version()
    if args.require_registered_storage:
        # The unified installer will register database storage after this
        # preflight. Require every consumer before the registration exists.
        backup_version = max(backup_version, 2)
        application_version = max(application_version, 1)
        runtime_cache_version = max(runtime_cache_version, 1)
        development_version = max(development_version, 4)
    require_compatible(profile, declaration, backup_version=backup_version, application_version=application_version,
                       runtime_cache_version=runtime_cache_version, development_version=development_version)
    print(json.dumps({'compatible': True, 'managedDataLayoutVersion': profile['schemaVersion'],
                      'fileBackupLayoutVersion': backup_version,
                      'applicationBackupLayoutVersion': application_version,
                      'runtimeImageCacheLayoutVersion': runtime_cache_version,
                      'developmentStorageLayoutVersion': development_version,
                      'legacyLocation': profile['dataRoot'] == paths.LEGACY, 'declared': declaration is not None}))


if __name__ == '__main__':
    try: main()
    except (ValueError, OSError, TypeError, KeyError, subprocess.SubprocessError, RecursionError):
        print('LAYOUT_COMPATIBILITY_REJECTED', file=sys.stderr)
        raise SystemExit(2) from None
