#!/usr/bin/env python3
"""Upgrade only unmodified v1 defaults; preserve custom root policy."""
import json
import contextlib
import grp
import importlib.util
import os
from pathlib import Path
import stat
import uuid

DIRECTORY = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
DEFAULT_ROOTS = {f'whaledeck.files.{key}': f'/data/WhaleDeck/{name}'
                 for key, name in [('shared', 'files'), ('apps', 'apps'), ('sites', 'sites'), ('workspaces', 'workspaces')]}


def open_directory(path):
    """Walk the approved absolute path without following any ancestor alias."""
    path = Path(path)
    if not path.is_absolute() or '..' in path.parts:
        raise ValueError('FILES_ROOT_PATH_INVALID')
    descriptor = os.open('/', DIRECTORY)
    try:
        for part in path.parts[1:]:
            child = os.open(part, DIRECTORY, dir_fd=descriptor)
            os.close(descriptor)
            descriptor = child
        return descriptor
    except BaseException:
        os.close(descriptor)
        raise


def identity(info):
    return (info.st_dev, info.st_ino, info.st_uid, info.st_gid, info.st_mode, info.st_ctime_ns)


def initialize(path, folder, service_gid, *, data_root=None):
    """Only a fresh registry adopts current directory ownership; never migrate data.

    file-roots.json remains the historical policy baseline for known upgrades.
    Fresh installation renders its identities from pinned actual directories.
    Existing registries retain the original upgrade/custom-preservation rules.
    """
    try:
        os.stat(path, follow_symlinks=False)
    except FileNotFoundError:
        pass
    else:
        return upgrade_defaults(path, folder)
    if type(service_gid) is not int or not 0 < service_gid < 2 ** 31:
        raise ValueError('FILES_REGISTRY_GROUP_INVALID')
    desired = json.loads((folder / 'file-roots.json').read_text(), object_pairs_hook=unique)
    approved_roots = DEFAULT_ROOTS
    if data_root is not None:
        approved_roots = {key: data_root + '/' + Path(value).name for key, value in DEFAULT_ROOTS.items()}
        if {item['id']: item['path'] for item in desired} != DEFAULT_ROOTS:
            raise ValueError('FILES_ROOT_DEFAULTS_INVALID')
        for item in desired: item['path'] = approved_roots[item['id']]
    if (not isinstance(desired, list) or len(desired) != len(DEFAULT_ROOTS)
            or {item['id']: item['path'] for item in desired} != approved_roots):
        raise ValueError('FILES_ROOT_DEFAULTS_INVALID')
    descriptors = []
    captured = []
    parent = None
    temporary = '.' + path.name + '-' + uuid.uuid4().hex
    try:
        for item in desired:
            descriptor = open_directory(item['path'])
            descriptors.append((item['path'], descriptor))
            info = os.fstat(descriptor)
            if (info.st_mode & 0o002 or any(not 0 <= value < 2 ** 31 for value in (info.st_uid, info.st_gid))):
                raise ValueError('FILES_ROOT_OWNER_UNSAFE')
            item.update(ownerUid=info.st_uid, ownerGid=info.st_gid)
            captured.append(identity(info))
        parent = open_directory(path.parent)
        info = os.fstat(parent)
        if info.st_uid != 0 or info.st_mode & 0o022:
            raise ValueError('FILES_REGISTRY_DIRECTORY_UNSAFE')
        descriptor = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=parent)
        with os.fdopen(descriptor, 'wb') as stream:
            stream.write(json.dumps(desired, ensure_ascii=False, indent=2).encode() + b'\n')
            stream.flush()
            os.fchown(stream.fileno(), 0, service_gid)
            os.fchmod(stream.fileno(), 0o640)
            os.fsync(stream.fileno())
        for (root, fd), expected in zip(descriptors, captured):
            current = open_directory(root)
            try:
                if identity(os.fstat(fd)) != expected or identity(os.fstat(current)) != expected:
                    raise ValueError('FILES_ROOT_CHANGED')
            finally:
                os.close(current)
        # No replace: a competing installer or existing custom registry wins.
        try:
            os.link(temporary, path.name, src_dir_fd=parent, dst_dir_fd=parent, follow_symlinks=False)
        except FileExistsError:
            raise ValueError('FILES_REGISTRY_CHANGED') from None
        os.unlink(temporary, dir_fd=parent)
        os.fsync(parent)
        return 'initialized-directory-owners'
    finally:
        if parent is not None:
            with contextlib.suppress(FileNotFoundError):
                os.unlink(temporary, dir_fd=parent)
            os.close(parent)
        for _, descriptor in descriptors:
            os.close(descriptor)


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result: raise ValueError('FILES_REGISTRY_INVALID')
        result[key] = value
    return result


def read(path):
    descriptor = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    try:
        info = os.fstat(descriptor)
        if not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1 or stat.S_IMODE(info.st_mode) not in (0o600, 0o640, 0o644) or info.st_size > 65536:
            raise ValueError('FILES_REGISTRY_UNSAFE')
        payload = os.read(descriptor, 65537)
        return payload, json.loads(payload, object_pairs_hook=unique), info
    finally: os.close(descriptor)


def upgrade(path, baseline, desired, backup_suffix='.pre-mutations.json'):
    if backup_suffix not in ('.pre-mutations.json', '.pre-archives.json', '.pre-tree-copy.json', '.pre-tree-move.json', '.pre-tree-pack.json', '.pre-tree-unpack.json', '.pre-tree-trash.json', '.pre-tree-restore.json', '.pre-tree-overwrite-restore.json', '.pre-tree-purge.json'): raise ValueError('FILES_REGISTRY_BACKUP_INVALID')
    payload, current, info = read(path)
    if current == desired: return 'unchanged'
    if current != baseline: return 'custom-preserved'
    parent = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    temporary = '.' + path.name + '-' + uuid.uuid4().hex
    backup = path.name + backup_suffix
    try:
        try:
            descriptor = os.open(backup, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=parent)
            with os.fdopen(descriptor, 'wb') as stream:
                stream.write(payload); stream.flush(); os.fchown(stream.fileno(), 0, info.st_gid); os.fsync(stream.fileno())
            os.fsync(parent)
        except FileExistsError:
            if read(path.parent / backup)[1] != baseline: raise ValueError('FILES_REGISTRY_BACKUP_CONFLICT')
        descriptor = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=parent)
        with os.fdopen(descriptor, 'wb') as stream:
            stream.write(json.dumps(desired, ensure_ascii=False, indent=2).encode() + b'\n'); stream.flush()
            os.fchown(stream.fileno(), 0, info.st_gid); os.fchmod(stream.fileno(), stat.S_IMODE(info.st_mode)); os.fsync(stream.fileno())
        latest = os.stat(path, follow_symlinks=False)
        if (latest.st_dev, latest.st_ino, latest.st_mtime_ns, latest.st_ctime_ns, latest.st_size) != (info.st_dev, info.st_ino, info.st_mtime_ns, info.st_ctime_ns, info.st_size):
            raise ValueError('FILES_REGISTRY_CHANGED')
        os.replace(temporary, path.name, src_dir_fd=parent, dst_dir_fd=parent); os.fsync(parent)
        return 'upgraded-defaults'
    finally:
        try: os.unlink(temporary, dir_fd=parent)
        except FileNotFoundError: pass
        os.close(parent)


def upgrade_defaults(path, folder):
    baseline = json.loads((folder / 'file-roots.v1.json').read_text(), object_pairs_hook=unique)
    desired = json.loads((folder / 'file-roots.json').read_text(), object_pairs_hook=unique)
    previous = json.loads((folder / 'file-roots.v1.25.json').read_text(), object_pairs_hook=unique)
    archives = json.loads((folder / 'file-roots.v1.26.json').read_text(), object_pairs_hook=unique)
    copies = json.loads((folder / 'file-roots.v1.27.json').read_text(), object_pairs_hook=unique)
    moves = json.loads((folder / 'file-roots.v1.29.json').read_text(), object_pairs_hook=unique)
    packing = json.loads((folder / 'file-roots.v1.30.json').read_text(), object_pairs_hook=unique)
    current = read(path)[1]
    unpacking = json.loads((folder / 'file-roots.v1.31.json').read_text(), object_pairs_hook=unique)
    recycling = json.loads((folder / 'file-roots.v1.32.json').read_text(), object_pairs_hook=unique)
    restoring = json.loads((folder / 'file-roots.v1.33.json').read_text(), object_pairs_hook=unique)
    overwriting = json.loads((folder / 'file-roots.v1.35.json').read_text(), object_pairs_hook=unique)
    if current == overwriting: return upgrade(path, overwriting, desired, '.pre-tree-purge.json')
    if current == restoring: return upgrade(path, restoring, desired, '.pre-tree-overwrite-restore.json')
    if current == recycling: return upgrade(path, recycling, desired, '.pre-tree-restore.json')
    if current == unpacking: return upgrade(path, unpacking, desired, '.pre-tree-trash.json')
    if current == packing: return upgrade(path, packing, desired, '.pre-tree-unpack.json')
    if current == moves: return upgrade(path, moves, desired, '.pre-tree-pack.json')
    if current == copies: return upgrade(path, copies, desired, '.pre-tree-move.json')
    if current == archives: return upgrade(path, archives, desired, '.pre-tree-copy.json')
    if current == previous: return upgrade(path, previous, desired, '.pre-archives.json')
    return upgrade(path, baseline, desired)


if __name__ == '__main__':
    try:
        if os.geteuid() != 0: raise ValueError('FILES_ROOT_REQUIRED')
        folder = Path(__file__).resolve().parent
        path = Path('/etc/whaledeck/file-roots.json')
        specification = importlib.util.spec_from_file_location('managed_paths', folder / 'whaledeck-managed-paths.py')
        paths = importlib.util.module_from_spec(specification); specification.loader.exec_module(paths)
        result = initialize(path, folder, grp.getgrnam('whaledeck').gr_gid, data_root=paths.resolve()['dataRoot'])
        print(json.dumps({'fileRootsUpgrade': result}))
    except Exception:
        print(json.dumps({'fileRootsUpgrade': 'rejected'}))
        raise SystemExit(1) from None
