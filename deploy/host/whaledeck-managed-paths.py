#!/usr/bin/env python3
"""Root-owned managed data location; runtime requests cannot select host paths.

Only the managed apps/files/sites/workspaces namespace is described here.
Runtime-image and backup-device policies retain their separate attestations.
"""
import argparse
import grp
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys

CONFIGURATION = Path('/etc/whaledeck/managed-paths.json')
RESOURCES = Path('/etc/whaledeck/resources.json')
FILE_ROOTS = Path('/etc/whaledeck/file-roots.json')
REPOSITORIES = Path('/etc/whaledeck/repositories.json')
LEGACY = '/data/WhaleDeck'
FRESH_DEFAULT = '/var/lib/whaledeck-data'
DIRECTORY = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC


class Rejected(ValueError):
    pass


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result: raise Rejected('MANAGED_PATHS_INVALID')
        result[key] = value
    return result


def overlaps(left, right):
    return left == right or left.startswith(right + '/') or right.startswith(left + '/')


def validate(profile):
    if (not isinstance(profile, dict) or set(profile) != {'schemaVersion', 'dataRoot'}
            or type(profile['schemaVersion']) is not int or profile['schemaVersion'] != 1):
        raise Rejected('MANAGED_PATHS_INVALID')
    path = profile['dataRoot']
    forbidden = ['/bin', '/boot', '/dev', '/etc', '/home', '/lib', '/lib64', '/opt', '/proc',
                 '/root', '/run', '/sbin', '/sys', '/tmp', '/usr', '/var/tmp', '/var/log',
                 '/var/lib/docker', '/var/lib/containerd', '/var/lib/whaledeck-agent',
                 '/var/lib/whaledeck-files', '/var/lib/whaledeck-development',
                 '/var/lib/whaledeck-development-disks', '/var/lib/whaledeck-development-images',
                 '/data/GitRepos', '/data/DockerData']
    if (not isinstance(path, str) or len(path.encode()) > 2048
            or not re.fullmatch(r'/(?:[A-Za-z0-9._-]+/)+[A-Za-z0-9._-]+', path)
            or any(part in ('.', '..') for part in path.split('/'))
            or any(overlaps(path, protected) for protected in forbidden)
            or str(Path(path).resolve(strict=False)) != path):
        raise Rejected('MANAGED_PATHS_INVALID')
    return profile


def read_owned(path, *, owner=0):
    try: fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    except FileNotFoundError: return None
    try:
        info = os.fstat(fd)
        parent = os.stat(path.parent, follow_symlinks=False)
        if (not stat.S_ISDIR(parent.st_mode) or parent.st_uid != owner or parent.st_mode & 0o022
                or str(path.parent.resolve(strict=True)) != str(path.parent)
                or not stat.S_ISREG(info.st_mode) or info.st_uid != owner or info.st_nlink != 1
                or stat.S_IMODE(info.st_mode) not in (0o600, 0o640, 0o644) or not 0 < info.st_size <= 65536):
            raise Rejected('MANAGED_PATHS_METADATA_UNSAFE')
        raw = os.read(fd, 65537)
        if len(raw) != info.st_size: raise Rejected('MANAGED_PATHS_METADATA_UNSAFE')
        return json.loads(raw, object_pairs_hook=unique)
    finally: os.close(fd)


def resolve(data_root=None, *, configuration=CONFIGURATION, resources=RESOURCES,
            file_roots=FILE_ROOTS, repositories=REPOSITORIES, owner=0):
    existing = read_owned(configuration, owner=owner)
    requested = validate({'schemaVersion': 1, 'dataRoot': data_root}) if data_root is not None else validate(existing) if existing is not None else {'schemaVersion': 1, 'dataRoot': LEGACY}
    validate(requested)
    if existing is not None and validate(existing) != requested:
        raise Rejected('MANAGED_PATHS_MIGRATION_REQUIRED')
    root = requested['dataRoot']
    registered = read_owned(resources, owner=owner)
    if registered is not None:
        if not isinstance(registered, list): raise Rejected('MANAGED_PATHS_REGISTRY_INVALID')
        apps = [item for item in registered if isinstance(item, dict) and item.get('id') == 'whaledeck.apps']
        if len(apps) != 1 or apps[0].get('type') != 'ManagedDirectory' or apps[0].get('path') != root + '/apps':
            raise Rejected('MANAGED_PATHS_MIGRATION_REQUIRED')
    registered_files = read_owned(file_roots, owner=owner)
    if registered_files is not None:
        if not isinstance(registered_files, list): raise Rejected('MANAGED_PATHS_REGISTRY_INVALID')
        for item in registered_files:
            if isinstance(item, dict) and item.get('type') == 'FileRoot':
                path = item.get('path')
                if not isinstance(path, str) or not path.startswith(root + '/'):
                    raise Rejected('MANAGED_PATHS_MIGRATION_REQUIRED')
    repository_paths = read_owned(repositories, owner=owner)
    if repository_paths is not None:
        if not isinstance(repository_paths, dict): raise Rejected('MANAGED_PATHS_REGISTRY_INVALID')
        for key in ('sourceRepository', 'databaseRepository'):
            path = repository_paths.get(key)
            if not isinstance(path, str) or not path.startswith('/') or overlaps(root, path):
                raise Rejected('MANAGED_PATHS_REPOSITORY_OVERLAP')
    return requested


def install(profile, *, service_gid, configuration=CONFIGURATION, owner=0, **options):
    if os.geteuid() != owner or type(service_gid) is not int or not 0 < service_gid < 2 ** 31:
        raise Rejected('MANAGED_PATHS_INSTALL_IDENTITY_INVALID')
    profile = resolve(validate(profile)['dataRoot'], configuration=configuration, owner=owner, **options)
    parent = os.open(configuration.parent, DIRECTORY)
    temporary = '.managed-paths-' + os.urandom(12).hex()
    try:
        info = os.fstat(parent)
        if info.st_uid != owner or info.st_mode & 0o022: raise Rejected('MANAGED_PATHS_METADATA_UNSAFE')
        existing = read_owned(configuration, owner=owner)
        if existing is not None:
            if validate(existing) != profile: raise Rejected('MANAGED_PATHS_CHANGED')
            return False
        fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=parent)
        with os.fdopen(fd, 'wb') as stream:
            stream.write((json.dumps(profile, indent=2) + '\n').encode())
            stream.flush(); os.fchown(stream.fileno(), owner, service_gid); os.fchmod(stream.fileno(), 0o640); os.fsync(stream.fileno())
        try: os.link(temporary, configuration.name, src_dir_fd=parent, dst_dir_fd=parent, follow_symlinks=False)
        except FileExistsError: raise Rejected('MANAGED_PATHS_CHANGED') from None
        os.unlink(temporary, dir_fd=parent); temporary = None; os.fsync(parent)
        return True
    finally:
        if temporary is not None:
            try: os.unlink(temporary, dir_fd=parent)
            except FileNotFoundError: pass
        os.close(parent)


def resolve_install(data_root=None, *, runtime_env, configuration=CONFIGURATION,
                    resources=RESOURCES, file_roots=FILE_ROOTS,
                    repositories=REPOSITORIES, legacy_root=Path(LEGACY), owner=0):
    """Choose a portable default only before any existing instance is present.

    Runtime readers retain their legacy default. Existing or dangling metadata,
    a private runtime environment or an old data directory prevent fresh-host
    selection; normal resolve() then validates them without migrating data.
    """
    markers = (configuration, resources, file_roots, repositories, runtime_env, legacy_root)
    if data_root is None and not any(os.path.lexists(path) for path in markers):
        data_root = FRESH_DEFAULT
    return resolve(data_root, configuration=configuration, resources=resources,
                   file_roots=file_roots, repositories=repositories, owner=owner)


def runtime_root():
    # Production file helpers are root-only. Unprivileged source inspection
    # must not read a host's private service configuration at module import.
    return resolve()['dataRoot'] if os.geteuid() == 0 else LEGACY


def resource_entries(profile, template):
    root = validate(profile)['dataRoot']
    value = json.loads(json.dumps(template))
    apps = [item for item in value if isinstance(item, dict) and item.get('id') == 'whaledeck.apps']
    if len(apps) != 1 or apps[0].get('type') != 'ManagedDirectory': raise Rejected('MANAGED_PATHS_REGISTRY_INVALID')
    apps[0]['path'] = root + '/apps'
    return value


def agent_sandbox(profile):
    result = subprocess.run(['/usr/bin/python3', '-B', '-I', '/usr/local/libexec/whaledeck-database-paths.py', 'environment'],
                            capture_output=True, text=True, check=True, timeout=15)
    prefix = 'WHALEDECK_DATABASE_BACKUP_ROOT\t'
    lines = result.stdout.splitlines()
    if len(lines) != 1 or not lines[0].startswith(prefix): raise Rejected('MANAGED_PATHS_STORAGE_INVALID')
    root = lines[0][len(prefix):]
    if (len(root.encode()) > 2048 or not re.fullmatch(r'/(?:[A-Za-z0-9._-]+/)+[A-Za-z0-9._-]+', root)
            or any(part in ('.', '..') for part in root.split('/'))):
        raise Rejected('MANAGED_PATHS_STORAGE_INVALID')
    return ('[Service]\nReadWritePaths=\nReadWritePaths=/run/whaledeck /var/lib/whaledeck-agent ' + profile['dataRoot'] +
            '/apps ' + root + ' /etc/docker /var/lib/whaledeck-release-scan /var/lib/whaledeck-release-audits')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('operation', choices=('validate', 'install', 'resolve', 'install-environment', 'environment', 'registry', 'agent-sandbox'))
    parser.add_argument('--data-root')
    parser.add_argument('--runtime-env', type=Path)
    parser.add_argument('--template', type=Path)
    args = parser.parse_args()
    if args.operation in ('environment', 'registry', 'agent-sandbox') and args.data_root is not None:
        raise Rejected('MANAGED_PATHS_RUNTIME_OVERRIDE_FORBIDDEN')
    if args.operation == 'install-environment':
        if args.runtime_env is None or not args.runtime_env.is_absolute():
            raise Rejected('MANAGED_PATHS_RUNTIME_ENV_REQUIRED')
        profile = resolve_install(args.data_root, runtime_env=args.runtime_env)
    else:
        if args.runtime_env is not None: raise Rejected('MANAGED_PATHS_RUNTIME_OVERRIDE_FORBIDDEN')
        profile = resolve(args.data_root)
    if args.operation == 'install': install(profile, service_gid=grp.getgrnam('whaledeck').gr_gid)
    elif args.operation == 'registry':
        if args.template is None: raise Rejected('MANAGED_PATHS_TEMPLATE_REQUIRED')
        print(json.dumps(resource_entries(profile, json.loads(args.template.read_bytes(), object_pairs_hook=unique))))
    elif args.operation == 'agent-sandbox':
        print(agent_sandbox(profile))
    elif args.operation in ('resolve', 'install-environment', 'environment'):
        print('WHALEDECK_MANAGED_DATA_ROOT\t' + profile['dataRoot'])
    else: print(json.dumps(profile))


if __name__ == '__main__':
    try: main()
    except (ValueError, OSError, KeyError, TypeError, RecursionError, subprocess.SubprocessError):
        print('MANAGED_PATHS_REJECTED', file=sys.stderr)
        raise SystemExit(2) from None
