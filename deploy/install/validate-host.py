#!/usr/bin/env python3
"""Read-only prerequisites for the complete local Linux/amd64 dependency stack.

CPU quotas are ceilings, not reservations or performance promises. Memory is
reported, not turned into an invented minimum from the sum of those ceilings.
"""
import sys
sys.dont_write_bytecode = True

import argparse
from decimal import Decimal, InvalidOperation
import importlib.util
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess

GIB = 1024**3
# Current pinned database-platform defaults (storage reader revision 92b4bde5).
DATABASE = {
    'MSSQL': ('8', '28g'), 'POSTGRES': ('8', '32g'), 'MARIADB': ('6', '16g'),
    'MONGODB': ('6', '16g'), 'VALKEY': ('4', '6g'), 'VALKEY72': ('2', '4g'),
}
IDENTITY = {'AUTHENTIK_SERVER': ('2', '2g'), 'AUTHENTIK_WORKER': ('2', '2g')}
CORE = {'gateway': ('1', '512m'), 'api': ('2', '2g'), 'worker': ('1', '1g')}
CORE_SETTINGS = {'WHALEDECK_' + name.upper(): pair for name, pair in CORE.items()}
REQUIRED_FLAGS = frozenset({'avx'})  # MongoDB 5+ requires AVX; current image is 7.0.
LOCAL_DOCKER = frozenset({'unix:///var/run/docker.sock', 'unix:///run/docker.sock'})
NUMBER = re.compile(r'(?:0|[1-9][0-9]{0,8})(?:\.[0-9]{1,6})?\Z')
MEMORY = re.compile(r'((?:0|[1-9][0-9]{0,14})(?:\.[0-9]{1,6})?)([kmgt]b?|b)?\Z', re.I)


class Rejected(ValueError):
    pass


def require(condition, code):
    if not condition:
        raise Rejected(code)


def cpu(value):
    require(isinstance(value, str) and NUMBER.fullmatch(value) is not None, 'HOST_CPU_LIMIT_INVALID')
    try:
        result = Decimal(value)
    except InvalidOperation:
        raise Rejected('HOST_CPU_LIMIT_INVALID') from None
    require(0 < result <= 1000000, 'HOST_CPU_LIMIT_INVALID')
    return result


def memory(value):
    match = MEMORY.fullmatch(value) if isinstance(value, str) else None
    require(match is not None, 'HOST_MEMORY_LIMIT_INVALID')
    factor = {'b': 1, 'k': 1024, 'm': 1024**2, 'g': GIB, 't': 1024**4}.get((match[2] or 'b').lower()[0])
    result = Decimal(match[1]) * factor
    require(0 < result < 2**63 and result == int(result), 'HOST_MEMORY_LIMIT_INVALID')
    return int(result)


def reader():
    location = Path(__file__).with_name('storage-plan.py')
    spec = importlib.util.spec_from_file_location('host_storage_plan', location)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
    return module.reader()  # Reuse the exact pinned, FD/metadata checked reader.


def literal(value):
    value = value.strip()
    if value[:1] in ('"', "'"):
        match = re.fullmatch(r'''(['"])([^'"]*)\1(?:\s+\#.*)?''', value)
        require(match is not None, 'HOST_RESOURCE_LITERAL_REQUIRED')
        return match[2]
    return value.split(' #', 1)[0].strip()


def budget_lines(raw, keys):
    """Extract literal resource assignments; never evaluate dotenv or print secrets."""
    found = {}; quote = None
    for line in raw.decode('utf-8').splitlines():
        if quote is not None:
            # Other private settings can be multiline. Resource-looking lines
            # inside such a value must never override the actual Compose limits.
            if re.search(r'(?<!\\)' + re.escape(quote), line): quote = None
            continue
        if not line.strip() or line.lstrip().startswith('#'): continue
        key, separator, value = line.partition('=')
        key = key.strip(); value = value.strip()
        if key in keys:
            require(separator and key not in found, 'HOST_RESOURCE_CONFIGURATION_INVALID')
            found[key] = literal(value)
        elif separator and value[:1] in ('"', "'"):
            if re.search(r'(?<!\\)' + re.escape(value[0]), value[1:]) is None: quote = value[0]
    require(quote is None, 'HOST_RESOURCE_CONFIGURATION_INVALID')
    return found


def limits(repository, defaults, *, read=None, environment=None, optional=False):
    keys = {name + suffix for name in defaults for suffix in ('_CPU_LIMIT', '_MEMORY_LIMIT')}
    values = {name + suffix: pair[index] for name, pair in defaults.items()
              for index, suffix in enumerate(('_CPU_LIMIT', '_MEMORY_LIMIT'))}
    source = 'bundled-defaults'
    if repository is not None and os.path.lexists(repository):
        repository = Path(repository)
        owners = {0, repository.stat().st_uid}
        read = read or reader().read_file
        def checked(name, **options):
            try:
                return read(repository / name, owners, **options)
            except (ValueError, OSError):
                raise Rejected('HOST_RESOURCE_FILE_UNSAFE') from None
        raw = checked('.env')
        if raw is not None:
            parsed = budget_lines(raw, keys)
            require(optional or set(parsed) == keys, 'HOST_RESOURCE_CONFIGURATION_INCOMPLETE')
            values.update(parsed); source = 'existing-private-settings'
        else:
            raw = checked('.env.example', public=True)
            if raw is not None:
                parsed = budget_lines(raw, keys)
                require(optional or set(parsed) == keys, 'HOST_RESOURCE_CONFIGURATION_INCOMPLETE')
                values.update(parsed); source = 'source-defaults'
    exported = os.environ if environment is None else environment
    # Docker Compose gives exported variables priority over --env-file values.
    overridden = False
    for key in keys:
        if key in exported:
            values[key] = exported[key]; overridden = True
    if overridden: source += '+exported-limits'
    if optional:
        # New core Compose parameters use :- fallbacks, including an explicitly
        # empty value. Old private files need no migration or template merge.
        fallback = {name + suffix: pair[index] for name, pair in defaults.items()
                    for index, suffix in enumerate(('_CPU_LIMIT', '_MEMORY_LIMIT'))}
        values = {key: value or fallback[key] for key, value in values.items()}
    return {name: {'cpuLimit': str(cpu(values[name + '_CPU_LIMIT'])),
                   'memoryLimitBytes': memory(values[name + '_MEMORY_LIMIT'])} for name in defaults}, source


def core_limits(repository=None, *, environment=None):
    values, source = limits(repository, CORE_SETTINGS, environment=environment, optional=True)
    return {name: values['WHALEDECK_' + name.upper()] for name in CORE}, source


def architecture(value):
    return {'x86_64': 'amd64', 'amd64': 'amd64', 'aarch64': 'arm64', 'arm64': 'arm64'}.get(value, value)


def observe():
    require(platform.system() == 'Linux', 'HOST_LINUX_REQUIRED')
    require(Path('/proc/1/comm').read_text().strip() == 'systemd', 'HOST_SYSTEMD_REQUIRED')
    count = os.cpu_count()
    require(type(count) is int and count > 0, 'HOST_CPU_FACTS_INVALID')
    blocks = [part for part in Path('/proc/cpuinfo').read_text().split('\n\n') if part.strip()]
    flags = []
    for block in blocks:
        rows = dict(line.split(':', 1) for line in block.splitlines() if ':' in line)
        rows = {key.strip(): value.strip() for key, value in rows.items()}
        if 'processor' in rows:
            flags.append(set(rows.get('flags', '').split()))
    shared = set.intersection(*flags) if flags else set()
    values = dict(line.split(':', 1) for line in Path('/proc/meminfo').read_text().splitlines())
    def kib(key):
        match = re.fullmatch(r'\s*([0-9]+) kB\s*', values.get(key, ''))
        require(match is not None and int(match[1]) > 0, 'HOST_MEMORY_FACTS_INVALID')
        return int(match[1]) * 1024
    return {'architecture': architecture(platform.machine()), 'logicalProcessors': count,
            'cpuFlags': shared, 'memoryTotalBytes': kib('MemTotal'), 'memoryAvailableBytes': kib('MemAvailable')}


def local_docker_info(template, *, run, find, environment):
    env = os.environ if environment is None else environment
    require(not env.get('DOCKER_HOST') or env['DOCKER_HOST'] in LOCAL_DOCKER, 'HOST_LOCAL_DOCKER_REQUIRED')
    if not find('docker'): return None
    # Repeat only read-only discovery. Recheck locality before asking for
    # engine facts again, even when the context succeeded the first time.
    for attempt, timeout in enumerate((8, 20)):
        stage = 'HOST_DOCKER_CONTEXT'
        try:
            context = run(['docker', 'context', 'inspect', '--format', '{{.Endpoints.docker.Host}}'],
                          capture_output=True, text=True, timeout=timeout)
            require(context.returncode == 0 and context.stdout.strip() in LOCAL_DOCKER, 'HOST_LOCAL_DOCKER_REQUIRED')
            stage = 'HOST_DOCKER_INFO'
            result = run(['docker', 'info', '--format', template],
                         capture_output=True, text=True, timeout=timeout)
        except subprocess.TimeoutExpired:
            if attempt:
                raise Rejected(stage + '_TIMEOUT') from None
            print(stage + '_TIMEOUT_RETRY', file=sys.stderr)
            continue
        except (OSError, subprocess.SubprocessError, UnicodeError):
            raise Rejected(stage + '_UNAVAILABLE') from None
        if result.returncode:
            # An initial non-running daemon is allowed during preparation.
            # After a timeout, never turn failure to read its limits into success.
            require(attempt == 0, 'HOST_DOCKER_INFO_UNAVAILABLE')
            return None
        return result.stdout


def docker_facts(*, run=subprocess.run, find=shutil.which, environment=None):
    raw = local_docker_info('{{.NCPU}} {{.MemTotal}} {{.OSType}} {{.Architecture}}',
                            run=run, find=find, environment=environment)
    if raw is None: return None
    require(len(raw) <= 128, 'HOST_DOCKER_FACTS_INVALID')
    fields = raw.split()
    require(len(fields) == 4 and fields[0].isdigit() and fields[1].isdigit() and
            int(fields[0]) > 0 and int(fields[1]) > 0 and fields[2] == 'linux' and
            architecture(fields[3]) == 'amd64', 'HOST_DOCKER_FACTS_INVALID')
    return {'logicalProcessors': int(fields[0]), 'memoryTotalBytes': int(fields[1])}


def check(facts, configured, *, daemon=None):
    require(facts['architecture'] == 'amd64', 'HOST_AMD64_REQUIRED')
    require(REQUIRED_FLAGS <= facts['cpuFlags'], 'HOST_AVX_REQUIRED')
    require(type(facts['logicalProcessors']) is int and facts['logicalProcessors'] > 0, 'HOST_CPU_FACTS_INVALID')
    require(type(facts['memoryTotalBytes']) is int and facts['memoryTotalBytes'] > 0 and
            type(facts['memoryAvailableBytes']) is int and 0 <= facts['memoryAvailableBytes'] <= facts['memoryTotalBytes'],
            'HOST_MEMORY_FACTS_INVALID')
    require(bool(configured), 'HOST_RESOURCE_CONFIGURATION_INVALID')
    available = min(facts['logicalProcessors'], daemon['logicalProcessors']) if daemon else facts['logicalProcessors']
    largest = max(cpu(item['cpuLimit']) for item in configured.values())
    require(largest <= available, 'HOST_CONTAINER_CPU_LIMIT_EXCEEDS_HOST')
    total = sum(item['memoryLimitBytes'] for item in configured.values())
    memory_total = min(facts['memoryTotalBytes'], daemon['memoryTotalBytes']) if daemon else facts['memoryTotalBytes']
    return {'schemaVersion': 1, 'scope': 'architecture-cpu-and-memory-inventory',
            'architecture': 'amd64', 'logicalProcessors': facts['logicalProcessors'],
            'dockerLogicalProcessors': daemon['logicalProcessors'] if daemon else None,
            'largestConfiguredCpuLimit': str(largest), 'requiredCpuFlags': sorted(REQUIRED_FLAGS),
            'memoryTotalBytes': facts['memoryTotalBytes'], 'memoryAvailableBytes': facts['memoryAvailableBytes'],
            'dockerMemoryTotalBytes': daemon['memoryTotalBytes'] if daemon else None,
            'configuredMemoryCeilingsBytes': total, 'memoryCeilingsExceedPhysical': total > memory_total,
            'memoryCeilingsAreReservations': False, 'minimumMemoryEstablished': False,
            'gpuRequiredForCoreServices': False, 'services': configured}


def filesystem_space(db, directory):
    # Read filesystem counters only. Never enumerate image layers or container files.
    root = os.open('/', db.DIR)
    try:
        fd = db.open_directory(root, directory[1:], cross_mount=True, metadata_only=True)
        try:
            space = os.fstatvfs(fd)
            device = os.fstat(fd).st_dev
        finally: os.close(fd)
    finally: os.close(root)
    require(space.f_frsize > 0 and 0 <= space.f_bavail <= space.f_bfree <= space.f_blocks,
            'HOST_DOCKER_SPACE_INVALID')
    used = space.f_blocks - space.f_bfree
    total = used + space.f_bavail
    return device, dict(availableBytes=space.f_bavail * space.f_frsize,
                        usagePercent=(100 * used + total - 1) // total if total else 100,
                        readOnly=bool(space.f_flag & os.ST_RDONLY),
                        freeInodes=space.f_favail if space.f_files > 0 else None)


def docker_storage(*, run=subprocess.run, find=shutil.which, environment=None):
    template = ('{{json .DockerRootDir}}'
                '{{range .DriverStatus}}{{if eq (index . 0) "driver-type"}}'
                '{{if eq (index . 1) "io.containerd.snapshotter.v1"}} containerd{{end}}{{end}}{{end}}')
    raw = local_docker_info(template, run=run, find=find, environment=environment)
    require(raw and len(raw) <= 8192, 'HOST_DOCKER_STORAGE_UNAVAILABLE')
    try:
        path, end = json.JSONDecoder().raw_decode(raw)
    except (ValueError, RecursionError):
        raise Rejected('HOST_DOCKER_STORAGE_INVALID') from None
    driver = raw[end:].strip()
    require(isinstance(path, str) and path.startswith('/') and not path.startswith('//')
            and path != '/' and str(Path(path)) == path and '..' not in Path(path).parts
            and not any(ord(char) < 32 for char in path) and driver in ('', 'containerd'),
            'HOST_DOCKER_STORAGE_INVALID')
    db = reader()
    device, facts = filesystem_space(db, path)
    report = dict(dockerRoot=facts, containerdSnapshotter=bool(driver))
    if driver:
        # Docker does not tell us the configured containerd root. Label only the
        # conventional location and never reject a custom layout on its behalf.
        try:
            other, location = filesystem_space(db, '/var/lib/containerd')
            report['containerdDefaultPath'] = dict(location, sharesDockerFilesystem=other == device)
        except (OSError, ValueError):
            report['containerdDefaultPath'] = None
    return report


def main():
    if sys.argv[1:] == ['docker-storage']:
        report = docker_storage()
        print(json.dumps(report, separators=(',', ':')))
        root = report['dockerRoot']
        if root['readOnly'] or not root['availableBytes'] or root['freeInodes'] == 0:
            raise SystemExit(1)
        return
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--database-repository', type=Path, required=True)
    parser.add_argument('--source-repository', type=Path)
    parser.add_argument('--dependencies-only', action='store_true')
    args = parser.parse_args()
    configured, source = limits(args.database_repository, DATABASE)
    identity, identity_source = limits(args.database_repository / 'authentik', IDENTITY)
    configured.update(identity)
    if not args.dependencies_only:
        core, core_source = core_limits(args.source_repository)
        configured.update(core)
    facts = observe()
    # Refuse unsupported architecture/instructions before even asking Docker.
    check(facts, configured)
    result = check(facts, configured, daemon=docker_facts())
    result.update(databaseLimitSource=source, identityLimitSource=identity_source)
    if not args.dependencies_only:
        result['coreLimitSource'] = core_source
    print(json.dumps(result, separators=(',', ':')))


if __name__ == '__main__':
    try:
        main()
    except (ValueError, OSError, subprocess.SubprocessError, KeyError) as error:
        code = str(error) if isinstance(error, Rejected) else 'HOST_PREFLIGHT_UNAVAILABLE'
        print(code, file=sys.stderr)
        raise SystemExit(1) from None
