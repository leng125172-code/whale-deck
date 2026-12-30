#!/usr/bin/env python3
"""Read-only storage preflight shared by source, online and offline installers.

The bundled database reader is copied verbatim from a pinned immutable commit.
Only its planning API is used here; no checkout, credential, namespace, mount,
service or registration is created. Runtime consumers keep their fixed readers.
"""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import stat
import sys

sys.dont_write_bytecode = True
BOOT_HELPER = Path('/usr/local/libexec/database-platform-storage-layout.py')
FRESH_RUNTIME = '/var/lib/whaledeck-storage/runtime'
FRESH_BACKUP = '/var/lib/whaledeck-storage/persistent'
GIB = 1024**3


class Rejected(ValueError):
    pass


def require(value, code='INSTALL_STORAGE_REJECTED'):
    if not value: raise Rejected(code)


def reader():
    root = Path(__file__).parent
    metadata = json.loads((root / 'database-storage-reader.json').read_bytes())
    require(isinstance(metadata, dict) and set(metadata) == {'schemaVersion', 'repository', 'revision', 'path', 'sha256'}
            and type(metadata['schemaVersion']) is int and metadata['schemaVersion'] == 1
            and metadata['repository'] == 'https://github.com/leng125172-code/database-platform'
            and metadata['path'] == 'bootstrap/storage-layout.py'
            and isinstance(metadata['revision'], str) and re.fullmatch(r'[a-f0-9]{40}', metadata['revision'])
            and isinstance(metadata['sha256'], str) and re.fullmatch(r'[a-f0-9]{64}', metadata['sha256']),
            'INSTALL_STORAGE_READER_INVALID')
    path = root / 'database-storage-reader.py'
    with path.open('rb') as stream: raw = stream.read(131073)
    require(0 < len(raw) <= 131072 and hashlib.sha256(raw).hexdigest() == metadata['sha256'],
            'INSTALL_STORAGE_READER_INVALID')
    spec = importlib.util.spec_from_loader('installer_database_storage', loader=None, origin=str(path))
    module = importlib.util.module_from_spec(spec); module.__file__ = str(path)
    exec(compile(raw, str(path), 'exec'), module.__dict__)
    return module


RESERVES = {'runtime': 64 * GIB, 'backup': 8 * GIB}
USAGE_LIMIT = 85


class CapacityRejected(Rejected):
    def __init__(self, group):
        super().__init__(group['issues'][0])
        self.group = group


def measure_capacity(db, value):
    groups = {}
    for kind, reserve in RESERVES.items():
        existing = Path(value[kind + 'Root'])
        while True:
            try:
                fd = db.absolute_directory(str(existing))
                break
            except FileNotFoundError:
                require(value['namespaceInodes'][kind] is None, 'INSTALL_STORAGE_NAMESPACE_MISSING')
                require(existing != existing.parent)
                existing = existing.parent
        try:
            info = os.fstat(fd)
            space = os.fstatvfs(fd)
            require(stat.S_ISDIR(info.st_mode) and space.f_frsize > 0 and
                    0 <= space.f_bavail <= space.f_bfree <= space.f_blocks, 'INSTALL_STORAGE_CAPACITY_INVALID')
            used = space.f_blocks - space.f_bfree
            denominator = used + space.f_bavail
            percent = (used * 100 + denominator - 1) // denominator if denominator else 100
            free = space.f_bavail * space.f_frsize
            group = groups.setdefault(info.st_dev, dict(availableBytes=free, requiredReserveBytes=0,
                usagePercent=0, readOnly=False, domains=[], issues=[]))
            group['availableBytes'] = min(group['availableBytes'], free)
            group['usagePercent'] = max(group['usagePercent'], percent)
            group['readOnly'] |= bool(space.f_flag & os.ST_RDONLY)
            group['requiredReserveBytes'] += reserve
            group['domains'].append(kind)
        finally:
            os.close(fd)
    for group in groups.values():
        if group['readOnly']:
            group['issues'].append('INSTALL_STORAGE_READONLY')
        if group['usagePercent'] >= USAGE_LIMIT:
            group['issues'].append('INSTALL_STORAGE_USAGE_LIMIT')
        if group['availableBytes'] < group['requiredReserveBytes']:
            group['issues'].append('INSTALL_STORAGE_RESERVE_INSUFFICIENT')
    return list(groups.values())


def default_capacity(db):
    # No settings or instance registration. Only the default directory ancestors.
    result = dict(usageLimitExclusive=USAGE_LIMIT, status='unknown', filesystems=[])
    try:
        groups = measure_capacity(db, dict(runtimeRoot=FRESH_RUNTIME, backupRoot=FRESH_BACKUP,
                                          namespaceInodes=dict.fromkeys(RESERVES)))
    except (OSError, ValueError):
        return result
    result.update(status='insufficient' if any(g['issues'] for g in groups) else 'fits', filesystems=groups)
    return result


def capacity(db, value):
    groups = measure_capacity(db, value)
    for group in groups:
        if group['issues']:
            raise CapacityRejected(group)
    return [{key: group[key] for key in ('availableBytes', 'requiredReserveBytes', 'domains')} for group in groups]


def check_overlap(db, chosen, repository, source, managed):
    # Validate cross-component namespaces before accepting a filesystem plan.
    protected = [source, str(repository), managed, '/var/lib/whaledeck-agent', '/var/lib/whaledeck-files',
                 '/var/lib/whaledeck-development', '/var/lib/whaledeck-development-disks',
                 '/var/lib/whaledeck-development-images', '/var/lib/whaledeck-install']
    for path in protected: db.path(path)
    require(all(not db.overlaps(chosen[kind + 'Root'], path) for kind in ('runtime', 'backup') for path in protected),
            'INSTALL_STORAGE_NAMESPACE_OVERLAP')


def check_storage(options):
    # Do not parse installation flags, read private registration, or echo rejected arguments.
    names = {'--runtime-root': 'runtimeRoot', '--backup-root': 'backupRoot', '--storage-mode': 'mode'}
    selected = dict(runtimeRoot=FRESH_RUNTIME, backupRoot=FRESH_BACKUP, mode='local-retention')
    if len(options) % 2 or len(options) > 2 * len(names):
        raise Rejected('INSTALL_STORAGE_OPTIONS_INVALID')
    for flag, value in zip(options[::2], options[1::2]):
        field = names.pop(flag, None)
        require(field and value and not value.startswith('-'), 'INSTALL_STORAGE_OPTIONS_INVALID')
        selected[field] = value
    db = reader()
    require(selected['mode'] in db.MODES, 'INSTALL_STORAGE_OPTIONS_INVALID')
    db.roots(selected, '/data/GitRepos/database-platform')
    check_overlap(db, selected, '/data/GitRepos/database-platform', '/data/GitRepos/whale-deck',
                  '/var/lib/whaledeck-data')
    groups = measure_capacity(db, dict(selected, namespaceInodes=dict.fromkeys(RESERVES)))
    issues = []
    if selected['mode'] == 'separate-filesystems' and len(groups) == 1:
        issues.append('DB_STORAGE_SEPARATE_FILESYSTEMS_REQUIRED')
    fits = not issues and not any(group['issues'] for group in groups)
    return dict(scope='fresh-storage-capacity', mode=selected['mode'], usageLimitExclusive=USAGE_LIMIT,
                status='fits' if fits else 'insufficient', issues=issues, filesystems=groups)


def plan(repository, source, managed, runtime=None, backup=None, mode=None, *, initialize_existing=False):
    db = reader(); repository = Path(repository)
    pinned = db.profile()
    require(pinned is not None or not os.path.lexists(BOOT_HELPER), 'INSTALL_STORAGE_CONFIGURATION_MISSING')
    existing = db.environment(repository)
    owners = {0, repository.stat().st_uid} if repository.exists() else {0}
    # generate-env.sh publishes immutable image references at0644; the secret
    # .env remains0600. Retain owner/link/nonwrite guards for both file kinds.
    images = db.read_file(repository / '.images.env', owners, public=True)
    require((existing is None) == (images is None), 'INSTALL_STORAGE_PRIVATE_PAIR_INCOMPLETE')
    if pinned is None and existing is None:
        runtime = FRESH_RUNTIME if runtime is None else runtime
        backup = FRESH_BACKUP if backup is None else backup
        mode = 'local-retention' if mode is None else mode
    chosen, _ = db.selection(repository, runtime, backup, mode, allow_missing_repository=True)
    check_overlap(db, chosen, repository, source, managed)
    selected = db.plan(repository, runtime, backup, mode, initialize_existing=initialize_existing)
    require(all(selected[k] == chosen[k] for k in chosen), 'INSTALL_STORAGE_SELECTION_CHANGED')
    budgets = capacity(db, selected)
    db.attest(selected)
    return dict(schemaVersion=1, runtimeRoot=selected['runtimeRoot'], backupRoot=selected['backupRoot'],
                mode=selected['mode'], registered=pinned is not None,
                runtime=selected['runtime'], backup=selected['backup'], capacity=budgets)


def review_parent(container, roots):
    # The inspect stream is stdin. Only a controlling terminal can grant consent.
    try:
        with open('/dev/tty', 'r', encoding='utf-8') as answer, open('/dev/tty', 'w', encoding='utf-8') as tty:
            require(os.isatty(answer.fileno()) and os.isatty(tty.fileno()))
            short = container['Id'][:12]
            print(f"\n容器 {container['Name'][1:]}  ({short})  镜像 {container['Image']}", file=tty)
            for mount in container['Mounts']:
                source = mount.get('Source', '')
                if source.startswith('/') and any(source == '/' or root.startswith(source + '/') for root in roots.values()):
                    target = json.dumps(mount['Destination'], ensure_ascii=True)
                    mode = '可读写' if mount['RW'] else '只读'
                    print(f"  {source} -> {target}  {mode}", file=tty)
                    for root in roots.values():
                        if source == '/' or root.startswith(source + '/'):
                            print(f"  涉及 {root}", file=tty)
            print('容器可能读取数据库文件，可写挂载还可能修改或删除数据。仅在信任此容器时继续。', file=tty)
            print(f'仅本次安装确认，请输入 {short}，直接回车取消：', file=tty, end='', flush=True)
            return answer.readline(32) == short + '\n'
    except (OSError, UnicodeError):
        raise Rejected('DB_STORAGE_REVIEW_TTY_REQUIRED') from None


def check_mounts(stream, runtime, backup, mode=None):
    db = reader()
    roots = dict(runtimeRoot=db.path(runtime), backupRoot=db.path(backup))
    limit = 1024 * 1024
    raw = stream.read(limit + 1)
    require(len(raw) <= limit, 'DB_STORAGE_CONTAINER_METADATA_LIMIT')
    containers = json.loads(raw, object_pairs_hook=db.unique)
    try:
        callback = (lambda row: review_parent(row, roots)) if mode == 'review' else None
        proof = db.check_containers(roots, containers, review=callback)
        if proof:
            print(proof)
    except db.Rejected as error:
        if str(error) != 'DB_STORAGE_FOREIGN_CONTAINER':
            raise
        # Reuse the database policy for attribution. Never log inspect data,
        # labels, environment, or arbitrary bind paths.
        for container in containers:
            try:
                db.check_containers(roots, [container])
            except db.Rejected as cause:
                if str(cause) != 'DB_STORAGE_FOREIGN_CONTAINER':
                    continue
                name = container.get('Name')
                if re.fullmatch(r'/[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}', name):
                    kind = 'host-root' if any(isinstance(m, dict) and m.get('Source') == '/'
                                              for m in container['Mounts']) else 'storage-overlap'
                    print(f'DB_STORAGE_FOREIGN_CONTAINER container={name[1:]} mount={kind}', file=sys.stderr)
                break
        raise


def main():
    if sys.argv[1:2] == ['check-mounts']:
        require(len(sys.argv) == 4 or (len(sys.argv) == 5 and sys.argv[4] == "review"))
        check_mounts(sys.stdin.buffer, *sys.argv[2:])
        return
    if sys.argv[1:2] == ['check-storage']:
        try:
            report = check_storage(sys.argv[2:])
        except Rejected as error:
            if str(error) != 'INSTALL_STORAGE_OPTIONS_INVALID':
                raise
            print('Use --check-storage with optional --runtime-root, --backup-root and --storage-mode only.',
                  file=sys.stderr)
            raise SystemExit(2) from None
        print(json.dumps(report, sort_keys=True, separators=(',', ':')))
        if report['status'] != 'fits':
            raise SystemExit(1)
        return
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('operation', choices=('plan', 'environment'))
    p.add_argument('--database-repository', required=True); p.add_argument('--source-repository', required=True)
    p.add_argument('--data-root', required=True)
    p.add_argument('--runtime-root'); p.add_argument('--backup-root')
    p.add_argument('--storage-mode', choices=('local-retention', 'separate-filesystems'))
    p.add_argument('--initialize-existing-storage', action='store_true')
    args = p.parse_args()
    result = plan(args.database_repository, args.source_repository, args.data_root,
                  args.runtime_root, args.backup_root, args.storage_mode,
                  initialize_existing=args.initialize_existing_storage)
    if args.operation == 'plan': print(json.dumps(result, sort_keys=True))
    else:
        for key, field in [('NVME_DATA_ROOT', 'runtimeRoot'), ('HDD_DATA_ROOT', 'backupRoot'),
                           ('DATABASE_PLATFORM_STORAGE_MODE', 'mode')]:
            print(key + '\t' + result[field])


def rejection_message(error):
    # Do not print raw exceptions: paths, environment values and OS errors may contain private data.
    messages = {
        'DB_STORAGE_REVIEW_TTY_REQUIRED': 'Parent mount review requires a local terminal.',
        'DB_STORAGE_REVIEW_DECLINED': 'Parent mount review cancelled. No containers were stopped.',
        'DB_STORAGE_FOREIGN_CONTAINER': 'A running container outside the database stack mounts database storage or a parent directory. Review its mounts before retrying.',
        'DB_STORAGE_CONTAINER_METADATA_LIMIT': 'Running container inspection exceeds the database metadata limit (1 MiB).',
        'DB_STORAGE_INITIALIZATION_REQUIRED': 'Existing database paths are not registered. Verify backups and paths before using --initialize-existing-storage.',
        'INSTALL_STORAGE_CONFIGURATION_MISSING': 'Storage registration is missing but a boot helper exists. Restore the original registration.',
        'INSTALL_STORAGE_PRIVATE_PAIR_INCOMPLETE': 'Database environment and image metadata must both be present.',
        'INSTALL_STORAGE_NAMESPACE_OVERLAP': 'Database storage overlaps another managed directory.',
        'DB_STORAGE_ENV_CONFLICT': 'Requested storage conflicts with the existing database configuration.',
        'DB_STORAGE_MIGRATION_REQUIRED': 'Changing registered storage requires a separate migration.',
        'DB_STORAGE_MOUNT_CHANGED': 'The mounted storage differs from the registered layout.',
        'DB_STORAGE_DEVICE_CHANGED': 'The storage device differs from the registered device.',
    }
    code = error.args[0] if isinstance(error, ValueError) and len(error.args) == 1 else None
    if type(code) is str and code in messages:
        return f'INSTALL_STORAGE_PREFLIGHT_REJECTED {code}: {messages[code]}'
    return 'INSTALL_STORAGE_PREFLIGHT_REJECTED'


if __name__ == '__main__':
    try: main()
    except CapacityRejected as error:
        print('INSTALL_STORAGE_PREFLIGHT_REJECTED', json.dumps(dict(
            usageLimitExclusive=USAGE_LIMIT, **error.group), separators=(',', ':')), file=sys.stderr)
        raise SystemExit(2) from None
    except Exception as error:
        print(rejection_message(error), file=sys.stderr)
        raise SystemExit(2) from None
