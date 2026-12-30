#!/usr/bin/env python3
"""Read-only, version-bound resource planning for independent local installs."""
import sys
sys.dont_write_bytecode = True

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import subprocess

HERE = Path(__file__).resolve().parent
PROFILE_NAMES = ('legacy', 'compact')
SOURCE_SUPPORT = 'deploy/install/resource-profile-support.json'
RELEASE_SUPPORT = 'capabilities/resource-profiles.json'
DB_MARKER = 'DATABASE_PLATFORM_RESOURCE_PROFILE'
CORE_MARKER = 'WHALEDECK_RESOURCE_PROFILE'
SELECTOR = 'WHALEDECK_INSTALL_RESOURCE_PROFILE'
DB_SELECTOR = 'DATABASE_PLATFORM_INSTALL_RESOURCE_PROFILE'
REVISION = re.compile(r'[a-f0-9]{40}\Z')


class Rejected(ValueError):
    pass


def require(value, code='INSTALL_RESOURCE_REJECTED'):
    if not value:
        raise Rejected(code)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, 'INSTALL_RESOURCE_DUPLICATE_KEY')
        result[key] = value
    return result


def local_module(path, name, *, expected=None):
    with path.open('rb') as stream:
        raw = stream.read(131073)
    require(0 < len(raw) <= 131072, 'INSTALL_RESOURCE_READER_INVALID')
    require(expected is None or hashlib.sha256(raw).hexdigest() == expected,
            'INSTALL_RESOURCE_READER_INVALID')
    spec = importlib.util.spec_from_loader(name, loader=None, origin=str(path))
    module = importlib.util.module_from_spec(spec); module.__file__ = str(path)
    exec(compile(raw, str(path), 'exec'), module.__dict__)
    return module


def tools():
    host = local_module(HERE / 'validate-host.py', 'resource_host')
    storage = local_module(HERE / 'storage-plan.py', 'resource_storage').reader()
    with (HERE / 'resource-profiles.json').open('rb') as stream:
        raw = stream.read(65537)
    require(0 < len(raw) <= 65536, 'INSTALL_RESOURCE_PROFILES_INVALID')
    metadata = json.loads(raw, object_pairs_hook=unique)
    require(set(metadata) == {'schemaVersion','repository','revision','reader','databaseFiles','legacyMariaBuffer','profiles'}
            and type(metadata['schemaVersion']) is int and metadata['schemaVersion'] == 1
            and metadata['repository'] == 'https://github.com/leng125172-code/database-platform'
            and isinstance(metadata['revision'], str) and REVISION.fullmatch(metadata['revision'])
            and set(metadata['reader']) == {'sourcePath','sha256'}
            and metadata['reader']['sourcePath'] == 'bootstrap/resource-tuning.py', 'INSTALL_RESOURCE_PROFILES_INVALID')
    files = metadata['databaseFiles']
    require(isinstance(files, dict) and 1 <= len(files) <= 64
            and all(re.fullmatch(r'(?:[A-Za-z0-9._-]+/){0,4}[A-Za-z0-9._-]+', name)
                    and '..' not in name.split('/') and isinstance(digest, str)
                    and re.fullmatch(r'[a-f0-9]{64}', digest) for name, digest in files.items())
            and files.get('bootstrap/resource-tuning.py') == metadata['reader']['sha256'],
            'INSTALL_RESOURCE_PROFILES_INVALID')
    cache = local_module(HERE / 'database-resource-reader.py', 'resource_database', expected=metadata['reader']['sha256'])
    cache.reader = lambda: storage.read_file
    cache.maria_memory(metadata['legacyMariaBuffer'])
    require(set(metadata['profiles']) == set(PROFILE_NAMES), 'INSTALL_RESOURCE_PROFILES_INVALID')
    database_keys = cache.KEYS | {name + '_CPU_LIMIT' for name in cache.ENGINES.values()}
    identity_keys = {name + suffix for name in host.IDENTITY for suffix in ['_CPU_LIMIT','_MEMORY_LIMIT']}
    core_keys = {name + suffix for name in host.CORE_SETTINGS for suffix in ['_CPU_LIMIT','_MEMORY_LIMIT']}
    for profile in metadata['profiles'].values():
        require(set(profile) == {'database','identity','core'}, 'INSTALL_RESOURCE_PROFILES_INVALID')
        for kind, keys in [('database', database_keys),('identity', identity_keys),('core', core_keys)]:
            values = profile[kind]
            required = keys - ({'MARIADB_INNODB_BUFFER_POOL_SIZE'} if kind == 'database' else set())
            require(isinstance(values, dict) and required <= values.keys() <= keys
                    and all(isinstance(value, str) and 0 < len(value) <= 64 and value.isascii()
                            and '\n' not in value and '\r' not in value for value in values.values()),
                    'INSTALL_RESOURCE_PROFILES_INVALID')
    return host, storage, cache, metadata


def canonical(path):
    path = Path(path)
    require(path.is_absolute() and str(path) == str(path.resolve(strict=False)), 'INSTALL_RESOURCE_REPOSITORY_ALIAS')
    require(not os.path.lexists(path) or path.is_dir(), 'INSTALL_RESOURCE_REPOSITORY_INVALID')
    return path


def read(storage, repository, relative, *, public=False):
    owners = {0, repository.stat().st_uid} if repository.exists() else {0}
    try:
        return storage.read_file(repository / relative, owners, public=public)
    except (ValueError, OSError):
        raise Rejected('INSTALL_RESOURCE_FILE_UNSAFE') from None


def marker(host, raw, key):
    value = host.budget_lines(raw, {key}).get(key, 'legacy')
    require(value in PROFILE_NAMES, 'INSTALL_RESOURCE_MARKER_INVALID')
    return value


def plan(database, source, requested=None, *, environment=None, dependencies_only=False):
    host, storage, cache, metadata = tools()
    database, source = canonical(database), canonical(source)
    exported = dict(os.environ if environment is None else environment)
    requested = requested if requested is not None else exported.get(SELECTOR) or None
    require(requested is None or requested in PROFILE_NAMES, 'INSTALL_RESOURCE_PROFILE_UNKNOWN')
    private = read(storage, database, '.env')
    images = read(storage, database, '.images.env', public=True)
    identity = read(storage, database, 'authentik/.env')
    core = None if dependencies_only else read(storage, source, '.env')
    require((private is None) == (images is None), 'INSTALL_RESOURCE_PRIVATE_PAIR_INCOMPLETE')
    selected = marker(host, private, DB_MARKER) if private is not None else requested or 'legacy'
    require(requested is None or requested == selected, 'INSTALL_RESOURCE_EXISTING_PROFILE_CONFLICT')
    require(not exported.get(DB_SELECTOR) or exported[DB_SELECTOR] == selected, 'INSTALL_RESOURCE_SELECTOR_CONFLICT')
    for raw, key in [(identity, DB_MARKER),(core, CORE_MARKER)]:
        require(raw is None or marker(host, raw, key) == selected, 'INSTALL_RESOURCE_COMPONENT_PROFILE_CONFLICT')
    assignments = {DB_SELECTOR: selected}
    if core is None and not dependencies_only:
        assignments[CORE_MARKER] = selected
    resources = {}
    sources = {}
    for kind, repository, relative, raw, defaults in [
            ('database', database, '.env.example', private, host.DATABASE),
            ('identity', database / 'authentik', '.env.example', identity, host.IDENTITY),
            ('core', source, '.env.example', core, host.CORE_SETTINGS)]:
        if kind == 'core' and dependencies_only:
            continue
        values = dict(metadata['profiles']['legacy'][kind])
        keys = set(metadata['profiles']['compact'][kind])
        fresh = raw is None
        if fresh and selected == 'compact':
            values = dict(metadata['profiles']['compact'][kind])
            for key, value in values.items():
                require(key not in exported or exported[key] == value, 'INSTALL_RESOURCE_FRESH_EXPORT_CONFLICT')
            assignments.update(values)
            sources[kind] = 'fresh-compact-template'
        else:
            if raw is None:
                raw = read(storage, repository, relative, public=True)
                sources[kind] = 'source-defaults' if raw is not None else 'bundled-defaults'
            else:
                sources[kind] = 'existing-private-settings'
            if raw is not None:
                parsed = host.budget_lines(raw, keys)
                outer = {name + suffix for name in defaults for suffix in ['_CPU_LIMIT','_MEMORY_LIMIT']}
                required = outer | (cache.REQUIRED if kind == 'database' else set())
                require(kind == 'core' or required <= parsed.keys(), 'INSTALL_RESOURCE_SETTINGS_INCOMPLETE')
                values.update(parsed)
        for key in keys:
            if key in exported:
                if fresh and kind == 'database':
                    require(exported[key] == values.get(key), 'INSTALL_RESOURCE_FRESH_EXPORT_CONFLICT')
                # Authentik's start path sources its private env before Compose.
                # Refuse a contrary export instead of reporting an unused limit.
                require(kind != 'identity' or exported[key] == values[key],
                        'INSTALL_RESOURCE_IDENTITY_EXPORT_CONFLICT')
                values[key] = exported[key]
        for name, pair in defaults.items():
            cpu_key, memory_key = name + '_CPU_LIMIT', name + '_MEMORY_LIMIT'
            if kind == 'core':
                values[cpu_key] = values[cpu_key] or pair[0]
                values[memory_key] = values[memory_key] or pair[1]
            resource_name = name.removeprefix('WHALEDECK_').lower() if kind == 'core' else name
            resources[resource_name] = {'cpuLimit': str(host.cpu(values[cpu_key])),
                                        'memoryLimitBytes': host.memory(values[memory_key])}
        if kind == 'database':
            for key, fallback in cache.DEFAULTS.items():
                values[key] = values.get(key) or fallback
            maria_source = 'explicit-setting' if values.get('MARIADB_INNODB_BUFFER_POOL_SIZE') else 'existing-option-file'
            if not values.get('MARIADB_INNODB_BUFFER_POOL_SIZE') and not database.exists():
                values['MARIADB_INNODB_BUFFER_POOL_SIZE'] = metadata['legacyMariaBuffer']
                maria_source = 'bundled-legacy-option-file-default'
            try:
                caches = cache.validate(values, repository=database)
            except cache.Rejected as error:
                # Only legacy MariaDB reads a file during engine validation.
                if maria_source == 'existing-option-file' and str(error) == 'DB_RESOURCE_FILE_UNSAFE':
                    raise Rejected('INSTALL_RESOURCE_MARIADB_CONFIG_UNSAFE') from None
                raise
            caches['mariaConfigSource'] = maria_source
    return {'schemaVersion':1, 'profile':selected, 'sources':sources, 'resources':resources,
            'engineCaches':caches, 'environment':assignments,
            'existingPrivateSettingsRewritten':False, 'minimumHostMemoryEstablished':False,
            'wholePlatformInstallationProven':False}


def layout_tools():
    return local_module(HERE.parent / 'host/whaledeck-layout-compatibility.py', 'resource_layout')


def git_blob(repository, revision, name, *, optional=False):
    require(isinstance(revision, str) and REVISION.fullmatch(revision), 'INSTALL_RESOURCE_REVISION_INVALID')
    layout = layout_tools(); repository = canonical(repository)
    kind = layout.git(repository, 'cat-file', '-t', revision)
    require(kind.returncode == 0 and kind.stdout == b'commit\n', 'INSTALL_RESOURCE_SOURCE_INVALID')
    row = layout.git(repository, 'ls-tree', revision, '--', name)
    require(row.returncode == 0, 'INSTALL_RESOURCE_SOURCE_UNAVAILABLE')
    if not row.stdout and optional:
        return None
    match = re.fullmatch(rb'100(?:644|755) blob ([a-f0-9]{40})\t' + re.escape(name.encode()) + rb'\n', row.stdout)
    require(match is not None, 'INSTALL_RESOURCE_SOURCE_INVALID')
    oid = match[1].decode()
    size = layout.git(repository, 'cat-file', '-s', oid)
    require(size.returncode == 0 and re.fullmatch(rb'[0-9]{1,6}\n', size.stdout)
            and 0 < int(size.stdout) <= 131072, 'INSTALL_RESOURCE_SOURCE_INVALID')
    blob = layout.git(repository, 'cat-file', 'blob', oid)
    require(blob.returncode == 0 and len(blob.stdout) == int(size.stdout), 'INSTALL_RESOURCE_SOURCE_INVALID')
    return blob.stdout


def source_support(repository, revision):
    raw = git_blob(repository, revision, SOURCE_SUPPORT, optional=True)
    if raw is None:
        return False
    value = json.loads(raw, object_pairs_hook=unique)
    require(value == {'schemaVersion':1,'resourceProfileVersions':[1]}
            and type(value['schemaVersion']) is int and type(value['resourceProfileVersions'][0]) is int,
            'INSTALL_RESOURCE_SOURCE_CONTRACT_INVALID')
    return True


def database_support(repository, revision):
    metadata = tools()[3]
    for name, digest in metadata['databaseFiles'].items():
        require(hashlib.sha256(git_blob(repository, revision, name)).hexdigest() == digest,
                'INSTALL_RESOURCE_DATABASE_CONTRACT_MISMATCH')
    return True


def contract(raw, source, database):
    require(len(raw) <= 4096 and REVISION.fullmatch(source) and REVISION.fullmatch(database),
            'INSTALL_RESOURCE_RELEASE_CONTRACT_INVALID')
    value = json.loads(raw, object_pairs_hook=unique)
    metadata = tools()[3]
    digest = hashlib.sha256(json.dumps(metadata['databaseFiles'], sort_keys=True, separators=(',',':')).encode()).hexdigest()
    require(value == {'schemaVersion':1,'resourceProfileVersions':[1], 'sourceRevision':source,
                      'databaseRevision':database, 'databaseContractSha256':digest}
            and type(value['schemaVersion']) is int and type(value['resourceProfileVersions'][0]) is int,
            'INSTALL_RESOURCE_RELEASE_CONTRACT_INVALID')
    return value


def declaration(source_repository, source_revision, database_repository, database_revision):
    if not source_support(source_repository, source_revision):
        return None
    require(database_repository is not None, 'INSTALL_RESOURCE_DATABASE_SOURCE_REQUIRED')
    database_support(database_repository, database_revision)
    metadata = tools()[3]
    value = {'schemaVersion':1,'resourceProfileVersions':[1], 'sourceRevision':source_revision,
             'databaseRevision':database_revision,
             'databaseContractSha256':hashlib.sha256(json.dumps(metadata['databaseFiles'],sort_keys=True,separators=(',',':')).encode()).hexdigest()}
    return contract(json.dumps(value).encode(), source_revision, database_revision)


def fresh_host_report(host, profiles, facts):
    """Compare bundled defaults only. Existing installs need their private settings checked separately."""
    results = {}
    for name in PROFILE_NAMES:
        profile = profiles[name]
        database, _ = host.limits(None, host.DATABASE, environment=profile['database'])
        identity, _ = host.limits(None, host.IDENTITY, environment=profile['identity'])
        core, _ = host.core_limits(environment=profile['core'])
        services = {**database, **identity, **core}
        try:
            report = host.check(facts, services)
        except host.Rejected as error:
            if str(error) != 'HOST_CONTAINER_CPU_LIMIT_EXCEEDS_HOST':
                raise
            results[name] = {'cpuFits': False, 'reason': str(error)}
        else:
            results[name] = {'cpuFits': True, 'configuredMemoryCeilingsBytes': report['configuredMemoryCeilingsBytes'],
                             'memoryCeilingsExceedPhysical': report['memoryCeilingsExceedPhysical']}
        results[name]['largestConfiguredCpuLimit'] = str(max(host.cpu(v['cpuLimit']) for v in services.values()))
    return {'schemaVersion': 1, 'scope': 'fresh-install-hardware-only', 'profiles': results,
            'architecture': facts['architecture'], 'avx': 'avx' in facts['cpuFlags'],
            'logicalProcessors': facts['logicalProcessors'], 'memoryTotalBytes': facts['memoryTotalBytes'],
            'memoryAvailableBytes': facts['memoryAvailableBytes'], 'minimumMemoryEstablished': False,
            'dockerChecked': False, 'storageChecked': False, 'wholePlatformInstallationProven': False}


def release_target(architecture):
    # Match release-install.sh without sourcing shell code in a read-only check.
    try:
        raw = Path('/etc/os-release').read_text(encoding='utf-8')
    except (OSError, UnicodeError):
        raise Rejected('HOST_OS_RELEASE_INVALID') from None
    fields = {}
    for line in raw.splitlines():
        key, _, value = line.partition('=')
        if key not in ('ID', 'VERSION_ID'):
            continue
        require(key not in fields, 'HOST_OS_RELEASE_INVALID')
        if len(value) >= 2 and value[0] in ('"', "'") and value[-1] == value[0]:
            value = value[1:-1]
        fields[key] = value
    require(fields.get('ID') in ('ubuntu', 'debian'), 'HOST_DISTRIBUTION_UNSUPPORTED')
    require(re.fullmatch(r'[0-9]{1,2}(?:\.[0-9]{1,2})?', fields.get('VERSION_ID', '')),
            'HOST_OS_RELEASE_INVALID')
    try:
        package_arch = subprocess.run(['/usr/bin/dpkg', '--print-architecture'], check=True,
                                      capture_output=True, timeout=5, env={'LC_ALL': 'C'}).stdout.strip()
    except (OSError, subprocess.SubprocessError):
        raise Rejected('HOST_PACKAGE_ARCH_UNAVAILABLE') from None
    require(package_arch == b'amd64' and architecture == 'amd64', 'HOST_PACKAGE_ARCH_MISMATCH')
    return {'distribution': fields['ID'], 'version': fields['VERSION_ID'], 'architecture': architecture}


def main():
    if sys.argv[1:] == ['check-host']:
        host, db, _, metadata = tools()
        try:
            report = fresh_host_report(host, metadata['profiles'], host.observe())
            report['releaseTarget'] = release_target(report['architecture'])
            storage = local_module(HERE / 'storage-plan.py', 'resource_storage')
            report['defaultStorage'] = storage.default_capacity(db)
            report['scope'] = 'fresh-install-platform-and-hardware'
        except (host.Rejected, Rejected) as error:
            hints = {
                'HOST_OS_RELEASE_INVALID': 'Check ID and VERSION_ID in /etc/os-release.',
                'HOST_DISTRIBUTION_UNSUPPORTED': 'Release installation requires Ubuntu or Debian.',
                'HOST_PACKAGE_ARCH_UNAVAILABLE': 'Check that dpkg --print-architecture works.',
                'HOST_PACKAGE_ARCH_MISMATCH': 'The bundled release requires amd64 packages on an amd64 host.',
                'HOST_LINUX_REQUIRED': 'Run this check on Linux.',
                'HOST_SYSTEMD_REQUIRED': 'Run on the host with systemd as PID 1.',
                'HOST_AMD64_REQUIRED': 'The bundled database images require Linux amd64.',
                'HOST_AVX_REQUIRED': 'MongoDB requires AVX. Check the CPU flags exposed to the guest.',
            }
            if str(error) not in hints:
                raise
            print(str(error), hints[str(error)], file=sys.stderr)
            sys.exit(1)
        print(json.dumps(report, sort_keys=True, separators=(',', ':')))
        if not any(item['cpuFits'] for item in report['profiles'].values()):
            sys.exit(1)
        return

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('operation', choices=('plan','environment','source-check','database-check','release-check'))
    parser.add_argument('--database-repository', type=Path, required=True)
    parser.add_argument('--source-repository', type=Path, required=True)
    parser.add_argument('--profile', choices=PROFILE_NAMES)
    parser.add_argument('--dependencies-only', action='store_true')
    parser.add_argument('--revision')
    parser.add_argument('--database-revision')
    parser.add_argument('--release-root', type=Path)
    args = parser.parse_args()
    report = plan(args.database_repository, args.source_repository, args.profile, dependencies_only=args.dependencies_only)
    if args.operation == 'environment':
        for key, value in sorted(report['environment'].items()):
            print(key + '\t' + value)
    elif args.operation == 'source-check' and report['profile'] == 'compact':
        require(source_support(args.source_repository, args.revision), 'INSTALL_RESOURCE_SOURCE_SUPPORT_REQUIRED')
    elif args.operation == 'database-check' and report['profile'] == 'compact':
        database_support(args.database_repository, args.revision)
    elif args.operation == 'release-check' and report['profile'] == 'compact':
        require(args.release_root is not None, 'INSTALL_RESOURCE_RELEASE_SUPPORT_REQUIRED')
        raw = read(tools()[1], canonical(args.release_root), RELEASE_SUPPORT, public=True)
        require(raw is not None, 'INSTALL_RESOURCE_RELEASE_SUPPORT_REQUIRED')
        contract(raw, args.revision, args.database_revision)
    if args.operation != 'environment':
        print(json.dumps(report, sort_keys=True, separators=(',',':')))


if __name__ == '__main__':
    try:
        main()
    except (ValueError, OSError, KeyError, TypeError) as error:
        code = str(error)
        safe = isinstance(error, ValueError) and re.fullmatch(r'(?:INSTALL_RESOURCE|DB_RESOURCE|HOST_RESOURCE|HOST_CPU|HOST_MEMORY)_[A-Z_]+', code)
        print(code if safe else 'INSTALL_RESOURCE_PREFLIGHT_UNAVAILABLE', file=sys.stderr)
        if code == 'INSTALL_RESOURCE_MARIADB_CONFIG_UNSAFE':
            print('Check mariaDb/config/50-server.cnf in the database repository. Expected a regular file '
                  'owned by root or the repository owner, one link, mode 0600 or 0644. Do not change .env permissions.',
                  file=sys.stderr)
        sys.exit(1)
