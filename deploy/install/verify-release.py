#!/usr/bin/env python3
"""Create or verify a prebuilt Whale Deck release without applying any changes."""

import sys

# Disable caches before importing any reader. In particular SourceFileLoader
# compiles the adjacent capability reader before executing its module body.
# Verifying an archive must leave a generated installer's temporary tree clean.
sys.dont_write_bytecode = True

import argparse
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import stat
import importlib.util
import subprocess
import tarfile
import tempfile

GIB = 1024**3
MAX_ARCHIVE_BYTES = 48 * GIB
MAX_MANIFEST_BYTES = 1024 * 1024
MAX_FILES = 4096
MANIFEST = 'release.json'
SHA256 = re.compile(r'[a-f0-9]{64}\Z')
REVISION = re.compile(r'[a-f0-9]{40}\Z')
SAFE_COMPONENT = r'[a-zA-Z0-9][a-zA-Z0-9._+-]{0,127}'
HOST_FILE = re.compile(r'host/(?:agent|maintenance)/(?:' + SAFE_COMPONENT + r'/){0,4}' + SAFE_COMPONENT + r'\Z')
PACKAGE_FILE = re.compile(r'packages/' + SAFE_COMPONENT + r'\.deb\Z')
RUNTIME_FILE = re.compile(r'runtimes/[a-z0-9]+(?:-[a-z0-9]+)*\.oci\.tar\Z')
RELEASE_IMAGE_LOCK = 'images/dependencies.lock'
RUNTIME_LOCK = 'runtimes/references.lock'
LAYOUT_CONTRACT = 'capabilities/managed-layout.json'
DATABASE_LAYOUT_CONTRACT = 'capabilities/database-storage-layout.json'
RESOURCE_CONTRACT = 'capabilities/resource-profiles.json'
RUNTIME_REFERENCE = re.compile(r'[a-z0-9][a-z0-9._/-]{2,199}@sha256:[0-9a-f]{64}\Z')
EXAMPLE_DEFINITION = 'src/WhaleDeck.Contracts/Applications/site-examples.json'
EXAMPLE_LOCK = 'images/site-examples/catalog.json'
EXAMPLE_IMAGES = {name: 'images/site-examples/' + name + '.oci.tar' for name in ('dotnet', 'node', 'python')}
EXAMPLE_FILES = frozenset((EXAMPLE_LOCK, *EXAMPLE_IMAGES.values()))
PURCHASE_ROOT = 'applications/purchase-list-generator/'
PURCHASE_METADATA = PURCHASE_ROOT + 'metadata.json'
PURCHASE_SOURCE = PURCHASE_ROOT + 'source.tar'
PURCHASE_IMAGE = 'images/purchase-list-generator.tar'
BUNDLED_PURCHASE_DEFINITION = 'src/WhaleDeck.Contracts/Applications/purchase-list-generator.json'
PURCHASE_FILES = frozenset((PURCHASE_METADATA, PURCHASE_SOURCE, PURCHASE_IMAGE,
    *(PURCHASE_ROOT + name for name in ('compose.yml', 'prepare.py', 'README.md', 'THIRD-PARTY-NOTICES.txt'))))
PURCHASE_SOURCE_ROOTS = frozenset(('Dockerfile', 'requirements.container.txt', 'app.py', 'workbook.py', 'bom_sheets.py'))
PURCHASE_SOURCE_FILE = re.compile(r'(?:assets|web|outputs/database-schema)/(?:' + SAFE_COMPONENT + r'/){0,5}' + SAFE_COMPONENT + r'\Z')
PURCHASE_SENSITIVE_FILE = re.compile(r'(?:^|/)(?:[^/]*(?:password|credential|secret|token)[^/]*\.(?:json|ya?ml|env|txt)|[^/]*\.(?:pem|key|p12|pfx|db|sqlite3?|xlsx|xlsm))\Z', re.IGNORECASE)
REQUIRED = frozenset((
    'repositories/whaledeck.bundle',
    'repositories/database-platform.bundle',
    'images/containers.tar',
    'host/SHA256SUMS',
    'host/agent/WhaleDeck.Agent',
    'host/maintenance/WhaleDeck.MaintenanceHost',
    'host/runner/umoci',
))
REPOSITORIES = {
    'repositories/whaledeck.bundle': ('source', 'master'),
    'repositories/database-platform.bundle': ('database', 'main'),
    'repositories/whaledeck-history.bundle': ('source', 'master'),
    'repositories/database-platform-history.bundle': ('database', 'main'),
}


class InvalidRelease(Exception):
    """A public release archive failed validation."""


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise InvalidRelease('Duplicate release manifest key')
        result[key] = value
    return result


def valid_name(name):
    return (isinstance(name, str) and
            (name in REQUIRED or name in REPOSITORIES or name in PURCHASE_FILES or name in EXAMPLE_FILES or name in (RELEASE_IMAGE_LOCK, RUNTIME_LOCK, LAYOUT_CONTRACT, DATABASE_LAYOUT_CONTRACT, RESOURCE_CONTRACT) or
             HOST_FILE.fullmatch(name) is not None or
             PACKAGE_FILE.fullmatch(name) is not None or RUNTIME_FILE.fullmatch(name) is not None))


def parse_manifest(data):
    try:
        manifest = json.loads(data.decode('utf-8'), object_pairs_hook=unique_object)
    except (ValueError, UnicodeError, RecursionError) as error:
        raise InvalidRelease('Invalid release manifest') from error
    if (not isinstance(manifest, dict) or set(manifest) != {'schemaVersion', 'platform', 'source', 'database', 'files'}
            or type(manifest['schemaVersion']) is not int or manifest['schemaVersion'] != 1):
        raise InvalidRelease('Unsupported release manifest')
    target = manifest['platform']
    if (not isinstance(target, dict) or set(target) != {'distribution', 'version', 'architecture'}
            or target['distribution'] not in ('ubuntu', 'debian') or target['architecture'] not in ('amd64', 'arm64')
            or not isinstance(target['version'], str) or not re.fullmatch(r'[0-9]{1,2}(?:\.[0-9]{1,2})?', target['version'])):
        raise InvalidRelease('Invalid release platform')
    for key in ('source', 'database'):
        revision = manifest[key]
        if not isinstance(revision, str) or not REVISION.fullmatch(revision):
            raise InvalidRelease('Invalid repository revision')
    files = manifest['files']
    if not isinstance(files, dict) or not REQUIRED <= files.keys() or len(files) > MAX_FILES:
        raise InvalidRelease('Incomplete release file manifest')
    if EXAMPLE_FILES.intersection(files) and (not EXAMPLE_FILES <= files.keys() or target['architecture'] != 'amd64'):
        raise InvalidRelease('Supply all three linux/amd64 site examples and their catalog together')
    if PURCHASE_FILES.intersection(files) and (not PURCHASE_FILES <= files.keys() or target['architecture'] != 'amd64'):
        raise InvalidRelease('The complete amd64 purchase application payload must be supplied together')
    total = 0
    for name, item in files.items():
        if (not valid_name(name) or not isinstance(item, dict) or set(item) != {'bytes', 'sha256'}
                or type(item['bytes']) is not int or not 0 < item['bytes'] <= MAX_ARCHIVE_BYTES
                or not isinstance(item['sha256'], str) or not SHA256.fullmatch(item['sha256'])):
            raise InvalidRelease('Invalid release file metadata')
        if name == RELEASE_IMAGE_LOCK and item['bytes'] > 4096:
            raise InvalidRelease('Release database image lock exceeds the size limit')
        if name == RUNTIME_LOCK and item['bytes'] > 16384:
            raise InvalidRelease('Release runtime lock exceeds the size limit')
        if name in EXAMPLE_FILES and item['bytes'] > (16384 if name == EXAMPLE_LOCK else GIB):
            raise InvalidRelease('Site example exceeds the size limit')
        if name in PURCHASE_FILES and item['bytes'] > (4 * GIB if name == PURCHASE_IMAGE else 64 * 1024 * 1024 if name == PURCHASE_SOURCE else 1024 * 1024):
            raise InvalidRelease('Purchase application payload exceeds the size limit')
        total += item['bytes']
    if total > MAX_ARCHIVE_BYTES:
        raise InvalidRelease('Release contents exceed the size limit')
    return manifest


def purchase_source_name(name):
    return (isinstance(name, str) and PURCHASE_SENSITIVE_FILE.search(name) is None and
            (name in PURCHASE_SOURCE_ROOTS or PURCHASE_SOURCE_FILE.fullmatch(name) is not None))


def check_purchase_metadata(data, source_files, files):
    try:
        metadata = json.loads(data.decode('utf-8'), object_pairs_hook=unique_object)
    except (ValueError, UnicodeError, RecursionError) as error:
        raise InvalidRelease('Invalid purchase application metadata') from error
    if (not isinstance(metadata, dict) or set(metadata) != {'schemaVersion', 'applicationId', 'imageId', 'platform',
            'sourceFiles', 'sourceSnapshotSha256', 'recipeSha256', 'pythonDependencies', 'productionDatabaseBundled', 'historicalReportsBundled'}
            or type(metadata['schemaVersion']) is not int or metadata['schemaVersion'] != 1
            or metadata['applicationId'] != 'purchase-list-generator' or metadata['platform'] != 'linux/amd64'
            or not isinstance(metadata['imageId'], str) or not re.fullmatch(r'sha256:[a-f0-9]{64}', metadata['imageId'])
            or metadata['productionDatabaseBundled'] is not False or metadata['historicalReportsBundled'] is not False
            or metadata['sourceFiles'] != source_files or not PURCHASE_SOURCE_ROOTS <= source_files.keys()):
        raise InvalidRelease('Purchase metadata does not match the verified source snapshot')
    canonical = json.dumps(source_files, ensure_ascii=True, separators=(',', ':'), sort_keys=True).encode('utf-8')
    if metadata['sourceSnapshotSha256'] != hashlib.sha256(canonical).hexdigest():
        raise InvalidRelease('Purchase source snapshot checksum mismatch')
    if metadata['recipeSha256'] != {name: files[PURCHASE_ROOT + name]['sha256'] for name in ('compose.yml', 'prepare.py')}:
        raise InvalidRelease('Purchase deployment recipe checksum mismatch')
    dependencies = metadata['pythonDependencies']
    if (not isinstance(dependencies, dict) or set(dependencies) != {'openpyxl', 'Pillow', 'defusedxml', 'et-xmlfile'}
            or any(not isinstance(value, str) or not re.fullmatch(r'[0-9]+(?:\.[0-9]+){1,3}', value) for value in dependencies.values())):
        raise InvalidRelease('Purchase Python dependency versions are not fixed')


def check_purchase_source(data):
    files = {}
    stream = io.BytesIO(data)
    with tarfile.open(fileobj=stream, mode='r:') as archive:
        total = 0
        while (entry := archive.next()) is not None:
            if (not purchase_source_name(entry.name) or entry.name in files or not 0 < entry.size <= 16 * 1024 * 1024
                    or len(files) >= 512):
                raise InvalidRelease('Invalid purchase runtime source member')
            total += entry.size
            if total > 32 * 1024 * 1024:
                raise InvalidRelease('Purchase runtime source exceeds the size limit')
            with content(archive, entry) as member:
                files[entry.name] = {'bytes': entry.size, 'sha256': digest(member)}
        end = archive.offset
    padding = data[end:]
    if (not 2 * tarfile.BLOCKSIZE <= len(padding) <= tarfile.RECORDSIZE + tarfile.BLOCKSIZE
            or len(padding) % tarfile.BLOCKSIZE or padding.strip(b'\0')):
        raise InvalidRelease('Invalid purchase source archive terminator')
    if not PURCHASE_SOURCE_ROOTS <= files.keys():
        raise InvalidRelease('Purchase runtime source is incomplete')
    return files


def site_example_catalog(repository, revision):
    """Read the same definition that the Agent embeds, even in a dirty checkout."""
    try:
        if not REVISION.fullmatch(revision):
            raise ValueError()
        git = layout_tools().git
        row = git(repository, 'ls-tree', revision, '--', EXAMPLE_DEFINITION)
        if row.returncode:
            raise ValueError()
        if not row.stdout:
            return None  # Compatibility with releases from before the examples existed.
        match = re.fullmatch(rb'100644 blob ([a-f0-9]{40})\t' + re.escape(EXAMPLE_DEFINITION.encode()) + rb'\n', row.stdout)
        if not match:
            raise ValueError()
        oid = match[1].decode()
        size = git(repository, 'cat-file', '-s', oid)
        if size.returncode or not 0 < int(size.stdout) <= 16384:
            raise ValueError()
        raw = git(repository, 'cat-file', 'blob', oid)
        if raw.returncode or len(raw.stdout) != int(size.stdout):
            raise ValueError()
        return raw.stdout
    except (ValueError, OSError, subprocess.SubprocessError):
        raise InvalidRelease('Cannot read the site example catalog from the pinned revision') from None


def check_site_examples(raw, files):
    try:
        catalog = json.loads(raw.decode('utf-8'), object_pairs_hook=unique_object)
        images = catalog['images']
        if catalog['platform'] != 'linux/amd64' or set(images) != set(EXAMPLE_IMAGES):
            raise ValueError()
        for name, path in EXAMPLE_IMAGES.items():
            image = images[name]
            if (not re.fullmatch(r'sha256:[0-9a-f]{64}', image['manifest'])
                    or image['archiveSha256'] != files[path]['sha256']):
                raise ValueError()
        if len({image['manifest'] for image in images.values()}) != len(EXAMPLE_IMAGES):
            raise ValueError()
    except (TypeError, KeyError, AttributeError, ValueError, UnicodeError, RecursionError):
        raise InvalidRelease('Site images do not match the bundled catalog') from None


def check_purchase_definition(repository, revision, metadata):
    """New builds bind the shipped payload to the compiled catalog at the exact source revision.

    Older revisions have no compiled bundled catalog and remain verifiable.
    This is a creation gate; archive readers retain the version-one format.
    """
    try:
        if not REVISION.fullmatch(revision):
            raise ValueError('Invalid source revision')
        git = layout_tools().git
        row = git(repository, 'ls-tree', revision, '--', BUNDLED_PURCHASE_DEFINITION)
        if row.returncode:
            raise ValueError('Cannot read bundled application identity')
        if not row.stdout:
            return
        match = re.fullmatch(rb'100644 blob ([a-f0-9]{40})\t' + re.escape(BUNDLED_PURCHASE_DEFINITION.encode()) + rb'\n', row.stdout)
        if match is None:
            raise ValueError('Bundled application identity must be a regular source file')
        oid = match[1].decode()
        size = git(repository, 'cat-file', '-s', oid)
        if size.returncode or not re.fullmatch(rb'[0-9]{1,5}\n', size.stdout) or not 0 < int(size.stdout) <= 4096:
            raise ValueError('Invalid bundled application definition size')
        blob = git(repository, 'cat-file', 'blob', oid)
        if blob.returncode or len(blob.stdout) != int(size.stdout):
            raise ValueError('Cannot read bundled application identity')
        definition = json.loads(blob.stdout.decode('utf-8'), object_pairs_hook=unique_object)
        payload = json.loads(metadata.decode('utf-8'), object_pairs_hook=unique_object)
        if (not isinstance(definition, dict) or not isinstance(payload, dict)
                or definition.get('id') != 'purchase-list-generator'
                or definition.get('templateId') != 'bundled-purchase-list-generator'
                or definition.get('image') != payload.get('imageId')
                or definition.get('sourceSnapshotSha256') != payload.get('sourceSnapshotSha256')
                or definition.get('operatingSystem') != 'linux' or definition.get('architecture') != 'amd64'
                or payload.get('platform') != 'linux/amd64'):
            raise ValueError('Bundled application identity mismatch')
    except (ValueError, UnicodeError, OSError, RecursionError, subprocess.SubprocessError, InvalidRelease):
        raise InvalidRelease('Purchase payload does not match the exact source bundled catalog') from None


def check_runtime_lock(data, archives):
    if not archives and data is None:
        return
    if not archives or data is None:
        raise InvalidRelease('Runtime archives and their reference lock must be supplied together')
    try:
        references = json.loads(data.decode('utf-8'), object_pairs_hook=unique_object)
    except (ValueError, UnicodeError, RecursionError, InvalidRelease) as error:
        raise InvalidRelease('Invalid release runtime reference lock') from error
    if (not isinstance(references, dict) or references.keys() != archives or
            any(not isinstance(value, str) or not RUNTIME_REFERENCE.fullmatch(value) for value in references.values())):
        raise InvalidRelease('Runtime reference lock must pin each bundled OCI archive')


def content(archive, entry):
    if not entry.isfile() or entry.sparse is not None or entry.pax_headers:
        raise InvalidRelease('Unsupported tar archive member')
    data = archive.extractfile(entry)
    if data is None:
        raise InvalidRelease('Release archive member is unreadable')
    return data


def digest(stream, initial=b'', destination=None):
    sha256 = hashlib.sha256(initial)
    if destination is not None:
        destination.write(initial)
    for block in iter(lambda: stream.read(1024 * 1024), b''):
        sha256.update(block)
        if destination is not None:
            destination.write(block)
    return sha256.hexdigest()


def bundle_header(data, revision, branch):
    expected = f'# v2 git bundle\n{revision} refs/heads/{branch}\n\nPACK'.encode('ascii')
    actual = data.read(len(expected))
    if actual != expected:
        raise InvalidRelease('Repository bundle does not match the declared branch and revision')
    return actual


def check_staging_space(staging, files, directories, manifest_size):
    filesystem = os.statvfs(staging)
    block_size = filesystem.f_frsize
    sizes = [manifest_size, *(item['bytes'] for item in files.values())]
    required_blocks = len(directories) + sum((size + block_size - 1) // block_size for size in sizes)
    if required_blocks > filesystem.f_bavail:
        required = required_blocks * block_size
        available = filesystem.f_bavail * block_size
        raise InvalidRelease(f'Release staging needs {required} bytes but only {available} bytes are available')


def layout_tools():
    path = Path(__file__).resolve().parent.parent / 'host/whaledeck-layout-compatibility.py'
    specification = importlib.util.spec_from_file_location('layout_compatibility', path)
    module = importlib.util.module_from_spec(specification); specification.loader.exec_module(module)
    return module


def resource_tools():
    path = Path(__file__).with_name('resource-plan.py')
    specification = importlib.util.spec_from_file_location('installer_resource_plan', path)
    module = importlib.util.module_from_spec(specification); specification.loader.exec_module(module)
    return module


def check_payload(stream, staging=None, platform=None):
    with tarfile.open(fileobj=stream, mode='r|') as archive:
        entry = archive.next()
        if entry is None or entry.name != MANIFEST or not 0 < entry.size <= MAX_MANIFEST_BYTES:
            raise InvalidRelease('The release manifest must be the first archive member')
        with content(archive, entry) as data:
            metadata = data.read()
            manifest = parse_manifest(metadata)
        if platform is not None and manifest['platform'] != platform:
            raise InvalidRelease('Release platform does not match this host')
        files = manifest['files']
        directories = {path.as_posix() for name in files for path in PurePosixPath(name).parents if path.as_posix() != '.'}
        if staging is not None:
            check_staging_space(staging, files, directories, len(metadata))
            with (staging / MANIFEST).open('xb') as output:
                output.write(metadata)
        runtime_lock = None
        purchase_metadata = None
        purchase_source = None
        seen = set()
        while (entry := archive.next()) is not None:
            name = entry.name
            if name in seen:
                raise InvalidRelease('Duplicate release archive member')
            seen.add(name)
            if entry.isdir() and name in directories and entry.size == 0 and not entry.pax_headers:
                continue
            item = files.get(name)
            if item is None or entry.size != item['bytes']:
                raise InvalidRelease('Unexpected release archive member or size')
            with content(archive, entry) as data:
                initial = b''
                if name in REPOSITORIES:
                    revision, branch = REPOSITORIES[name]
                    initial = bundle_header(data, manifest[revision], branch)
                if name == RUNTIME_LOCK:
                    runtime_lock = data.read()
                    initial = runtime_lock
                if name in (LAYOUT_CONTRACT, DATABASE_LAYOUT_CONTRACT):
                    if entry.size > 4096: raise InvalidRelease('Layout contract exceeds the size limit')
                    initial = data.read()
                    database_layout = name == DATABASE_LAYOUT_CONTRACT
                    try: layout_tools().contract(initial, revision=manifest['database' if database_layout else 'source'], database=database_layout)
                    except (ValueError, TypeError, KeyError): raise InvalidRelease('Invalid release layout contract') from None
                if name == RESOURCE_CONTRACT:
                    if entry.size > 4096: raise InvalidRelease('Resource contract exceeds the size limit')
                    initial = data.read()
                    try: resource_tools().contract(initial, manifest['source'], manifest['database'])
                    except (ValueError, TypeError, KeyError, OSError): raise InvalidRelease('Invalid release resource contract') from None
                if name == EXAMPLE_LOCK:
                    initial = data.read()
                    check_site_examples(initial, files)
                if name == PURCHASE_METADATA:
                    purchase_metadata = data.read()
                    initial = purchase_metadata
                if name == PURCHASE_SOURCE:
                    initial = data.read()
                    purchase_source = check_purchase_source(initial)
                if staging is None:
                    actual = digest(data, initial)
                else:
                    path = staging / name
                    path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
                    with path.open('xb') as output:
                        actual = digest(data, initial, output)
                if actual != item['sha256']:
                    raise InvalidRelease('Release file checksum mismatch')
        if not files.keys() <= seen:
            raise InvalidRelease('Release archive is missing a declared file')
        check_runtime_lock(runtime_lock, {name for name in files if RUNTIME_FILE.fullmatch(name)})
        if PURCHASE_FILES.intersection(files):
            check_purchase_metadata(purchase_metadata, purchase_source, files)
        end = archive.offset
    stream.seek(end)
    # The two end blocks can cross a record boundary. A writer may then
    # pad to the end of that record, leaving up to one extra block.
    maximum_padding = tarfile.RECORDSIZE + tarfile.BLOCKSIZE
    padding = stream.read(maximum_padding + 1)
    if (not 2 * tarfile.BLOCKSIZE <= len(padding) <= maximum_padding
            or len(padding) % tarfile.BLOCKSIZE or padding.strip(b'\0')):
        raise InvalidRelease('Invalid release archive terminator')
    return manifest


def file_version(stream):
    info = os.fstat(stream.fileno())
    if not stat.S_ISREG(info.st_mode) or not 0 < info.st_size <= MAX_ARCHIVE_BYTES:
        raise InvalidRelease('Expected a regular release archive within the size limit')
    return info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns


def verify(path, expected, staging=None, platform=None):
    if not SHA256.fullmatch(expected):
        raise InvalidRelease('Expected a lowercase SHA-256 checksum for the release archive')
    fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW | os.O_CLOEXEC)
    with os.fdopen(fd, 'rb') as stream:
        version = file_version(stream)
        if digest(stream) != expected or file_version(stream) != version:
            raise InvalidRelease('Release archive checksum mismatch')
        stream.seek(0)
        manifest = check_payload(stream, staging, platform)
        if file_version(stream) != version:
            raise InvalidRelease('Release archive changed during verification')
    return manifest


def stage_release(archive, expected, directory, platform=None):
    staging = Path(tempfile.mkdtemp(prefix='whaledeck-release-', dir=directory))
    try:
        manifest = verify(archive, expected, staging, platform)
        return staging, manifest
    except BaseException:
        shutil.rmtree(staging)
        raise


@contextlib.contextmanager
def payload_file(root, name):
    parts = PurePosixPath(name).parts
    directory_flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
    with contextlib.ExitStack() as stack:
        parent = root
        for part in parts[:-1]:
            parent = os.open(part, directory_flags, dir_fd=parent)
            stack.callback(os.close, parent)
        fd = os.open(parts[-1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=parent)
        with os.fdopen(fd, 'rb') as data:
            yield data


def create_release(staging, destination, platform, source, database, purchase=None, source_repository=None, database_repository=None):
    names = set()
    for directory, subdirectories, filenames in os.walk(staging):
        for name in filenames:
            relative = (Path(directory) / name).relative_to(staging).as_posix()
            if not valid_name(relative) or len(names) >= MAX_FILES:
                raise InvalidRelease('Unexpected file in release staging')
            names.add(relative)
        for name in subdirectories:
            if (Path(directory) / name).is_symlink():
                raise InvalidRelease('Linked directory in release staging')
    if not REQUIRED <= names:
        raise InvalidRelease('Incomplete release staging directory')

    generated = {}
    if EXAMPLE_LOCK in names:
        raise InvalidRelease('The site catalog must come from the source revision')
    if EXAMPLE_FILES.intersection(names):
        if source_repository is None:
            raise InvalidRelease('Site examples require the pinned source repository')
        catalog = site_example_catalog(source_repository, source)
        if catalog is None:
            raise InvalidRelease('The source revision does not define any site examples')
        generated[EXAMPLE_LOCK] = catalog
        names.add(EXAMPLE_LOCK)
    elif purchase is not None and source_repository is not None and site_example_catalog(source_repository, source) is not None:
        raise InvalidRelease('Full application releases must include all three site examples')
    if source_repository is not None:
        try:
            declaration = resource_tools().declaration(source_repository, source, database_repository, database)
        except (ValueError, OSError, TypeError, KeyError, subprocess.SubprocessError):
            raise InvalidRelease('Cannot verify the resource profile declaration') from None
        if declaration is not None:
            if RESOURCE_CONTRACT in names: raise InvalidRelease('Supply exactly one resource profile contract source')
            generated[RESOURCE_CONTRACT] = json.dumps(declaration, sort_keys=True).encode()
            names.add(RESOURCE_CONTRACT)
    if source_repository is not None:
        if LAYOUT_CONTRACT in names: raise InvalidRelease('Supply exactly one layout contract source')
        try:
            declaration = layout_tools().source_contract(source_repository, source)
            if declaration is None: raise InvalidRelease('The source revision has no layout declaration')
        except (ValueError, OSError, TypeError, subprocess.SubprocessError): raise InvalidRelease('Cannot verify the source layout declaration') from None
        generated[LAYOUT_CONTRACT] = json.dumps({**declaration, 'sourceRevision': source}, sort_keys=True).encode()
        names.add(LAYOUT_CONTRACT)

    if database_repository is not None:
        if DATABASE_LAYOUT_CONTRACT in names: raise InvalidRelease('Supply exactly one database layout contract source')
        try:
            declaration = layout_tools().source_contract(database_repository, database, database=True)
            if declaration is None: raise InvalidRelease('The database revision has no storage layout declaration')
        except (ValueError, OSError, TypeError, subprocess.SubprocessError): raise InvalidRelease('Cannot verify the database layout declaration') from None
        generated[DATABASE_LAYOUT_CONTRACT] = json.dumps({**declaration, 'databaseRevision': database}, sort_keys=True).encode()
        names.add(DATABASE_LAYOUT_CONTRACT)

    if purchase is not None:
        additional = set()
        for directory, subdirectories, filenames in os.walk(purchase):
            if any((Path(directory) / name).is_symlink() for name in subdirectories):
                raise InvalidRelease('Linked purchase payload directory')
            additional.update((Path(directory) / name).relative_to(purchase).as_posix() for name in filenames)
        if additional != PURCHASE_FILES or names.intersection(PURCHASE_FILES) or len(names) + len(additional) > MAX_FILES:
            raise InvalidRelease('Supply exactly one complete purchase application payload')
        names.update(additional)

    root = os.open(staging, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    purchase_root = None
    try:
        if purchase is not None:
            purchase_root = os.open(purchase, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
        def selected_root(name):
            return purchase_root if purchase_root is not None and name in PURCHASE_FILES else root

        if PURCHASE_METADATA in names and source_repository is not None:
            with payload_file(selected_root(PURCHASE_METADATA), PURCHASE_METADATA) as data:
                check_purchase_definition(source_repository, source, data.read(1024 * 1024 + 1))

        files, versions = {}, {}
        for name in sorted(names):
            if name in generated:
                raw = generated[name]
                files[name] = {'bytes': len(raw), 'sha256': hashlib.sha256(raw).hexdigest()}
                continue
            with payload_file(selected_root(name), name) as data:
                version = file_version(data)
                if name in (LAYOUT_CONTRACT, DATABASE_LAYOUT_CONTRACT):
                    if version[2] > 4096: raise InvalidRelease('Layout contract exceeds the size limit')
                    database_layout = name == DATABASE_LAYOUT_CONTRACT
                    try: layout_tools().contract(data.read(4097), revision=database if database_layout else source, database=database_layout)
                    except (ValueError, TypeError, KeyError): raise InvalidRelease('Invalid release layout contract') from None
                    data.seek(0)
                if name == RESOURCE_CONTRACT:
                    if version[2] > 4096: raise InvalidRelease('Resource contract exceeds the size limit')
                    try: resource_tools().contract(data.read(4097), source, database)
                    except (ValueError, TypeError, KeyError, OSError): raise InvalidRelease('Invalid release resource contract') from None
                    data.seek(0)
                files[name] = {'bytes': version[2], 'sha256': digest(data)}
                if file_version(data) != version:
                    raise InvalidRelease('Release input changed during hashing')
                versions[name] = version

        if EXAMPLE_LOCK in generated:
            check_site_examples(generated[EXAMPLE_LOCK], files)
        manifest = {'schemaVersion': 1, 'platform': platform, 'source': source, 'database': database, 'files': files}
        metadata = json.dumps(manifest, ensure_ascii=True, separators=(',', ':'), sort_keys=True).encode('utf-8')
        if len(metadata) > MAX_MANIFEST_BYTES:
            raise InvalidRelease('Release file manifest exceeds the size limit')
        parse_manifest(metadata)
        with tempfile.NamedTemporaryFile(prefix='.whaledeck-release-', dir=destination.parent) as staging_archive:
            with tarfile.open(fileobj=staging_archive, mode='w', format=tarfile.USTAR_FORMAT) as archive:
                entry = tarfile.TarInfo(MANIFEST)
                entry.size = len(metadata)
                archive.addfile(entry, io.BytesIO(metadata))
                for name, item in files.items():
                    if name in generated:
                        entry = tarfile.TarInfo(name); entry.size = len(generated[name])
                        archive.addfile(entry, io.BytesIO(generated[name]))
                        continue
                    with payload_file(selected_root(name), name) as data:
                        if file_version(data) != versions[name]:
                            raise InvalidRelease('Release input changed before packaging')
                        entry = tarfile.TarInfo(name)
                        entry.size = item['bytes']
                        archive.addfile(entry, data)
                        if file_version(data) != versions[name]:
                            raise InvalidRelease('Release input changed during packaging')
            staging_archive.flush()
            os.fsync(staging_archive.fileno())
            staging_archive.seek(0)
            version = file_version(staging_archive)
            result = digest(staging_archive)
            staging_archive.seek(0)
            check_payload(staging_archive)
            if file_version(staging_archive) != version:
                raise InvalidRelease('Release archive changed during packaging')
            try:
                os.link(staging_archive.name, destination, follow_symlinks=False)
            except FileExistsError as error:
                raise InvalidRelease('Release destination already exists') from error
        return result
    finally:
        if purchase_root is not None:
            os.close(purchase_root)
        os.close(root)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='action', required=True)
    verify_command = commands.add_parser('verify')
    verify_command.add_argument('archive')
    verify_command.add_argument('--sha256', required=True, help='SHA-256 of the complete release archive')
    stage = commands.add_parser('stage', help='Verify and extract a release into a new private directory')
    stage.add_argument('archive')
    stage.add_argument('--sha256', required=True)
    stage.add_argument('--directory', required=True, type=Path)
    stage.add_argument('--platform', nargs=3, metavar=('DISTRIBUTION', 'VERSION', 'ARCHITECTURE'))
    create = commands.add_parser('create', help='Package a prepared release and calculate its complete checksum')
    create.add_argument('staging', type=Path)
    create.add_argument('archive', type=Path)
    create.add_argument('--distribution', choices=('ubuntu', 'debian'), required=True)
    create.add_argument('--version', required=True)
    create.add_argument('--architecture', choices=('amd64', 'arm64'), required=True)
    create.add_argument('--source', required=True)
    create.add_argument('--source-repository', type=Path, help='Generate the layout declaration from the immutable source revision')
    create.add_argument('--database', required=True)
    create.add_argument('--database-repository', type=Path, help='Generate the storage declaration from the immutable database revision')
    create.add_argument('--purchase-payload', type=Path, help='Complete prepared purchase application payload')
    args = parser.parse_args()
    os.umask(0o077)
    try:
        if args.action == 'create':
            platform = {'distribution': args.distribution, 'version': args.version, 'architecture': args.architecture}
            print(create_release(args.staging, args.archive, platform, args.source, args.database, args.purchase_payload, args.source_repository, args.database_repository))
            return 0
        if args.action == 'stage':
            platform = dict(zip(('distribution', 'version', 'architecture'), args.platform)) if args.platform else None
            path, manifest = stage_release(args.archive, args.sha256, args.directory, platform)
            print(json.dumps({'directory': str(path.resolve()), 'release': manifest}, separators=(',', ':')))
            return 0
        manifest = verify(args.archive, args.sha256)
    except InvalidRelease as error:
        print(f'Whale Deck release verification failed: {error}.', file=sys.stderr)
        return 2
    except (OSError, ValueError, tarfile.TarError):
        print('Whale Deck release verification failed: archive is unreadable or malformed.', file=sys.stderr)
        return 2
    print(json.dumps({'platform': manifest['platform'], 'source': manifest['source'],
                      'database': manifest['database'], 'verifiedFiles': len(manifest['files'])}, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    sys.exit(main())
