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


def contract(raw, *, revision=None):
    if not 0 < len(raw) <= MAXIMUM: raise Rejected('LAYOUT_CONTRACT_INVALID')
    value = json.loads(raw, object_pairs_hook=unique)
    fields = {'schemaVersion', 'managedDataLayoutVersions'} | ({'sourceRevision'} if revision is not None else set())
    if (not isinstance(value, dict) or set(value) != fields or type(value['schemaVersion']) is not int
            or value['schemaVersion'] != 1 or revision is not None and value['sourceRevision'] != revision):
        raise Rejected('LAYOUT_CONTRACT_INVALID')
    versions = value['managedDataLayoutVersions']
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


def source_contract(repository, revision):
    repository = Path(repository)
    if (not REVISION.fullmatch(revision) or not repository.is_absolute()
            or repository.resolve(strict=True) != repository):
        raise Rejected('LAYOUT_SOURCE_INVALID')
    probe = git(repository, 'cat-file', '-t', revision)
    if probe.returncode or probe.stdout != b'commit\n': raise Rejected('LAYOUT_SOURCE_INVALID')
    row = git(repository, 'ls-tree', revision, '--', SOURCE_CONTRACT)
    if row.returncode: raise Rejected('LAYOUT_SOURCE_INVALID')
    if not row.stdout: return None
    if len(row.stdout) > 256: raise Rejected('LAYOUT_SOURCE_INVALID')
    match = re.fullmatch(rb'100644 blob ([a-f0-9]{40})\t' + SOURCE_CONTRACT.encode() + rb'\n', row.stdout)
    if match is None: raise Rejected('LAYOUT_SOURCE_INVALID')
    oid = match[1].decode()
    size = git(repository, 'cat-file', '-s', oid)
    if size.returncode or not re.fullmatch(rb'[0-9]{1,5}\n', size.stdout): raise Rejected('LAYOUT_SOURCE_INVALID')
    length = int(size.stdout)
    if not 0 < length <= MAXIMUM: raise Rejected('LAYOUT_CONTRACT_INVALID')
    blob = git(repository, 'cat-file', 'blob', oid)
    if blob.returncode or len(blob.stdout) != length: raise Rejected('LAYOUT_SOURCE_INVALID')
    return contract(blob.stdout)


def release_contract(root, revision):
    if not REVISION.fullmatch(revision): raise Rejected('LAYOUT_SOURCE_INVALID')
    root = Path(root)
    if not root.is_absolute() or root.resolve(strict=True) != root: raise Rejected('LAYOUT_SOURCE_INVALID')
    parent = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        try: child = os.open('capabilities', os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=parent)
        except FileNotFoundError: return None
        try:
            try: fd = os.open('managed-layout.json', os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=child)
            except FileNotFoundError: return None
            try:
                info = os.fstat(fd)
                if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_mode & 0o022
                        or not 0 < info.st_size <= MAXIMUM): raise Rejected('LAYOUT_CONTRACT_INVALID')
                raw = os.read(fd, MAXIMUM + 1)
                if len(raw) != info.st_size: raise Rejected('LAYOUT_CONTRACT_INVALID')
                return contract(raw, revision=revision)
            finally: os.close(fd)
        finally: os.close(child)
    finally: os.close(parent)


def require_compatible(profile, declaration):
    if declaration is None and profile['dataRoot'] == '/data/WhaleDeck': return
    if declaration is None or profile['schemaVersion'] not in declaration['managedDataLayoutVersions']:
        raise Rejected('LAYOUT_UNSUPPORTED')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('operation', choices=('source', 'release', 'emit-release'))
    parser.add_argument('--repository', type=Path)
    parser.add_argument('--release-root', type=Path)
    parser.add_argument('--revision', required=True)
    parser.add_argument('--data-root')
    args = parser.parse_args()
    if args.operation in ('source', 'emit-release'):
        if args.repository is None: raise Rejected('LAYOUT_SOURCE_INVALID')
        declaration = source_contract(args.repository, args.revision)
    else:
        if args.release_root is None: raise Rejected('LAYOUT_SOURCE_INVALID')
        declaration = release_contract(args.release_root, args.revision)
    if args.operation == 'emit-release':
        if declaration is None: raise Rejected('LAYOUT_CONTRACT_MISSING')
        print(json.dumps({**declaration, 'sourceRevision': args.revision}, sort_keys=True))
        return
    specification = importlib.util.spec_from_file_location('managed_paths', Path(__file__).with_name('whaledeck-managed-paths.py'))
    paths = importlib.util.module_from_spec(specification); specification.loader.exec_module(paths)
    profile = paths.resolve(args.data_root)
    require_compatible(profile, declaration)
    print(json.dumps({'compatible': True, 'managedDataLayoutVersion': profile['schemaVersion'],
                      'legacyLocation': profile['dataRoot'] == paths.LEGACY, 'declared': declaration is not None}))


if __name__ == '__main__':
    try: main()
    except (ValueError, OSError, TypeError, KeyError, subprocess.SubprocessError, RecursionError):
        print('LAYOUT_COMPATIBILITY_REJECTED', file=sys.stderr)
        raise SystemExit(2) from None
