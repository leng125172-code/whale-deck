#!/usr/bin/python3 -I
"""Root-confirmed local maintenance; execute only as the installed Agent identity."""
import argparse
import fcntl
import grp
import json
import os
from pathlib import Path
import pwd
import re
import stat
import sys

AGENT = Path('/opt/whaledeck-agent/WhaleDeck.Agent')
LIMIT = 8192
OPEN = os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC | os.O_NONBLOCK


class Rejected(ValueError):
    pass


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result: raise Rejected('SITE_MAINTENANCE_PLAN_INVALID')
        result[key] = value
    return result


def directory(path):
    if not path.is_absolute() or str(path) != os.path.normpath(str(path)):
        raise Rejected('SITE_MAINTENANCE_PATH_UNSAFE')
    fd = os.open('/', OPEN | os.O_DIRECTORY)
    try:
        for part in path.parts[1:]:
            child = os.open(part, OPEN | os.O_DIRECTORY, dir_fd=fd)
            os.close(fd); fd = child
            info = os.fstat(fd)
            if info.st_uid != 0 or info.st_mode & 0o022:
                raise Rejected('SITE_MAINTENANCE_PATH_UNSAFE')
        return fd
    except BaseException:
        os.close(fd); raise


def read_plan(path):
    # Open relative to a pinned, non-aliased parent, without chmod or adoption.
    parent = directory(path.parent)
    try: fd = os.open(path.name, OPEN, dir_fd=parent)
    finally: os.close(parent)
    try:
        before = os.fstat(fd)
        if not stat.S_ISREG(before.st_mode) or before.st_uid != 0 or before.st_nlink != 1 or stat.S_IMODE(before.st_mode) not in (0o600, 0o640) or not 0 < before.st_size <= LIMIT:
            raise Rejected('SITE_MAINTENANCE_PLAN_UNSAFE')
        raw = os.read(fd, LIMIT + 1); after = os.fstat(fd)
        identity = lambda value: (value.st_dev, value.st_ino, value.st_mode, value.st_uid, value.st_gid, value.st_nlink, value.st_size, value.st_mtime_ns, value.st_ctime_ns)
        if len(raw) != before.st_size or identity(before) != identity(after):
            raise Rejected('SITE_MAINTENANCE_PLAN_CHANGED')
        return raw
    finally: os.close(fd)


def validate(raw, confirmation):
    value = json.loads(raw, object_pairs_hook=unique)
    fields = {'SchemaVersion', 'RegistrationSha256', 'ResourceRegistrySha256', 'Plan', 'ConfirmationSha256'}
    plan_fields = {'OperationId', 'ContainerId', 'NetworkId', 'TopologySha256', 'PlanSha256'}
    if type(value) is not dict or set(value) != fields or type(value['SchemaVersion']) is not int or value['SchemaVersion'] != 1 or type(value['Plan']) is not dict or set(value['Plan']) != plan_fields:
        raise Rejected('SITE_MAINTENANCE_PLAN_INVALID')
    for digest in [value[key] for key in ('RegistrationSha256', 'ResourceRegistrySha256', 'ConfirmationSha256')] + [value['Plan'][key] for key in ('ContainerId', 'NetworkId', 'TopologySha256', 'PlanSha256')]:
        if type(digest) is not str or not re.fullmatch('[a-f0-9]{64}', digest):
            raise Rejected('SITE_MAINTENANCE_PLAN_INVALID')
    if type(value['Plan']['OperationId']) is not str or not re.fullmatch('[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}', value['Plan']['OperationId']) or set(value['Plan']['OperationId'].replace('-', '')) == {'0'}:
        raise Rejected('SITE_MAINTENANCE_PLAN_INVALID')
    if confirmation is not None and confirmation != value['ConfirmationSha256']:
        raise Rejected('SITE_MAINTENANCE_CONFIRMATION_CHANGED')
    # The Agent additionally recomputes this digest over the entire typed plan.
    return value


def require_agent():
    parent = directory(AGENT.parent)
    try: info = os.stat(AGENT.name, dir_fd=parent, follow_symlinks=False)
    finally: os.close(parent)
    if not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1 or info.st_mode & 0o6022 or not info.st_mode & 0o100:
        raise Rejected('SITE_MAINTENANCE_AGENT_UNSAFE')
    account = pwd.getpwnam('whaledeck-agent'); group = grp.getgrnam('whaledeck')
    if account.pw_uid <= 0 or group.gr_gid <= 0 or account.pw_gid != group.gr_gid:
        raise Rejected('SITE_MAINTENANCE_IDENTITY_UNSAFE')
    return account, group


def main(argv=None):
    if os.geteuid() != 0: raise Rejected('SITE_MAINTENANCE_ROOT_REQUIRED')
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('plan', 'resume', 'observe', 'complete'))
    parser.add_argument('--plan', type=Path)
    parser.add_argument('--confirm')
    args = parser.parse_args(argv)
    if args.action == 'plan':
        if args.plan is not None or args.confirm is not None: parser.error('plan accepts no input or confirmation')
        raw = b''
    else:
        if args.plan is None or (args.action == 'observe' and args.confirm is not None) or (args.action != 'observe' and args.confirm is None):
            parser.error('observe requires --plan; resume and complete require --plan and --confirm')
        raw = read_plan(args.plan); validate(raw, args.confirm)
    account, group = require_agent()
    # Freeze already-validated bytes before dropping identity; no temporary file
    # and no reopening a caller path as the Agent. The child cannot modify input.
    fd = os.memfd_create('whaledeck-site-maintenance-plan', os.MFD_ALLOW_SEALING | os.MFD_CLOEXEC)
    try:
        with os.fdopen(os.dup(fd), 'wb') as stream: stream.write(raw)
        os.lseek(fd, 0, os.SEEK_SET)
        fcntl.fcntl(fd, fcntl.F_ADD_SEALS, fcntl.F_SEAL_WRITE | fcntl.F_SEAL_SHRINK | fcntl.F_SEAL_GROW | fcntl.F_SEAL_SEAL)
        os.dup2(fd, 0)
    finally: os.close(fd)
    command = [str(AGENT), '--site-runtime-maintenance', args.action]
    if args.confirm is not None: command.append(args.confirm)
    environment = {'PATH': '/usr/sbin:/usr/bin:/sbin:/bin', 'HOME': account.pw_dir, 'LANG': 'C.UTF-8',
                   'DOTNET_EnableDiagnostics': '0', 'DOTNET_ROOT': str(AGENT.parent)}
    os.chdir(AGENT.parent)
    os.initgroups(account.pw_name, group.gr_gid); os.setgid(group.gr_gid); os.setuid(account.pw_uid)
    os.execve(AGENT, command, environment)


if __name__ == '__main__':
    try: main()
    except (OSError, ValueError, KeyError, RecursionError) as error:
        code = str(error)
        if not re.fullmatch('[A-Z_]{1,100}', code): code = 'SITE_MAINTENANCE_REJECTED'
        print(json.dumps({'Succeeded': False, 'Code': code}), flush=True)
        sys.exit(1)
