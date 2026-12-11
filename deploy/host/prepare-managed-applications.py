#!/usr/bin/env python3
"""Prepare the reserved application root without granting parent read/write."""
import grp
import importlib.util
import json
import os
from pathlib import Path
import pwd
import stat
import subprocess


DIRECTORY = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
ACL_ATTRIBUTES = {'system.posix_acl_access', 'system.posix_acl_default'}


def clear_new_directory_acl(fd):
    # A newly created reserved directory must not inherit unrelated data-share
    # principals. Existing directory ACLs are never removed here.
    for name in ACL_ATTRIBUTES.intersection(os.listxattr(fd)):
        os.removexattr(fd, name)


def prepare(data_fd, agent_uid, service_gid, *, expected_owner=0, already_traversable=False, parent_name='WhaleDeck'):
    """Use the caller's held data mount; never follow the managed directories."""
    created = False
    try:
        os.mkdir(parent_name, 0o710, dir_fd=data_fd)
        created = True
    except FileExistsError:
        pass
    parent_fd = os.open(parent_name, DIRECTORY, dir_fd=data_fd)
    apps_fd = None
    try:
        current = os.fstat(parent_fd)
        repair = False
        if not created and not already_traversable:
            # Migrate only the known installer-created, inaccessible parent.
            # Preserve custom owners, modes and ACLs for explicit operator review.
            if (current.st_uid != expected_owner or current.st_gid not in (0, service_gid)
                    or stat.S_IMODE(current.st_mode) != 0o700
                    or ACL_ATTRIBUTES.intersection(os.listxattr(parent_fd))):
                raise ValueError('The existing managed parent requires an explicit access review.')
            repair = True
        try:
            apps_fd = os.open('apps', DIRECTORY, dir_fd=parent_fd)
        except FileNotFoundError:
            pass
        # Reject an existing linked/non-directory apps root before changing
        # the parent. Only the service group gains search permission.
        if created or repair:
            if created:
                clear_new_directory_acl(parent_fd)
            os.fchown(parent_fd, expected_owner, service_gid)
            os.fchmod(parent_fd, 0o710)
        if apps_fd is None:
            os.mkdir('apps', 0o750, dir_fd=parent_fd)
            apps_fd = os.open('apps', DIRECTORY, dir_fd=parent_fd)
            clear_new_directory_acl(apps_fd)
        # Match the existing installer policy for this single directory only.
        os.fchown(apps_fd, agent_uid, service_gid)
        os.fchmod(apps_fd, 0o750)
        observed = os.stat(parent_name, dir_fd=data_fd, follow_symlinks=False)
        if (observed.st_dev, observed.st_ino) != (current.st_dev, current.st_ino):
            raise ValueError('The managed parent changed during preparation.')
        observed_apps = os.stat('apps', dir_fd=parent_fd, follow_symlinks=False)
        pinned_apps = os.fstat(apps_fd)
        if (observed_apps.st_dev, observed_apps.st_ino) != (pinned_apps.st_dev, pinned_apps.st_ino):
            raise ValueError('The application root changed during preparation.')
        return {'createdParent': created, 'repairedLegacyParent': repair,
                'parentMode': f'{stat.S_IMODE(os.fstat(parent_fd).st_mode):04o}',
                'appsMode': f'{stat.S_IMODE(pinned_apps.st_mode):04o}',
                'appsOwner': pinned_apps.st_uid, 'serviceGroup': service_gid}
    finally:
        if apps_fd is not None:
            os.close(apps_fd)
        os.close(parent_fd)


def traversable(path):
    result = subprocess.run(['runuser', '--user', 'whaledeck-agent', '--', 'test', '-x', str(path)],
                            capture_output=True, timeout=20, cwd='/')
    if result.returncode not in (0, 1):
        raise ValueError('The application service access check could not run.')
    return result.returncode == 0


def open_or_create_ancestor(parent, name):
    created = False
    try:
        os.mkdir(name, 0o755, dir_fd=parent)
        created = True
    except FileExistsError: pass
    child = os.open(name, DIRECTORY, dir_fd=parent)
    try:
        if created:
            clear_new_directory_acl(child)
            os.fchmod(child, 0o755)
        return child
    except BaseException:
        os.close(child)
        raise


def prepare_ancestors(path):
    descriptor = os.open('/', DIRECTORY)
    try:
        for part in path.parts[1:]:
            info = os.fstat(descriptor)
            if info.st_mode & 0o002:
                raise ValueError('The managed data ancestor is writable by unrelated users.')
            child = open_or_create_ancestor(descriptor, part)
            os.close(descriptor); descriptor = child
        return descriptor
    except BaseException:
        os.close(descriptor)
        raise


def main():
    if os.geteuid() != 0:
        raise SystemExit('Managed application storage preparation requires root.')
    account = pwd.getpwnam('whaledeck-agent')
    group = grp.getgrnam('whaledeck').gr_gid
    if not account.pw_uid or not group or group not in os.getgrouplist(account.pw_name, account.pw_gid):
        raise ValueError('The application service identity is not configured.')
    specification = importlib.util.spec_from_file_location('managed_paths', Path(__file__).with_name('whaledeck-managed-paths.py'))
    paths = importlib.util.module_from_spec(specification); specification.loader.exec_module(paths)
    root = Path(paths.resolve()['dataRoot'])
    data = root.parent
    data_fd = prepare_ancestors(data)
    try:
        held = os.fstat(data_fd)
        if str(root) == paths.LEGACY and held.st_dev == os.stat('/').st_dev:
            raise ValueError('The application data mount is missing; no fallback directories were created.')
        result = prepare(data_fd, account.pw_uid, group,
                         already_traversable=traversable(root), parent_name=root.name)
        observed = os.stat(data, follow_symlinks=False)
        if (observed.st_dev, observed.st_ino) != (held.st_dev, held.st_ino):
            raise ValueError('The application data mount changed during preparation.')
        for path in [root, root / 'apps']:
            if not traversable(path):
                raise ValueError('The application service cannot traverse its registered root.')
        print(json.dumps({'managedApplicationsRootPrepared': True, **result}, separators=(',', ':')))
    finally:
        os.close(data_fd)


if __name__ == '__main__':
    main()
