#!/usr/bin/env python3
"""Readonly Root gate before mounting a registered development image."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import uuid

sys.dont_write_bytecode = True
LAYOUT = Path('/var/lib/whaledeck-development-disks/layout.json')


def load(name):
    path = Path(__file__).with_name('whaledeck-' + name + '.py')
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1
            or info.st_mode & 0o7022 or not 0 < info.st_size <= 256 * 1024): raise ValueError()
    spec = importlib.util.spec_from_file_location('development_boot_' + name, path)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module); return module


def check(driver, key, *, mounted_required=False):
    require = driver.registered().require
    require(key in ('runtime', 'archive'))
    with driver.absolute(LAYOUT.parent) as parent:
        driver.directory(parent, private=True)
        record = driver.read_json(parent, LAYOUT.name, 65536)
    require(set(record) == {'schemaVersion', 'phase', 'plan', 'planSha256', 'images'}
            and type(record['schemaVersion']) is int and record['schemaVersion'] == 2
            and record['phase'] in ('planned', 'ready') and isinstance(record['plan'], dict)
            and set(record['plan']) == {'runtime', 'archive'} and isinstance(record['images'], dict)
            and set(record['images']) == {'runtime', 'archive'}
            and hashlib.sha256(driver.canonical(record['plan'])).hexdigest() == record['planSha256'])
    spec, pending = record['plan'][key], record['images'][key]
    require(isinstance(spec, dict) and set(spec) == {'target', 'sizeBytes', 'original', 'image', 'filesystemUuid', 'registeredBacking'}
            and isinstance(pending, dict) and set(pending) == {'inode', 'uuid', 'phase', 'directoryInode'}
            and pending['phase'] in ('formatted', 'mounted')
            and type(pending['inode']) is int and pending['inode'] > 0
            and isinstance(pending['uuid'], str) and re.fullmatch(r'[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}', pending['uuid']))
    domain = 'runtime' if key == 'runtime' else 'backup'
    paths = driver.registered(); paths.validate(spec['registeredBacking'], domain=domain)
    directory, target = paths.locations(domain)
    require(spec['target'] == str(target) and spec['image'] == str(directory / (key + '.ext4')))
    backing = dict(spec['registeredBacking'], imageDirectoryInode=pending['directoryInode'])
    image = dict(path=spec['image'], device=spec['original']['device'], inode=pending['inode'],
                 sizeBytes=spec['sizeBytes'], filesystemUuid=spec['filesystemUuid'])
    driver.validate_image(image, backing=backing)
    with driver.absolute(directory) as parent:
        paths.attest(parent, backing, pinned=True)
        with driver.opened(parent, key + '.ext4', os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW) as fd:
            before = os.fstat(fd)
            require(stat.S_ISREG(before.st_mode) and before.st_uid == before.st_gid == 0 and before.st_nlink == 1
                    and stat.S_IMODE(before.st_mode) == 0o600 and before.st_ino == image['inode']
                    and before.st_size == image['sizeBytes'] and before.st_blocks * 512 >= before.st_size
                    and f'{os.major(before.st_dev)}:{os.minor(before.st_dev)}' == image['device']
                    and os.pread(fd, 2, 1024 + 56) == b'\x53\xef'
                    and str(uuid.UUID(bytes=os.pread(fd, 16, 1024 + 104))) == pending['uuid'])
            live = os.stat(key + '.ext4', dir_fd=parent, follow_symlinks=False)
            require(os.path.samestat(before, live) and live.st_size == before.st_size)
            paths.attest(parent, backing, pinned=True)
    # Refuse before systemd can create a lost mountpoint. If this is a replay
    # of an already mounted unit, prove its exact loop image instead.
    with driver.absolute(target) as descriptor:
        driver.directory(descriptor, private=True)
        if mounted_required: require(target.is_mount())
        if target.is_mount():
            _, _, dev, source, mount = driver.mount_entry(descriptor)
            require(source == '/' and mount == str(target))
            require([v for v in driver.device_records(dev) if v.startswith('E:ID_FS_UUID=')] == ['E:ID_FS_UUID=' + pending['uuid']])
            driver.require_registered_image(dev, image, backing)
        else:
            paths.s.attest(domain, descriptor, root=str(target), inode=spec['original']['inode'], read_only=True)


if __name__ == '__main__':
    try:
        if os.geteuid() != 0 or tuple(sys.argv[1:]) not in (
                ('runtime',), ('archive',), ('runtime', '--mounted'), ('archive', '--mounted')):
            raise ValueError()
        mounted = len(sys.argv) == 3
        if mounted:
            # Bounded read-only readiness barrier for this just-created loop
            # mount. The real identity checks below still run after settling.
            subprocess.run(['/usr/bin/udevadm', 'settle', '--timeout=10'], check=True,
                           timeout=12, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        files, storage = load('files'), load('development-storage')
        check(storage.WorkspaceStorage(files), sys.argv[1], mounted_required=mounted)
        print(json.dumps(dict(storage='verified', mounted=mounted)))
    except Exception:
        print(json.dumps(dict(storage='failed', code='WORKSPACE_STORAGE_REGISTERED_BACKING_MISMATCH')), file=sys.stderr)
        raise SystemExit(2) from None
