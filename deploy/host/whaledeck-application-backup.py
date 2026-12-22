#!/usr/bin/env python3
"""Fixed-scope application archives. Root-only export of verified pairs. No restore or arbitrary paths."""
from __future__ import annotations

import contextlib
from collections import namedtuple
import hashlib
import hmac
import importlib.util
import io
import json
import os
import re
import shutil
import signal
import stat
import subprocess
import sys
import tarfile
import time
import uuid
from pathlib import Path, PurePosixPath

def managed_apps_root():
    module = Path(__file__).with_name('whaledeck-managed-paths.py')
    if not module.exists():
        if os.path.lexists('/etc/whaledeck/managed-paths.json'):
            raise SystemExit('MANAGED_PATHS_REJECTED')
        return Path('/data/WhaleDeck/apps')
    specification = importlib.util.spec_from_file_location('managed_paths', module)
    paths = importlib.util.module_from_spec(specification); specification.loader.exec_module(paths)
    try: return Path(paths.runtime_root()) / 'apps'
    except (ValueError, OSError, TypeError, KeyError): raise SystemExit('MANAGED_PATHS_REJECTED') from None


APPS = managed_apps_root()
TARGET = Path('/data/DockerData/whaledeck/application-backups')
STORAGE_MODULE = Path('/usr/local/libexec/whaledeck-application-storage.py')
STORAGE_SESSION = None
DiskUsage = namedtuple('DiskUsage', 'total used free')
STATE = Path('/var/lib/whaledeck-application-backup')
REGISTRY = Path('/etc/whaledeck/resources.json')
KEY = Path('/etc/whaledeck/agent-capability.key')
CONFIGURATION = ('compose.yml', '.env', 'manifest.json')
MAX_FILES = 200_000
MAX_BYTES = 100 * 1024**3
SLUG = re.compile(r'[a-z0-9][a-z0-9-]{0,62}\Z')
IDENTIFIER = re.compile(r'[a-f0-9]{64}\Z')
JOB = re.compile(r'[a-f0-9]{32}\Z')
CANCELED = False


class BackupError(Exception):
    """Never embeds file contents, CLI stderr or environment values."""


def require(condition):
    if not condition:
        raise BackupError('Application backup precondition failed.')


def failure_location(error):
    """Only report helper line numbers and bounded categories to the local journal."""
    category = 'FAILED'
    for kind, label in ((subprocess.TimeoutExpired, 'TIMEOUT'), (PermissionError, 'PERMISSION'),
                        (OSError, 'IO'), (BackupError, 'PRECONDITION'), (tarfile.TarError, 'ARCHIVE')):
        if isinstance(error, kind):
            category = label
            break
    trace = error.__traceback__
    lines = []
    while trace:
        if trace.tb_frame.f_globals is globals():
            lines.append(str(trace.tb_lineno))
        trace = trace.tb_next
    return 'APPLICATION_BACKUP_DIAGNOSTIC ' + category + ' ' + ','.join(lines[-6:])


def storage_engine():
    path = STORAGE_MODULE
    require(path.resolve(strict=True) == path)
    parent = path.parent.stat(follow_symlinks=False)
    require(stat.S_ISDIR(parent.st_mode) and parent.st_uid == 0 and not parent.st_mode & 0o022)
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    try:
        before = os.fstat(fd)
        require(stat.S_ISREG(before.st_mode) and before.st_uid == 0 and before.st_nlink == 1
                and not before.st_mode & 0o022 and 0 < before.st_size <= 131072)
        raw = os.read(fd, 131073); after = os.fstat(fd)
        require(len(raw) == before.st_size and (before.st_ino, before.st_size, before.st_mtime_ns, before.st_ctime_ns)
                == (after.st_ino, after.st_size, after.st_mtime_ns, after.st_ctime_ns))
    finally: os.close(fd)
    spec = importlib.util.spec_from_loader('application_storage_runtime', loader=None)
    module = importlib.util.module_from_spec(spec); module.__file__ = str(path)
    sys.modules[spec.name] = module
    exec(compile(raw, str(path), 'exec'), module.__dict__)
    return module.installed()


def storage_check():
    session = STORAGE_SESSION
    require(session is not None)
    engine, value, descriptor, read_only = session
    try:
        require(engine.configuration() == value)
        engine.attest(value, descriptor, read_only=read_only)
    except engine.f.Rejected:
        raise BackupError('Application backup storage is unavailable.') from None


@contextlib.contextmanager
def archive_storage(*, read_only=False):
    global TARGET, STORAGE_SESSION
    if STORAGE_SESSION is not None:
        require(read_only or not STORAGE_SESSION[3]); storage_check()
        yield
        return
    engine = storage_engine()
    with engine.target(read_only=read_only) as (value, descriptor):
        original = TARGET
        TARGET = Path('/proc/self/fd') / str(descriptor)
        STORAGE_SESSION = engine, value, descriptor, read_only
        try: yield
        finally: TARGET, STORAGE_SESSION = original, None


def target_usage(path):
    if STORAGE_SESSION is None: return shutil.disk_usage(path)
    require(path == TARGET or TARGET in path.parents)
    storage_check()
    facts = os.fstatvfs(STORAGE_SESSION[2])
    return DiskUsage(facts.f_blocks * facts.f_frsize,
                     (facts.f_blocks - facts.f_bfree) * facts.f_frsize,
                     facts.f_bavail * facts.f_frsize)


def safe_path(path: Path, *, directory=False):
    require(path.is_absolute())
    require('..' not in path.parts)
    if STORAGE_SESSION is not None and (path == TARGET or TARGET in path.parents):
        storage_check()
        engine, _, root, _ = STORAGE_SESSION
        relative = path.relative_to(TARGET)
        for ancestor in relative.parents:
            try: parent = engine.f.open_at(root, str(ancestor), os.O_RDONLY | os.O_DIRECTORY)
            except FileNotFoundError: continue
            try:
                info = os.fstat(parent)
                require(info.st_uid == 0 and stat.S_IMODE(info.st_mode) == 0o700)
            finally: os.close(parent)
        try:
            fd = engine.f.open_at(root, str(relative), os.O_PATH | os.O_NOFOLLOW)
        except engine.f.Rejected:
            raise BackupError('Application backup path is unavailable.') from None
        except FileNotFoundError:
            pass  # Every existing ancestor was checked above; never create it here.
        else:
            try:
                info = os.fstat(fd)
                require(stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode))
                require(info.st_uid == 0 and stat.S_IMODE(info.st_mode) == (0o700 if directory else 0o600))
                if not directory: require(info.st_nlink == 1)
            finally: os.close(fd)
        return path
    for ancestor in (path, *path.parents):
        require(not ancestor.is_symlink())
    if path.exists():
        require(path.is_dir() if directory else path.is_file())
    return path


def read_json(path: Path, *, limit=65536, kind=dict):
    safe_path(path)
    require(path.stat().st_size <= limit)
    try:
        value = json.loads(path.read_bytes())
        require(type(value) is kind)
        return value
    except (ValueError, UnicodeError, RecursionError):
        raise BackupError('Application backup metadata is invalid.') from None


def private_json(path: Path, value):
    if STORAGE_SESSION is not None and (path == TARGET or TARGET in path.parents): require(not STORAGE_SESSION[3])
    safe_path(path)
    temporary = path.with_name('.' + path.name + '.' + uuid.uuid4().hex)
    descriptor = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    try:
        with os.fdopen(descriptor, 'wb') as stream:
            stream.write(json.dumps(value, sort_keys=True, separators=(',', ':')).encode())
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def docker(*arguments):
    completed = subprocess.run(['/usr/bin/docker', *arguments], stdout=subprocess.PIPE,
        stderr=subprocess.PIPE, timeout=30, check=False,
        env={'PATH': '/usr/sbin:/usr/bin:/sbin:/bin', 'HOME': str(STATE), 'LANG': 'C.UTF-8'})
    require(completed.returncode == 0 and len(completed.stdout) <= 4 * 1024**2)
    return completed.stdout


def capacity():
    # Same approved HDD tree as application archives and database-platform backups.
    registry()
    destination = safe_path(TARGET, directory=True)
    require(destination.is_dir())
    if STORAGE_SESSION is None:
        base = safe_path(TARGET.parents[1], directory=True)
        require(base.is_dir() and destination.stat().st_dev == base.stat().st_dev)
    usage = target_usage(destination)
    require(usage.total > 0 and 0 <= usage.used <= usage.total and 0 <= usage.free <= usage.total)
    return {'targetDirectoryId': 'database-platform.backup.hdd', 'totalBytes': usage.total,
        'usedBytes': usage.used, 'freeBytes': usage.free, 'observedAtUnixMs': time.time_ns() // 1_000_000}


def inspect_all():
    ids = docker('ps', '--no-trunc', '-aq').decode().split()
    require(len(ids) <= 1024 and all(IDENTIFIER.fullmatch(item) for item in ids))
    result = []
    # Do not capture Env/Cmd/Entrypoint for unrelated containers into Python stdout.
    projection = '{"Id":{{json .Id}},"Name":{{json .Name}},"Image":{{json .Image}},"State":{"Running":{{json .State.Running}},"Paused":{{json .State.Paused}},"Restarting":{{json .State.Restarting}},"Dead":{{json .State.Dead}},"StartedAt":{{json .State.StartedAt}}},"RestartCount":{{json .RestartCount}},"Mounts":{{json .Mounts}},"Config":{"Labels":{"com.docker.compose.project":{{json (index .Config.Labels "com.docker.compose.project")}},"com.docker.compose.service":{{json (index .Config.Labels "com.docker.compose.service")}},"com.docker.compose.config-hash":{{json (index .Config.Labels "com.docker.compose.config-hash")}},"io.whaledeck.protected":{{json (index .Config.Labels "io.whaledeck.protected")}}}}}'
    for start in range(0, len(ids), 8):
        result.extend(json.loads(line) for line in docker('inspect', '--format', projection, '--type', 'container',
            *ids[start:start + 8]).decode().splitlines() if line)
    return result


def registry():
    entries = read_json(REGISTRY, kind=list)
    require(all(isinstance(item, dict) for item in entries))
    matches = [item for item in entries if item.get('id') == 'whaledeck.apps']
    require(len(matches) == 1)
    apps = matches[0]
    require(isinstance(apps.get('allowedActions'), list))
    require(apps.get('path') == str(APPS) and 'backup' in apps.get('allowedActions', []))
    return entries


def protected(container, entries):
    name = container.get('Name', '').lstrip('/')
    labels = container.get('Config', {}).get('Labels') or {}
    return (str(labels.get('io.whaledeck.protected', '')).lower() == 'true' or
        name.startswith(('database-platform-', 'whaledeck-api', 'whaledeck-worker', 'whaledeck-gateway')) or
        any(item.get('type') == 'Container' and item.get('externalId') == name and
            item.get('protectionLevel') != 'Managed' for item in entries))


def scope(slug):
    require(SLUG.fullmatch(slug) is not None)
    entries = registry()
    directory = safe_path(APPS / slug, directory=True)
    require(directory.is_dir())
    manifest = read_json(directory / 'manifest.json')
    require(manifest.get('slug') == slug)
    configuration = {}
    for name in CONFIGURATION:
        file = safe_path(directory / name)
        require(file.is_file() and file.stat().st_size <= 65536)
        configuration[name] = hashlib.sha256(file.read_bytes()).hexdigest()
    project = 'whaledeck-app-' + slug
    all_containers = inspect_all()
    members = [item for item in all_containers if
        (item.get('Config', {}).get('Labels') or {}).get('com.docker.compose.project') == project]
    require(members and len(members) <= 64 and not any(protected(item, entries) for item in members))
    volumes = {}
    def include_volume(name, *, mounted=False):
        require((name.startswith(project + '-') or mounted and IDENTIFIER.fullmatch(name)) and
            re.fullmatch(r'[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}', name))
        inspected = json.loads(docker('volume', 'inspect', name))[0]
        labels = inspected.get('Labels') or {}
        owner = labels.get('com.docker.compose.project')
        require((mounted and owner in (None, project) or owner == project) and
            str(labels.get('io.whaledeck.protected', '')).lower() != 'true')
        require(inspected.get('Driver') == 'local' and not inspected.get('Options'))
        path = safe_path(Path(inspected['Mountpoint']), directory=True)
        require(path.name == '_data' and path.parent.name == name and path.parent.parent.name == 'volumes')
        require(path.is_dir())
        volumes[name] = {'path': str(path), 'createdAt': inspected.get('CreatedAt', ''),
            'identity': [path.stat().st_dev, path.stat().st_ino]}

    # Include owned but currently unmounted volumes too; prefix alone is not proof of ownership.
    names = docker('volume', 'ls', '--filter', 'label=com.docker.compose.project=' + project,
        '--format', '{{.Name}}').decode().splitlines()
    require(len(names) <= 256)
    for name in names:
        include_volume(name)
    data = safe_path(directory / 'data', directory=True)
    for member in members:
        require(not member['State'].get('Restarting') and not member['State'].get('Dead'))
        for mount in member.get('Mounts', []):
            if mount['Type'] == 'bind':
                require(Path(mount['Source']) == data)
            elif mount['Type'] == 'volume':
                include_volume(mount.get('Name', ''), mounted=True)
            else:
                require(mount['Type'] == 'tmpfs')
    own_ids = {item['Id'] for item in members}
    sources = [data, *(Path(volume['path']) for volume in volumes.values())]
    for container in all_containers:
        if container['Id'] in own_ids:
            continue
        require(not any(mount.get('Name') in volumes or
            (mount.get('Type') == 'bind' and any(paths_overlap(Path(mount['Source']).resolve(), source) for source in sources))
            for mount in container.get('Mounts', [])))
    material = {'slug': slug, 'configuration': configuration, 'data': str(data),
        'dataIdentity': [data.stat().st_dev, data.stat().st_ino] if data.exists() else None,
        'volumes': volumes, 'members': sorted([{'id': item['Id'],
            'image': item.get('Image', ''), 'running': item['State'].get('Running', False),
            'startedAt': item['State'].get('StartedAt', ''), 'restartCount': item.get('RestartCount', 0),
            'composeConfigHash': (item.get('Config', {}).get('Labels') or {}).get('com.docker.compose.config-hash', ''),
            'mounts': item.get('Mounts', [])} for item in members], key=lambda item: item['id'])}
    key = KEY.read_bytes()
    require(len(key) >= 32)
    fingerprint = hmac.new(key, json.dumps(material, sort_keys=True, separators=(',', ':')).encode(), hashlib.sha256).hexdigest()
    return directory, members, volumes, fingerprint


def paths_overlap(left, right):
    return left == right or left in right.parents or right in left.parents


def plan(slug, consistency, critical=90):
    require(consistency in ('live', 'quiesced'))
    require(51 <= critical <= 99)
    directory, members, volumes, fingerprint = scope(slug)
    require(not any(item['State'].get('Paused') for item in members))
    capacity = target_usage(TARGET if TARGET.exists() else TARGET.parent.parent)
    require(capacity.used * 100 < capacity.total * critical and capacity.free >= 256 * 1024**2)
    data_exists = (directory / 'data').exists()
    return {'fingerprint': fingerprint, 'configurationFiles': list(CONFIGURATION), 'includeDataDirectory': data_exists,
        'namedVolumes': sorted(volumes), 'excluded': ['container writable layers', 'tmpfs', 'external services'],
        'consistency': consistency, 'runningServices': sum(item['State'].get('Running', False) for item in members),
        'freeBytes': capacity.free, 'targetDirectoryId': 'database-platform.backup.hdd',
        'warning': 'Filesystem archive only; use a database-native backup for transaction consistency. '
            + ('Services are paused temporarily.' if consistency == 'quiesced' else 'Live files can change during the backup.')
            + ('' if data_exists or volumes else ' No persistent data was found; configuration only.')}


@contextlib.contextmanager
def lock(slug, *, blocking=True):
    import fcntl
    require(SLUG.fullmatch(slug) is not None)
    safe_path(STATE, directory=True)
    STATE.mkdir(mode=0o700, parents=True, exist_ok=True)
    path = safe_path(STATE / (slug + '.lock'))
    descriptor = os.open(path, os.O_RDWR | os.O_CREAT | getattr(os, 'O_NOFOLLOW', 0), 0o600)
    try:
        fcntl.flock(descriptor, fcntl.LOCK_EX | (0 if blocking else fcntl.LOCK_NB))
        yield
    finally:
        os.close(descriptor)


def journal_path(job):
    require(JOB.fullmatch(job) is not None)
    return STATE / (job + '.json')


def resume(journal):
    require(isinstance(journal, dict) and isinstance(journal.get('slug'), str) and
        SLUG.fullmatch(journal['slug']) is not None)
    paused = journal.get('paused')
    require(isinstance(paused, list) and len(paused) <= 64 and
        all(isinstance(identity, str) and IDENTIFIER.fullmatch(identity) is not None for identity in paused) and
        len(set(paused)) == len(paused))
    entries = registry()
    remaining = []
    identities = {item['Id']: item for item in inspect_all()} if paused else {}
    for identity in paused:
        require(IDENTIFIER.fullmatch(identity) is not None)
        if identity not in identities:
            continue  # Successful Engine listing proves the original container no longer exists.
        try:
            item = identities[identity]
            require(not protected(item, entries) and
                (item.get('Config', {}).get('Labels') or {}).get('com.docker.compose.project') ==
                'whaledeck-app-' + journal['slug'])
            if item['State'].get('Paused'):
                docker('unpause', identity)
        except (BackupError, subprocess.TimeoutExpired):
            remaining.append(identity)
    journal['paused'] = remaining
    return not remaining


def recover_job(job):
    path = safe_path(journal_path(job))
    if not path.exists():
        return
    journal = read_json(path, limit=1024 * 1024)
    require(isinstance(journal.get('slug'), str) and SLUG.fullmatch(journal['slug']) is not None and
        isinstance(journal.get('job'), str) and journal['job'] == job and
        type(journal.get('cleanup', False)) is bool and type(journal.get('storageCleanupPending', False)) is bool and
        (journal.get('pendingCleanup') is None or isinstance(journal['pendingCleanup'], dict)))
    try:
        with lock(journal['slug'], blocking=False):
            require(resume(journal))
            # Resuming a paused application must not depend on the backup disk.
            # Persist that result before opening storage; unavailable storage
            # retains cleanup intent for a later recovery without fallback.
            journal['storageCleanupPending'] = True
            private_json(path, journal)
            with archive_storage():
                if journal.get('cleanup'):
                    if journal.get('pendingCleanup'):
                        finish_cleanup_entry(journal)
                        private_json(path, journal)
                    receipt_path = STATE / (job + '.done.json')
                    receipt = read_json(receipt_path) if receipt_path.exists() else {
                        'state': 'Failed', 'phase': 'Interrupted', 'slug': journal['slug'], 'job': job,
                        'errorCode': 'APPLICATION_BACKUP_CLEANUP_INTERRUPTED'}
                    receipt['result'] = cleanup_result(journal)
                    private_json(receipt_path, receipt)
                partial = safe_path(TARGET / journal['slug'] / (job + '.partial'))
                partial.unlink(missing_ok=True)
                path.unlink(missing_ok=True)
    except BlockingIOError:
        return  # A live helper owns the project; do not interfere.


def archive_filter():
    files = 0
    total = 0
    def validate(member):
        nonlocal files, total
        files += 1
        require(member.size >= 0)
        total += member.size
        require(files <= MAX_FILES and total <= MAX_BYTES and len(member.name) <= 4096)
        require(not member.isdev() and not member.isfifo() and (member.isfile() or member.isdir() or member.issym() or member.islnk()))
        return member
    return validate


def verify_archive(path):
    safe_path(path)
    require(path.is_file() and path.stat().st_size <= MAX_BYTES)
    names = set()
    name_bytes = 0
    validate = archive_filter()
    with tarfile.open(path, 'r|gz') as archive:
        for member in archive:
            name_bytes += len(member.name.encode('utf-8'))
            require(name_bytes <= 64 * 1024**2)
            require(not member.name.startswith('/') and '..' not in PurePosixPath(member.name).parts and member.name not in names)
            if member.islnk():
                require(not member.linkname.startswith('/') and '..' not in PurePosixPath(member.linkname).parts)
            names.add(member.name)
            validate(member)
            if member.isfile():
                stream = archive.extractfile(member)
                require(stream is not None)
                while stream.read(1024 * 1024):
                    pass
    require({f'configuration/{name}' for name in CONFIGURATION}.issubset(names))
    return checksum(path)


def checksum(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


class CapacityWriter:
    """Recheck the HDD reserve while streaming, not merely before a potentially large archive."""
    def __init__(self, stream, directory, critical):
        self.stream = stream
        self.directory = directory
        self.critical = critical
        self.bytes_since_check = 0
        self.next_check = 0.0

    def write(self, value):
        self.bytes_since_check += len(value)
        now = time.monotonic()
        if self.bytes_since_check >= 16 * 1024**2 or now >= self.next_check:
            capacity = target_usage(self.directory)
            require(capacity.used * 100 < capacity.total * self.critical and capacity.free >= 256 * 1024**2)
            self.next_check = now + 1.0
            self.bytes_since_check = 0
        return self.stream.write(value)

    def __getattr__(self, name):
        return getattr(self.stream, name)


def target(slug):
    require(SLUG.fullmatch(slug) is not None)
    if STORAGE_SESSION is not None: require(not STORAGE_SESSION[3])
    directory = safe_path(TARGET / slug, directory=True)
    require(safe_path(TARGET, directory=True).is_dir())
    directory.mkdir(mode=0o700, exist_ok=True)
    info = directory.stat()
    require(info.st_uid == os.geteuid() and stat.S_IMODE(info.st_mode) == 0o700)
    return directory


def archive_catalog(slug):
    """Only sealed root-owned archive pairs. Orphan/unknown files are retained, never guessed."""
    require(SLUG.fullmatch(slug) is not None)
    directory = safe_path(TARGET / slug, directory=True)
    if not directory.exists(): return []
    files = list(directory.glob('*.json'))
    require(len(files) <= 1024)
    entries = []
    for metadata_path in files:
        if not JOB.fullmatch(metadata_path.stem): continue
        safe_path(metadata_path)
        metadata = read_json(metadata_path)
        identity = metadata_path.stem
        artifact = safe_path(directory / (identity + '.tar.gz'))
        require(artifact.is_file() and metadata.get('slug') == slug and metadata.get('backupId') == identity and
            metadata.get('relativePath') == slug + '/' + identity + '.tar.gz' and metadata.get('verified') is True and
            IDENTIFIER.fullmatch(metadata.get('checksum', '')) is not None and metadata.get('checksumAlgorithm') == 'SHA256')
        archive_stat, metadata_stat = artifact.stat(), metadata_path.stat()
        require(archive_stat.st_size == metadata.get('sizeBytes') and
            isinstance(metadata.get('createdAtUnix'), int) and 0 <= metadata['createdAtUnix'] <= int(time.time()) + 300)
        created_ns = metadata.get('createdAtUnixNs', metadata['createdAtUnix'] * 1_000_000_000)
        require(type(created_ns) is int and metadata['createdAtUnix'] * 1_000_000_000 <= created_ns <
            (metadata['createdAtUnix'] + 1) * 1_000_000_000)
        if os.name == 'posix':
            require(archive_stat.st_uid == metadata_stat.st_uid == os.geteuid() and
                stat.S_IMODE(archive_stat.st_mode) == stat.S_IMODE(metadata_stat.st_mode) == 0o600)
        entries.append({'backupId': identity, 'createdAtUnix': metadata['createdAtUnix'],
            'createdAtUnixNs': created_ns,
            'identity': [archive_stat.st_dev, archive_stat.st_ino, archive_stat.st_size],
            'changedAtNs': archive_stat.st_ctime_ns,
            'metadataDigest': hashlib.sha256(metadata_path.read_bytes()).hexdigest()})
    return sorted(entries, key=lambda item: (item['createdAtUnixNs'], item['backupId']), reverse=True)


def cleanup_plan(slug, retention_days, retention_count):
    require(1 <= retention_days <= 3650 and 1 <= retention_count <= 365)
    require(SLUG.fullmatch(slug) is not None)
    entries = registry()
    members = [item for item in inspect_all() if (item.get('Config', {}).get('Labels') or {}).get('com.docker.compose.project') == 'whaledeck-app-' + slug]
    require(not any(protected(item, entries) for item in members))
    source = {'slug': slug, 'registry': entries, 'memberIds': sorted(item['Id'] for item in members)}
    catalog = archive_catalog(slug)
    cutoff = int(time.time()) - retention_days * 86400
    candidates = [entry for index, entry in enumerate(catalog) if index > 0 and
        (index >= retention_count or entry['createdAtUnix'] < cutoff)]
    material = json.dumps({'source': source, 'catalog': catalog, 'candidates': candidates,
        'retentionDays': retention_days, 'retentionCount': retention_count}, sort_keys=True).encode()
    key = KEY.read_bytes()
    require(len(key) == 32)
    return {'fingerprint': hmac.new(key, material, hashlib.sha256).hexdigest(),
        'removeBackupIds': [entry['backupId'] for entry in candidates], 'retainedCount': len(catalog) - len(candidates),
        'warning': 'Only verified private archives of this application are removed; newest archive is always retained. Runtime data is untouched.'}


def cleanup_result(journal):
    removed = journal.get('removedBackupIds', [])
    require(isinstance(removed, list) and len(removed) <= 1024 and
        all(isinstance(item, str) and JOB.fullmatch(item) is not None for item in removed) and
        type(journal.get('retentionDays')) is int and 1 <= journal['retentionDays'] <= 3650 and
        type(journal.get('retentionCount')) is int and 1 <= journal['retentionCount'] <= 365)
    return {'removedBackupIds': removed, 'retentionDays': journal['retentionDays'], 'retentionCount': journal['retentionCount']}


def finish_cleanup_entry(journal):
    if STORAGE_SESSION is not None: require(not STORAGE_SESSION[3])
    cleanup_result(journal)  # Validate receipt fields before either file can be unlinked.
    entry = journal['pendingCleanup']
    require(isinstance(entry, dict) and isinstance(entry.get('backupId'), str) and
        isinstance(entry.get('metadataDigest'), str) and IDENTIFIER.fullmatch(entry['metadataDigest']) is not None and
        isinstance(entry.get('identity'), list) and len(entry['identity']) == 3 and
        all(type(item) is int and item >= 0 for item in entry['identity']) and
        type(entry.get('changedAtNs')) is int and entry['changedAtNs'] >= 0)
    identity = entry['backupId']
    require(JOB.fullmatch(identity) is not None and SLUG.fullmatch(journal['slug']) is not None)
    directory = safe_path(TARGET / journal['slug'], directory=True)
    artifact = safe_path(directory / (identity + '.tar.gz'))
    metadata = safe_path(directory / (identity + '.json'))
    if metadata.exists():
        require(hmac.compare_digest(hashlib.sha256(metadata.read_bytes()).hexdigest(), entry['metadataDigest']))
    if artifact.exists():
        info = artifact.stat()
        require([info.st_dev, info.st_ino, info.st_size] == entry['identity'] and info.st_ctime_ns == entry['changedAtNs'])
    artifact.unlink(missing_ok=True)
    metadata.unlink(missing_ok=True)
    if identity not in journal['removedBackupIds']: journal['removedBackupIds'].append(identity)
    journal['pendingCleanup'] = None


def cleanup(slug, job, retention_days, retention_count, fingerprint):
    if STORAGE_SESSION is not None: require(not STORAGE_SESSION[3])
    require(JOB.fullmatch(job) is not None and IDENTIFIER.fullmatch(fingerprint) is not None)
    with lock(slug):
        planned = cleanup_plan(slug, retention_days, retention_count)
        require(hmac.compare_digest(planned['fingerprint'], fingerprint))
        candidates = {entry['backupId']: entry for entry in archive_catalog(slug)}
        journal = {'slug': slug, 'job': job, 'paused': [], 'cleanup': True, 'pendingCleanup': None,
            'removedBackupIds': [], 'retentionDays': retention_days, 'retentionCount': retention_count}
        private_json(journal_path(job), journal)
        for identity in planned['removeBackupIds']:
            journal['pendingCleanup'] = candidates[identity]
            private_json(journal_path(job), journal)  # Intent persisted before either unlink.
            finish_cleanup_entry(journal)
            private_json(journal_path(job), journal)
        return cleanup_result(journal)


def verify(slug, job):
    require(SLUG.fullmatch(slug) is not None and JOB.fullmatch(job) is not None)
    directory = safe_path(TARGET / slug, directory=True)
    metadata = read_json(directory / (job + '.json'))
    path = directory / (job + '.tar.gz')
    require(metadata.get('backupId') == job and metadata.get('slug') == slug and
        metadata.get('relativePath') == path.relative_to(TARGET).as_posix())
    require(hmac.compare_digest(verify_archive(path), metadata.get('checksum', '')))
    metadata['verified'] = True
    return metadata


def export_pair(slug, job, expected, output, *, framed_size=None):
    """Stream one verified pair. Never accept a caller-supplied filesystem path."""
    require(SLUG.fullmatch(slug) and JOB.fullmatch(job) and IDENTIFIER.fullmatch(expected))
    with lock(slug, blocking=False):
        registry()
        directory = safe_path(TARGET / slug, directory=True)
        archive = safe_path(directory / (job + '.tar.gz'))
        manifest = safe_path(directory / (job + '.json'))

        def identity(info):
            require(stat.S_ISREG(info.st_mode) and info.st_uid == os.geteuid()
                    and stat.S_IMODE(info.st_mode) == 0o600 and info.st_nlink == 1)
            return info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns

        def snapshot():
            return identity(archive.lstat()), identity(manifest.lstat())

        before = snapshot()
        metadata = read_json(manifest)
        require(metadata.get('verified') is True and metadata.get('checksum') == expected
                and metadata.get('checksumAlgorithm') == 'SHA256'
                and type(metadata.get('sizeBytes')) is int and metadata['sizeBytes'] == before[0][2]
                and metadata.get('compression') == 'gzip' and metadata.get('consistency') in ('quiesced', 'live')
                and metadata.get('configurationIncluded') == list(CONFIGURATION)
                and type(metadata.get('dataIncluded')) is bool)
        volumes = metadata.get('namedVolumes')
        require(isinstance(volumes, list) and len(volumes) <= 1024 and len(set(volumes)) == len(volumes))
        for name in volumes:
            require(isinstance(name, str) and re.fullmatch(r'[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}', name)
                    and (name.startswith('whaledeck-app-' + slug + '-') or IDENTIFIER.fullmatch(name)))
        require(verify(slug, job) == metadata and snapshot() == before)
        fields = ('slug', 'backupId', 'relativePath', 'verified', 'checksum', 'checksumAlgorithm', 'sizeBytes',
                  'compression', 'consistency', 'configurationIncluded', 'dataIncluded', 'namedVolumes')
        body = json.dumps({key: metadata[key] for key in fields}, separators=(',', ':')).encode()
        require(len(body) <= 65536)

        def entry(path, size):
            item = tarfile.TarInfo(path.name)
            item.size = size
            item.mode = 0o600
            return item

        with os.fdopen(os.open(archive, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), 'rb') as source:
            require(identity(os.fstat(source.fileno())) == before[0])
            if framed_size is not None:
                require(metadata['sizeBytes'] == framed_size)
                require(any(row.get('id') == 'whaledeck.apps' and row.get('protectionLevel') == 'Managed'
                            and 'export-backup' in row.get('allowedActions', []) for row in registry()))
                total = 2 * tarfile.BLOCKSIZE
                for member in (entry(archive, framed_size), entry(manifest, len(body))):
                    total += len(member.tobuf(format=tarfile.PAX_FORMAT))
                    total += member.size + (-member.size % tarfile.BLOCKSIZE)
                output.write((total + (-total % tarfile.RECORDSIZE)).to_bytes(8, 'big'))
            # A reader must discard interrupted transfers. Write metadata last.
            with tarfile.open(fileobj=output, mode='w|', format=tarfile.PAX_FORMAT) as bundle:
                bundle.addfile(entry(archive, metadata['sizeBytes']), source)
                safe_path(archive)
                safe_path(manifest)
                require(snapshot() == before and identity(os.fstat(source.fileno())) == before[0])
                bundle.addfile(entry(manifest, len(body)), io.BytesIO(body))


def verify_plan(slug, job):
    require(SLUG.fullmatch(slug) is not None and JOB.fullmatch(job) is not None)
    directory = safe_path(TARGET / slug, directory=True)
    metadata = read_json(directory / (job + '.json'))
    artifact = safe_path(directory / (job + '.tar.gz'))
    require(metadata.get('slug') == slug and metadata.get('backupId') == job and artifact.is_file())
    material = json.dumps(metadata, sort_keys=True).encode() + str(artifact.stat().st_size).encode()
    key = KEY.read_bytes()
    require(len(key) == 32)
    return {'fingerprint': hmac.new(key, material, hashlib.sha256).hexdigest(),
        'backupId': job, 'consistency': metadata.get('consistency', 'unknown'),
        'sizeBytes': artifact.stat().st_size, 'targetDirectoryId': 'database-platform.backup.hdd',
        'warning': 'Read-only archive and SHA256 verification. No restore is performed.'}


def status(slug, job):
    require(SLUG.fullmatch(slug) is not None and JOB.fullmatch(job) is not None)
    receipt = safe_path(STATE / (job + '.done.json'))
    unit = 'whaledeck-application-backup-' + job + '.service'
    completed = subprocess.run(['/usr/bin/systemctl', 'show', unit, '--property=ActiveState',
        '--property=SubState', '--property=LoadState'], stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        timeout=20, check=False, env={'PATH': '/usr/sbin:/usr/bin:/sbin:/bin', 'LANG': 'C.UTF-8'})
    fields = dict(line.split('=', 1) for line in completed.stdout.decode().splitlines() if '=' in line)
    if fields.get('ActiveState') in ('active', 'activating', 'deactivating'):
        return {'state': 'Running', 'phase': fields.get('SubState', 'Executing')}
    # A polling/daemon error does not prove that the independent service stopped.
    require(fields.get('LoadState') in ('loaded', 'not-found'))
    journal = safe_path(journal_path(job))
    if journal.exists():
        snapshot = read_json(journal, limit=1024 * 1024)
        if snapshot.get('paused') or snapshot.get('cleanup') or snapshot.get('storageCleanupPending'):
            return {'state': 'Running', 'phase': 'WaitingForApplicationResume' if snapshot.get('paused') else
                    'WaitingForBackupStorage' if snapshot.get('storageCleanupPending') else 'WaitingForBackupCleanup'}
    if receipt.exists():
        result = read_json(receipt)
        require(result.get('slug') == slug and result.get('job') == job)
        return result
    return {'state': 'Failed', 'phase': 'Interrupted', 'errorCode': 'APPLICATION_BACKUP_NO_RECEIPT'}


def run(slug, job, consistency, fingerprint, critical=90):
    require(JOB.fullmatch(job) is not None and IDENTIFIER.fullmatch(fingerprint) is not None and 51 <= critical <= 99)
    require(consistency in ('live', 'quiesced'))
    with lock(slug):
        directory, members, volumes, current = scope(slug)
        require(hmac.compare_digest(current, fingerprint) and not any(item['State'].get('Paused') for item in members))
        destination = target(slug)
        capacity = target_usage(destination)
        require(capacity.used * 100 < capacity.total * critical and capacity.free >= 256 * 1024**2)
        artifact = destination / (job + '.tar.gz')
        metadata_path = destination / (job + '.json')
        if artifact.exists() or metadata_path.exists():
            return verify(slug, job)
        journal = {'slug': slug, 'paused': [], 'job': job}
        private_json(journal_path(job), journal)
        temporary = destination / (job + '.partial')
        descriptor = None
        result = None
        try:
            if consistency == 'quiesced':
                for member in members:
                    if member['State'].get('Running'):
                        journal['paused'].append(member['Id'])
                        private_json(journal_path(job), journal)  # Persist BEFORE pause, including timeout ambiguity.
                        docker('pause', member['Id'])
            require(hmac.compare_digest(scope(slug)[3], fingerprint))
            descriptor = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
            with os.fdopen(descriptor, 'wb') as stream:
                descriptor = None
                with tarfile.open(fileobj=CapacityWriter(stream, destination, critical), mode='w|gz', dereference=False) as archive:
                    validate = archive_filter()
                    for name in CONFIGURATION:
                        archive.add(safe_path(directory / name), arcname='configuration/' + name, recursive=False, filter=validate)
                    data = safe_path(directory / 'data', directory=True)
                    if data.exists():
                        archive.add(data, arcname='data', filter=validate)
                    for name, volume in sorted(volumes.items()):
                        archive.add(safe_path(Path(volume['path']), directory=True), arcname='volumes/' + name, filter=validate)
                stream.flush()
                os.fsync(stream.fileno())
            require(hmac.compare_digest(scope(slug)[3], fingerprint))
            digest = verify_archive(temporary)
            os.replace(temporary, artifact)
            created_ns = time.time_ns()
            result = {'backupId': job, 'slug': slug, 'relativePath': artifact.relative_to(TARGET).as_posix(),
                'sizeBytes': artifact.stat().st_size, 'checksumAlgorithm': 'SHA256', 'checksum': digest,
                'verified': True, 'compression': 'gzip', 'consistency': consistency, 'transactionConsistent': False,
                'createdAtUnix': created_ns // 1_000_000_000, 'createdAtUnixNs': created_ns, 'namedVolumes': sorted(volumes), 'dataIncluded': data.exists(),
                'runtimeServices': [{'service': (member.get('Config', {}).get('Labels') or {}).get('com.docker.compose.service', ''),
                    'imageId': member.get('Image', ''), 'wasRunning': member['State'].get('Running', False)} for member in members],
                'configurationIncluded': list(CONFIGURATION), 'excluded': ['container writable layers', 'tmpfs', 'external services']}
            private_json(metadata_path, result)
        finally:
            try:
                if descriptor is not None: os.close(descriptor)
                temporary.unlink(missing_ok=True)
            finally:
                # Cleanup I/O failure must still resume the original members.
                with contextlib.suppress(ValueError): signal.signal(signal.SIGTERM, signal.SIG_IGN)
                resumed = resume(journal)
                private_json(journal_path(job), journal)
                require(resumed)
        return result


def approved_service(job, cgroup):
    require(JOB.fullmatch(job) is not None and len(cgroup) <= 16384)
    expected = 'whaledeck-application-backup-' + job + '.service'
    return any(expected in PurePosixPath(line.split(':', 2)[2]).parts
        for line in cgroup.splitlines() if len(line.split(':', 2)) == 3)


def dispatch():
    require(os.geteuid() == 0)
    verb, *arguments = sys.argv[1:]
    if verb == 'plan' and len(arguments) == 3:
        result = plan(*arguments[:2], critical=int(arguments[2]))
    elif verb in ('run', 'cleanup-run') and len(arguments) == 5:
        # Never pause from an ad-hoc sudo invocation without the systemd recovery contract.
        require(approved_service(arguments[1], Path('/proc/self/cgroup').read_text()))
        def cancel(*_):
            global CANCELED
            CANCELED = True
            raise BackupError('Application backup canceled.')
        signal.signal(signal.SIGTERM, cancel)
        try:
            result = (run(*arguments[:4], critical=int(arguments[4])) if verb == 'run' else
                cleanup(arguments[0], arguments[1], int(arguments[2]), int(arguments[3]), arguments[4]))
            private_json(STATE / (arguments[1] + '.done.json'),
                {'state': 'Succeeded', 'phase': 'Completed', 'slug': arguments[0], 'job': arguments[1], 'result': result})
        except BaseException as error:
            private_json(STATE / (arguments[1] + '.done.json'), {'state': 'Canceled' if CANCELED else 'Failed',
                'phase': 'Canceled' if CANCELED else 'Failed', 'slug': arguments[0], 'job': arguments[1],
                'errorCode': 'APPLICATION_BACKUP_CANCELED' if CANCELED else 'APPLICATION_BACKUP_FAILED'})
            try:
                print(failure_location(error), file=sys.stderr)
            except OSError:
                pass
            raise
    elif verb == 'capacity' and not arguments:
        result = capacity()
    elif verb == 'cleanup-plan' and len(arguments) == 3:
        result = cleanup_plan(arguments[0], int(arguments[1]), int(arguments[2]))
    elif verb == 'verify-plan' and len(arguments) == 2:
        result = verify_plan(*arguments)
    elif verb == 'verify' and len(arguments) == 3:
        require(hmac.compare_digest(verify_plan(*arguments[:2])['fingerprint'], arguments[2]))
        result = verify(*arguments[:2])
    elif verb == 'status' and len(arguments) == 2:
        result = status(*arguments)
    elif verb == 'recover-job' and len(arguments) == 1:
        recover_job(*arguments)
        return
    elif verb == 'recover-all' and not arguments:
        failed = False
        for path in STATE.glob('*.json'):
            if JOB.fullmatch(path.stem):
                try:
                    recover_job(path.stem)
                except (BackupError, OSError, ValueError, TypeError, KeyError, AttributeError, subprocess.TimeoutExpired):
                    failed = True
        require(not failed)
        return
    else:
        raise BackupError('Application backup action is invalid.')
    print(json.dumps(result, separators=(',', ':')))


def main():
    require(os.geteuid() == 0 and len(sys.argv) >= 2)
    verb = sys.argv[1]
    if verb == '--environment':
        require(len(sys.argv) == 2)
        engine = storage_engine()
        with engine.target(read_only=True) as (value, _):
            require(re.fullmatch(r'/(?:[A-Za-z0-9._-]+/)+[A-Za-z0-9._-]+', value['targetRoot']) is not None)
            print('WHALEDECK_APPLICATION_BACKUP_ROOT\t' + value['targetRoot'])
    elif verb == 'export-stream':
        require(len(sys.argv) == 6 and stat.S_ISFIFO(os.fstat(sys.stdout.fileno()).st_mode))
        with archive_storage(read_only=True):
            export_pair(*sys.argv[2:5], sys.stdout.buffer, framed_size=int(sys.argv[5]))
            sys.stdout.buffer.flush()
    elif verb == 'export':
        require(len(sys.argv) == 5 and not sys.stdout.isatty())
        destination = os.fstat(sys.stdout.fileno())
        require(stat.S_ISFIFO(destination.st_mode) or
                (stat.S_ISREG(destination.st_mode) and destination.st_nlink == 1
                 and stat.S_IMODE(destination.st_mode) == 0o600 and destination.st_size == 0))
        with archive_storage(read_only=True):
            export_pair(*sys.argv[2:], sys.stdout.buffer)
            sys.stdout.buffer.flush()
    elif verb in ('recover-job', 'recover-all', 'status'):
        dispatch()
    else:
        with archive_storage(read_only=verb in ('capacity', 'plan', 'cleanup-plan', 'verify-plan', 'verify')):
            dispatch()


def cli():
    try:
        main()
    except (BackupError, OSError, ValueError, TypeError, KeyError, tarfile.TarError, subprocess.TimeoutExpired) as error:
        # The Agent discards helper stderr. Keep the reason local, without CLI
        # arguments, Docker output, exception text or archive contents.
        if sys.argv[1:2] == ['plan']:
            try:
                import syslog
                syslog.syslog(syslog.LOG_WARNING, 'APPLICATION_BACKUP_PLAN ' + failure_location(error))
            except (ImportError, OSError, RuntimeError):
                pass
        print('Application backup failed; consult operation status.', file=sys.stderr)
        raise SystemExit(1)


if __name__ == '__main__':
    cli()
