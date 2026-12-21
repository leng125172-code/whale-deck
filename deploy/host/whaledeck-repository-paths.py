#!/usr/bin/env python3
"""Root-owned repository registration, shared by installation and maintenance.

No request, shell environment or working-directory value can retarget an
installed instance. A different location needs an explicit migration.
"""
import argparse
import grp
import json
import os
from pathlib import Path
import pwd
import re
import stat
import sys

CONFIGURATION = Path('/etc/whaledeck/repositories.json')
REGISTRY = Path('/etc/whaledeck/resources.json')
FIELDS = {'schemaVersion', 'sourceRepository', 'databaseRepository'}
DIRECTORY = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC


class Rejected(ValueError):
    pass


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise Rejected('Duplicate repository metadata.')
        result[key] = value
    return result


def validate(profile):
    if not isinstance(profile, dict) or set(profile) != FIELDS or type(profile['schemaVersion']) is not int or profile['schemaVersion'] != 1:
        raise Rejected('Invalid repository registration.')
    for key, name in [('sourceRepository', 'whale-deck'), ('databaseRepository', 'database-platform')]:
        value = profile[key]
        if (not isinstance(value, str) or len(value.encode()) > 4096 or not re.fullmatch(r'/(?:[A-Za-z0-9._-]+/)*[A-Za-z0-9._-]+', value)
                or any(part in ('.', '..') for part in value.split('/')) or Path(value).name != name):
            raise Rejected('Repository paths must be normalized absolute paths with the expected names.')
        if Path(value).resolve(strict=False) != Path(value):
            raise Rejected('Repository paths must not use symbolic-link aliases.')
    if Path(profile['sourceRepository']).parent != Path(profile['databaseRepository']).parent:
        raise Rejected('Repository paths must share one installation directory.')
    return profile


def legacy():
    return {'schemaVersion': 1, 'sourceRepository': '/data/GitRepos/whale-deck',
            'databaseRepository': '/data/GitRepos/database-platform'}


def read_owned(path, *, owner=0, limit=131072):
    try:
        parent = os.open(path.parent, DIRECTORY)
    except FileNotFoundError:
        return None
    try:
        info = os.fstat(parent)
        if info.st_uid != owner or info.st_mode & 0o022:
            raise Rejected('Unsafe repository metadata directory.')
        try:
            fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=parent)
        except FileNotFoundError:
            return None
        try:
            info = os.fstat(fd)
            if (not stat.S_ISREG(info.st_mode) or info.st_uid != owner or info.st_nlink != 1
                    or stat.S_IMODE(info.st_mode) not in (0o600, 0o640, 0o644) or not 0 < info.st_size <= limit):
                raise Rejected('Unsafe repository metadata file.')
            raw = os.read(fd, limit + 1)
            after = os.fstat(fd)
            if len(raw) != info.st_size or (info.st_size, info.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
                raise Rejected('Repository metadata changed during inspection.')
            return json.loads(raw, object_pairs_hook=unique)
        finally:
            os.close(fd)
    finally:
        os.close(parent)


def load(configuration=CONFIGURATION, *, registry=REGISTRY, owner=0):
    # A lost custom registration must never select an unrelated legacy tree.
    return resolve(configuration=configuration, registry=registry, owner=owner)


def resolve(source=None, database=None, *, configuration=CONFIGURATION, registry=REGISTRY, owner=0):
    existing = read_owned(configuration, owner=owner, limit=16384)
    if (source is None) != (database is None):
        raise Rejected('Both repository paths are required.')
    requested = validate({'schemaVersion': 1, 'sourceRepository': source, 'databaseRepository': database}) if source is not None else validate(existing) if existing is not None else legacy()
    if existing is not None:
        if validate(existing) != requested:
            raise Rejected('An installed repository registration cannot be retargeted by installation parameters.')
        return requested
    resources = read_owned(registry, owner=owner)
    if resources is not None:
        if not isinstance(resources, list):
            raise Rejected('Invalid installed resource registry.')
        matches = [item for item in resources if isinstance(item, dict) and item.get('id') == 'database-platform.repository']
        if len(matches) != 1 or matches[0].get('type') != 'GitRepository' or matches[0].get('path') != requested['databaseRepository']:
            raise Rejected('Existing resource registration requires explicit repository migration.')
    return requested


def install(profile, *, configuration=CONFIGURATION, registry=REGISTRY, owner=0, service_gid):
    if os.geteuid() != owner:
        raise Rejected('Repository installation requires the approved owner.')
    validate(profile)
    profile = resolve(profile['sourceRepository'], profile['databaseRepository'], configuration=configuration, registry=registry, owner=owner)
    parent = os.open(configuration.parent, DIRECTORY)
    temporary = '.repositories-' + os.urandom(12).hex()
    try:
        info = os.fstat(parent)
        if info.st_uid != owner or info.st_mode & 0o022:
            raise Rejected('Unsafe repository metadata directory.')
        current = read_owned(configuration, owner=owner, limit=16384)
        if current is not None:
            if validate(current) != profile:
                raise Rejected('Repository registration changed during installation.')
            return False
        fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=parent)
        with os.fdopen(fd, 'wb') as stream:
            stream.write((json.dumps(profile, indent=2) + '\n').encode())
            os.fchown(stream.fileno(), owner, service_gid)
            os.fchmod(stream.fileno(), 0o640)
            stream.flush()
            os.fsync(stream.fileno())
        # First publisher wins. A competing different registration must not
        # replace the approved instance, even before the installer lock exists.
        try:
            os.link(temporary, configuration.name, src_dir_fd=parent, dst_dir_fd=parent, follow_symlinks=False)
        except FileExistsError:
            if load(configuration, registry=registry, owner=owner) != profile:
                raise Rejected('Repository registration changed during installation.')
        finally:
            os.unlink(temporary, dir_fd=parent)
            temporary = None
        os.fsync(parent)
        return True
    finally:
        if temporary is not None:
            try:
                os.unlink(temporary, dir_fd=parent)
            except FileNotFoundError:
                pass
        os.close(parent)


def resource_entries(profile, template):
    validate(profile)
    matches = [item for item in template if isinstance(item, dict) and item.get('id') == 'database-platform.repository']
    if len(matches) != 1 or matches[0].get('type') != 'GitRepository':
        raise Rejected('The repository resource template is invalid.')
    # Preserve every field/action/ID in the committed template; only this
    # registered path changes. Never interpolate request paths into a registry.
    value = json.loads(json.dumps(template))
    next(item for item in value if item['id'] == 'database-platform.repository')['path'] = profile['databaseRepository']
    return value


def preserve_app_actions(rendered, installed):
    if installed is None:
        return rendered

    def apps(rows):
        if not isinstance(rows, list):
            raise Rejected('Invalid application registry.')
        matches = [row for row in rows if isinstance(row, dict) and row.get('id') == 'whaledeck.apps']
        if len(matches) != 1:
            raise Rejected('Expected one application directory.')
        row = matches[0]
        actions = row.get('allowedActions')
        if (row.get('type') != 'ManagedDirectory' or row.get('protectionLevel') != 'Managed'
                or not isinstance(actions, list) or not actions or not all(isinstance(a, str) and a for a in actions)):
            raise Rejected('Invalid application permissions.')
        return row

    previous, current = apps(installed), apps(rendered)
    allowed = [action for action in current['allowedActions'] if action in previous['allowedActions']]
    # An empty action list would disable the Agent's allowlist check.
    if not allowed:
        raise Rejected('No supported application permissions remain.')
    current['allowedActions'] = allowed
    return rendered


def git_environment(profile, repository):
    validate(profile)
    if repository not in ('source', 'database'):
        raise Rejected('Unknown registered repository.')
    path = Path(profile['sourceRepository' if repository == 'source' else 'databaseRepository'])
    fd = os.open(path, DIRECTORY)
    try:
        info = os.fstat(fd)
        # A root-owned repository must not accept code/configuration from
        # another writable principal before running Git as its owner.
        if info.st_uid == 0 and info.st_mode & 0o022:
            raise Rejected('A root-owned repository must not be group/world writable.')
        account = pwd.getpwuid(info.st_uid)
        if (not isinstance(account.pw_name, str) or not 1 <= len(account.pw_name.encode()) <= 256
                or account.pw_name.startswith('-') or any(ord(c) < 32 or ord(c) == 127 for c in account.pw_name)
                or account.pw_uid != info.st_uid or not isinstance(account.pw_dir, str)
                or not account.pw_dir.startswith('/') or len(account.pw_dir.encode()) > 4096
                or any(ord(c) < 32 or ord(c) == 127 for c in account.pw_dir)):
            raise Rejected('The registered repository owner has no usable Unix identity.')
        current = path.stat(follow_symlinks=False)
        if (current.st_dev, current.st_ino, current.st_uid) != (info.st_dev, info.st_ino, info.st_uid):
            raise Rejected('Repository ownership changed during inspection.')
        return {'WHALEDECK_GIT_USER': account.pw_name, 'WHALEDECK_GIT_HOME': account.pw_dir,
                'WHALEDECK_GIT_UID': str(account.pw_uid), 'WHALEDECK_GIT_GID': str(account.pw_gid)}
    finally:
        os.close(fd)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('operation', choices=('environment', 'validate', 'install', 'registry', 'scan-sandbox', 'git-environment'))
    parser.add_argument('--source')
    parser.add_argument('--database')
    parser.add_argument('--template', type=Path)
    parser.add_argument('--repository', choices=('source', 'database'))
    args = parser.parse_args()
    if args.operation in ('environment', 'registry', 'scan-sandbox', 'git-environment') and (args.source is not None or args.database is not None):
        raise Rejected('Runtime repository selection uses only installed metadata.')
    profile = load() if args.operation in ('environment', 'registry', 'scan-sandbox', 'git-environment') else resolve(args.source, args.database)
    if args.operation == 'install':
        install(profile, service_gid=grp.getgrnam('whaledeck').gr_gid)
    elif args.operation == 'registry':
        if args.template is None:
            raise Rejected('A committed resource template is required.')
        rendered = resource_entries(profile, json.loads(args.template.read_text(), object_pairs_hook=unique))
        print(json.dumps(preserve_app_actions(rendered, read_owned(REGISTRY))))
    elif args.operation == 'scan-sandbox':
        print('[Service]\nInaccessiblePaths=-' + profile['sourceRepository'] + ' -' + profile['databaseRepository'])
    elif args.operation == 'git-environment':
        for key, value in git_environment(profile, args.repository).items():
            print(key + '\t' + value)
    elif args.operation == 'environment':
        print('WHALEDECK_SOURCE_REPOSITORY_PATH\t' + profile['sourceRepository'])
        print('WHALEDECK_DATABASE_REPOSITORY_PATH\t' + profile['databaseRepository'])


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        reason = str(error) if isinstance(error, Rejected) else type(error).__name__
        print('Repository registration failed: ' + reason, file=sys.stderr)
        raise SystemExit(2) from None
