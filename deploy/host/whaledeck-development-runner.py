#!/usr/bin/env python3
"""Root-only workspace launcher. Its caller must authorize the full run request."""

from collections import deque
import contextlib
import ctypes
import errno
import fcntl
import functools
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import selectors
import shutil
import stat
import struct
import subprocess
import sys
import time
import uuid
from urllib.parse import unquote_to_bytes

IMAGE_ROOT = Path('/var/lib/whaledeck-development-images')
RUNC = '/usr/bin/runc'
RUN_UID = 10001
RUNS = '.runner-runs'
REQUEST = 'request.json'
RESULT = 'result.json'
SOURCE_START = 'source-start.json'
SOURCE_SCAN_SECONDS = 4
PARALLEL_SNAPSHOT_SECONDS = 90
DEPENDENCY_LOCK_LIMIT = 8
DEPENDENCY_LOCK_PATH_BYTES = 128
DEPENDENCY_LOCK_NAMES = frozenset((
    'package-lock.json', 'npm-shrinkwrap.json', 'pnpm-lock.yaml', 'yarn.lock', 'bun.lock', 'bun.lockb',
    'packages.lock.json', 'uv.lock', 'poetry.lock', 'pdm.lock', 'Pipfile.lock', 'requirements.lock',
))
REPORT = 'test-report.xml'
REPORT_RETIRED = 'test-report-retired.json'
REPORT_RETIRE_STAGING = '.test-report-retirement-staging'
REPORT_LIMIT = 16 * 1024 * 1024
TRX_BUNDLE_MAGIC = b'WDTRX\x01'
TRX_BUNDLE_MAX_FILES = 64
COVERAGE_MAGIC = b'WDTEST\x01'
COVERAGE_MAX_FILES = 7
COLLECTION_STATUS = {'Present': 0, 'Missing': 1, 'Rejected': 2, 'TooLarge': 3, 'Unavailable': 4}
COVERAGE_DIRECTORY = re.compile(r'[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}\Z')
REPORT_SLOT_MAX_ENTRIES = 1024
REPORT_SLOT = '/tmp/whaledeck-results'
DIAGNOSTICS = 'diagnostics.json'
LIVE_RESOURCES = 'resource-timeline-live.json'
LIVE_RESOURCES_STAGING = '.resource-timeline-live-staging'
LIVE_RESOURCES_MAX_AGE_NS = 5_000_000_000
LIVE_RESOURCES_LIMIT = 16 * 1024
OUTPUT_LIMIT = 48
OUTPUT_LINE_LIMIT = 512
OUTPUT_COUNT_LIMIT = 1_000_000
DIAGNOSTIC_SCAN_LIMIT = 1024 * 1024
RECEIPT_LIMIT = 32768
RESOURCE_TIMELINE_LIMIT = 64
RESOURCE_TIMELINE_MAX_MS = 3610000
MAX_EXACT_NUMBER = 9007199254740991
DIAGNOSTIC_ERROR_CODE = re.compile(rb'(?:MSB|CS|NETSDK|NU|VSTEST)[0-9]{4,5}')
DIAGNOSTIC_LOCATION_LIMIT = 8
DIAGNOSTIC_PATH_BYTES = 192
DIAGNOSTIC_LOCATION = re.compile(
    rb'^[ \t]{0,8}/work/([^\r\n]{1,192})\(([1-9][0-9]{0,6}),([1-9][0-9]{0,6})\):[ \t]+error[ \t]+('
    + DIAGNOSTIC_ERROR_CODE.pattern + rb'):', re.MULTILINE)
DIAGNOSTIC_STACK_FRAME = re.compile(
    rb'^[ \t]{0,12}at [^\r\n]{1,240}? in /work/([^\r\n]{1,192}):line ([1-9][0-9]{0,6})(?=\r?\n)',
    re.MULTILINE)
NODE_STACK_FRAME = re.compile(
    rb'^[ \t]{0,12}at (?:[^\r\n]{1,240}? \()?(file://)?/work/([^:\r\n]{1,576})'
    rb':([1-9][0-9]{0,6}):([1-9][0-9]{0,6})\)?(?=\r?\n)', re.MULTILINE)
PYTHON_STACK_FRAME = re.compile(
    rb'^[ \t]{1,8}File "/work/([^"\r\n]{1,192})", line ([1-9][0-9]{0,6})(?=, in |\r?\n)', re.MULTILINE)
UNSUPPORTED_FILE_URL_ESCAPE = re.compile(rb'%(?![0-9a-f]{2})|%(?:2f|5c|00)', re.IGNORECASE)
DIAGNOSTIC_SOURCE_SUFFIXES = ('.cs', '.fs', '.vb', '.razor', '.cshtml', '.csproj', '.fsproj', '.vbproj')
NODE_SOURCE_SUFFIXES = ('.js', '.cjs', '.mjs', '.ts', '.cts', '.mts')
STACK_SUFFIXES = {'dotnet': DIAGNOSTIC_SOURCE_SUFFIXES, 'node': NODE_SOURCE_SUFFIXES, 'python': ('.py', '.pyw')}
DIAGNOSTIC_CATEGORIES = {
    b'no space left on device': 'NoSpace',
    b'disk quota exceeded': 'QuotaExceeded',
    b'out of memory': 'OutOfMemory',
    b'failed to create coreclr': 'RuntimeStartupFailure',
    b'permission denied': 'PermissionDenied',
    b'resource temporarily unavailable': 'ResourceUnavailable',
}
DIAGNOSTIC_RESOURCE_FIELDS = {
    'memory.events': {'oom', 'oom_kill', 'max'},
    'pids.events': {'max'},
    'cpu.stat': {'usage_usec', 'nr_throttled', 'throttled_usec'},
    'memory.peak': {'bytes'},
}
DIAGNOSTIC_RESOURCES = {f'{file}:{key}' for file, keys in DIAGNOSTIC_RESOURCE_FIELDS.items() for key in keys}
PYTHON_REPORT_COMMAND = ['/usr/local/bin/python3', '-I', '-B', '-m', 'pytest', '-p', 'no:cacheprovider', '-o',
                         'pythonpath=.', '--junitxml=' + REPORT_SLOT + '/tests.xml']
REPORT_COMMANDS = {
    'node': (['/usr/local/bin/node', '--test', '--test-reporter=junit',
              '--test-reporter-destination=' + REPORT_SLOT + '/tests.xml'], 'JUnit', 'tests.xml'),
    'dotnet': (['/usr/share/dotnet/dotnet', 'test', '--results-directory', REPORT_SLOT,
                '--logger', 'trx;LogFileName=tests.trx'], 'Trx', 'tests.trx'),
    'python': (PYTHON_REPORT_COMMAND, 'JUnit', 'tests.xml'),
}
TRX_BUNDLE_COMMAND = ['/usr/share/dotnet/dotnet', 'test', '--results-directory', REPORT_SLOT,
                      '--logger', 'trx;LogFilePrefix=tests', '-maxcpucount:1',
                      '-p:TestTfmsInParallel=false', '--disable-build-servers']
COVERAGE_COMMANDS = {
    'node': ['/usr/local/bin/node', '--test', '--experimental-test-coverage', '--test-reporter=junit',
             '--test-reporter-destination=' + REPORT_SLOT + '/tests.xml', '--test-reporter=lcov',
             '--test-reporter-destination=' + REPORT_SLOT + '/coverage.lcov'],
    'dotnet': [*TRX_BUNDLE_COMMAND, '--collect', 'XPlat Code Coverage'],
    'python': [*PYTHON_REPORT_COMMAND, '--cov=.', '--cov-branch', '--cov-config=/dev/null',
               '--cov-report=xml:' + REPORT_SLOT + '/coverage.cobertura.xml'],
}
NODE_STACK_REPORTER = ['--test-reporter=spec', '--test-reporter-destination=stderr']
PYTHON_STACK_REPORTER = ['--tb=native']
KEY = re.compile(r'[a-z0-9]+(?:-[a-z0-9]+)*\Z')
VERSION = re.compile(r'[0-9A-Za-z][0-9A-Za-z.+-]{0,47}\Z')
RUN_ID = re.compile(r'[a-f0-9]{32}\Z')
SERVICE_CGROUP = re.compile(r'0::(/[.a-z0-9/-]{1,250})/launcher\n?\Z')
REQUEST_LIMIT = 32768
READ = os.O_RDONLY | os.O_NONBLOCK
DIRECTORY = os.O_RDONLY | os.O_DIRECTORY
CAP_SYS_RESOURCE = 24
PR_CAPBSET_READ = 23
PR_CAPBSET_DROP = 24
CAPABILITY_VERSION_3 = 0x20080522


class CapabilityHeader(ctypes.Structure):
    _fields_ = [('version', ctypes.c_uint32), ('pid', ctypes.c_int)]


class CapabilityData(ctypes.Structure):
    _fields_ = [(name, ctypes.c_uint32) for name in ('effective', 'permitted', 'inheritable')]


class RunError(Exception):
    """A rejected launch or unconfirmed execution state."""


class ServiceDependencyError(RunError):
    """A service failed before the workload could start, with cleanup confirmed."""


def refuse(reason):
    raise RunError('WORKSPACE_RUN_' + reason)


def enforce_staging_quota():
    """Remove the quota override from the launcher and any exec descendants."""
    libc = ctypes.CDLL(None, use_errno=True)
    arguments = (CAP_SYS_RESOURCE, 0, 0, 0)
    bounded = libc.prctl(PR_CAPBSET_READ, *arguments)
    if bounded < 0 or (bounded and libc.prctl(PR_CAPBSET_DROP, *arguments) != 0):
        refuse('QUOTA_CAPABILITY_UNAVAILABLE')
    header, capabilities = CapabilityHeader(CAPABILITY_VERSION_3, 0), (CapabilityData * 2)()
    if libc.capget(ctypes.byref(header), capabilities) != 0:
        refuse('QUOTA_CAPABILITY_UNAVAILABLE')
    word = capabilities[CAP_SYS_RESOURCE // 32]
    bit = 1 << (CAP_SYS_RESOURCE % 32)
    word.effective &= ~bit
    word.permitted &= ~bit
    word.inheritable &= ~bit
    if libc.capset(ctypes.byref(header), capabilities) != 0 or libc.prctl(PR_CAPBSET_READ, *arguments) != 0:
        refuse('QUOTA_CAPABILITY_UNAVAILABLE')


def request_binding(driver, isolation, rootfs, request, *, ide=None):
    expected = {'runId', 'storage', 'environment', 'runtime', 'argv', 'cpuMillis', 'memoryMiB', 'deadlineSeconds'}
    for option in ('captureSource', 'captureDiagnostics', 'captureDiagnosticLocations', 'captureStackFrames',
                   'captureDependencyLocks', 'captureResourceTimeline', 'captureOutput', 'workspaceServices'):
        if option in request:
            expected.add(option)
            if request[option] is not True:
                refuse('REQUEST_INVALID')
    if 'parallelSlot' in request:
        expected.add('parallelSlot')
        if type(request['parallelSlot']) is not int or request['parallelSlot'] not in (1, 2):
            refuse('REQUEST_INVALID')
    if set(request) != expected:
        refuse('REQUEST_INVALID')
    run_id = request['runId']
    if (not isinstance(run_id, str) or not RUN_ID.fullmatch(run_id) or run_id == '0' * 32
            or type(request['deadlineSeconds']) is not int or not 1 <= request['deadlineSeconds'] <= 3600):
        refuse('REQUEST_INVALID')
    driver.validate_request(request['storage'])
    isolation.validate_process(request['argv'], RUN_UID, request['cpuMillis'], request['memoryMiB'])
    raw = request['environment']
    if not isinstance(raw, str) or not raw.isascii() or not 0 < len(raw) <= 4096:
        refuse('ENVIRONMENT_INVALID')
    if hashlib.sha256(raw.encode('ascii')).hexdigest() != request['storage']['environmentSha256']:
        refuse('ENVIRONMENT_CHANGED')
    environment = rootfs.decode(raw)
    services_enabled = request.get('workspaceServices', False)
    version = 2 if services_enabled else 1
    keys = {'version', 'runtimes', 'services'} if services_enabled else {'version', 'runtimes'}
    if set(environment) != keys or type(environment['version']) is not int or environment['version'] != version:
        refuse('ENVIRONMENT_INVALID')
    if services_enabled:
        services = environment['services']
        if (not isinstance(services, list) or len(services) != 1 or
                not valid_postgres_service(services[0], rootfs) or request['cpuMillis'] < 500 or request['memoryMiB'] < 512):
            refuse('ENVIRONMENT_INVALID')
    runtimes = environment['runtimes']
    if not isinstance(runtimes, list) or not 1 <= len(runtimes) <= 4:
        refuse('ENVIRONMENT_INVALID')
    pins = {}
    for runtime in runtimes:
        if (not isinstance(runtime, dict) or set(runtime) != {'key', 'version', 'image'}
                or not isinstance(runtime['key'], str) or not 0 < len(runtime['key']) <= 48
                or not KEY.fullmatch(runtime['key']) or runtime['key'] in pins
                or not isinstance(runtime['version'], str) or not VERSION.fullmatch(runtime['version'])):
            refuse('ENVIRONMENT_INVALID')
        rootfs.reference_digest(runtime['image'])
        pins[runtime['key']] = runtime['image']
    selected = request['runtime']
    if not isinstance(selected, str) or selected not in pins:
        refuse('RUNTIME_NOT_REGISTERED')
    if request.get('captureStackFrames'):
        if not request.get('captureDiagnostics') or selected not in STACK_SUFFIXES:
            refuse('REQUEST_INVALID')
        if selected == 'dotnet' and not request.get('captureDiagnosticLocations'):
            refuse('REQUEST_INVALID')
    if request.get('captureDiagnosticLocations') and (not request.get('captureDiagnostics') or selected != 'dotnet'):
        refuse('REQUEST_INVALID')
    if request.get('captureDependencyLocks') and not request.get('captureSource'):
        refuse('REQUEST_INVALID')
    if request.get('captureResourceTimeline') and not request.get('captureDiagnostics'):
        refuse('REQUEST_INVALID')
    if request.get('captureOutput') and not request.get('captureResourceTimeline'):
        refuse('REQUEST_INVALID')
    if selected == 'python' and report_spec(request) is None:
        refuse('REQUEST_INVALID')
    if (request.get('captureSource') or request.get('captureDiagnostics') or request.get('parallelSlot')
            or services_enabled and selected != 'code-server') and report_spec(request) is None and (
            selected != 'dotnet' or request['argv'] != ['/usr/share/dotnet/dotnet', 'build']):
        refuse('REQUEST_INVALID')
    if selected == 'code-server' and (ide is None or request['argv'] != ide.ARGV or
                                      rootfs.reference_digest(pins[selected]) not in ide.APPROVED_IMAGES):
        refuse('IDE_PIN_INVALID')
    fingerprint = hashlib.sha256(rootfs.canonical(request)).hexdigest()
    return pins[selected], {'runId': run_id, 'requestSha256': fingerprint}


def valid_postgres_service(service, rootfs):
    if (not isinstance(service, dict) or set(service) != {'key', 'version', 'image'} or service['key'] != 'postgres'
            or not isinstance(service['version'], str) or not re.fullmatch(r'18\.[0-9]{1,3}', service['version'])
            or not isinstance(service['image'], str)
            or not re.fullmatch(r'(?:docker\.io/library/)?postgres@sha256:[a-f0-9]{64}', service['image'])):
        return False
    rootfs.reference_digest(service['image'])
    return True


def workspace_directory(driver, rootfs, payload, name, proof):
    try:
        os.mkdir(name, mode=0o700, dir_fd=payload)
    except FileExistsError:
        pass
    fd = driver.files.open_at(payload, name, DIRECTORY)
    try:
        rootfs.private_directory(fd)
        driver.quota.verify(fd, proof['projectId'], proof['diskMiB'])
    except BaseException:
        os.close(fd)
        raise
    return fd


def verify_work(driver, payload, proof):
    # Source provisioning owns creation and ownership. Launching never
    # chowns an existing workspace or promotes an incomplete import.
    with driver.opened(payload, 'work', DIRECTORY) as work:
        info = os.fstat(work)
        if info.st_uid != RUN_UID or info.st_gid != RUN_UID or stat.S_IMODE(info.st_mode) != 0o700:
            refuse('WORK_IDENTITY_CHANGED')
        driver.quota.verify(work, proof['projectId'], proof['diskMiB'])


def copy_parallel_worktree(driver, source, work, target, proof):
    deadline = time.monotonic() + PARALLEL_SNAPSHOT_SECONDS

    def check():
        if time.monotonic() > deadline:
            refuse('SNAPSHOT_TIMED_OUT')

    try:
        expected, version, _, rows = source.work_manifest(driver, work, RUN_UID, check, protect_source=True)
        output = source.SourceTree(driver.files, target, RUN_UID, None,
                                   min(source.MAX_EXPANDED, proof['diskMiB'] * 1024**2), check)
        for path, row in sorted(rows.items()):
            if row == ('Directory',):
                output.directory(path)
                continue
            with output.file({'path': path, 'sizeBytes': row[1], 'mode': 0o700 if row[3] else 0o600}) as write:
                for block in source.bound_file_blocks(driver, work, path, row, 'WORK_CHANGED'):
                    write(block)
        _, current_version, _, _ = source.work_manifest(driver, work, RUN_UID, check, protect_source=True)
        if current_version != version or output.finish()['contentSha256'] != expected:
            refuse('SNAPSHOT_CHANGED')
    except source.SourceError:
        refuse('SNAPSHOT_UNAVAILABLE')


def source_snapshot(driver, payload, source, *, capture_dependency_locks=False):
    deadline = time.monotonic() + SOURCE_SCAN_SECONDS

    def check():
        if time.monotonic() >= deadline:
            raise source.SourceError('WORKSPACE_SOURCE_DEADLINE')

    try:
        with driver.opened(payload, 'work', DIRECTORY) as work:
            content, version, _, rows = source.work_manifest(driver, work, RUN_UID, check, protect_source=True)
        snapshot = {'fingerprint': content, 'version': version}
        if capture_dependency_locks:
            snapshot['dependencyLocks'] = dependency_locks(rows)
        return snapshot
    except (OSError, driver.files.Rejected, source.SourceError):
        return None


def preserve_source_snapshot(driver, rootfs, directory, snapshot):
    # A full disk can lose optional provenance without preventing a task from
    # running. Recovery reads only the completed, atomically published record.
    staging = '.source-start-' + uuid.uuid4().hex
    try:
        rootfs.write_metadata(directory, staging, snapshot)
        driver.files.exchange(directory, staging, directory, SOURCE_START, 1)
        os.fsync(directory)
    except OSError:
        pass
    finally:
        with contextlib.suppress(FileNotFoundError):
            os.unlink(staging, dir_fd=directory)


def surviving_source(driver, directory, *, capture_dependency_locks=False):
    try:
        snapshot = driver.read_json(directory, SOURCE_START, RECEIPT_LIMIT if capture_dependency_locks else 512)
    except FileNotFoundError:
        return None
    keys = {'fingerprint', 'version'} | ({'dependencyLocks'} if capture_dependency_locks else set())
    if (not isinstance(snapshot, dict) or set(snapshot) != keys or
            not valid_source_digest(snapshot['fingerprint']) or not valid_source_digest(snapshot['version']) or
            (capture_dependency_locks and not valid_dependency_locks(snapshot['dependencyLocks']))):
        refuse('RECEIPT_INVALID')
    return source_result(snapshot, None)


def source_result(before, after):
    if before is None:
        return None
    result = {'fingerprint': before['fingerprint']}
    if 'dependencyLocks' in before:
        result['dependencyLocks'] = before['dependencyLocks']
    if after is not None:
        result['changedDuringRun'] = before['version'] != after['version']
    return result


def valid_source_digest(value):
    return isinstance(value, str) and re.fullmatch(r'[a-f0-9]{64}', value) is not None


def dependency_locks(rows):
    files = []
    limited = False
    for path, row in sorted(rows.items()):
        if row[0] != 'File' or path.rsplit('/', 1)[-1] not in DEPENDENCY_LOCK_NAMES:
            continue
        if not dependency_lock_path(path) or len(files) == DEPENDENCY_LOCK_LIMIT:
            limited = True
            continue
        files.append({'file': path, 'sha256': row[2]})
    return {'files': files, 'limited': limited}


def dependency_lock_path(path):
    return (safe_report_path(path) and len(path.encode('utf-8')) <= DEPENDENCY_LOCK_PATH_BYTES
            and path.rsplit('/', 1)[-1] in DEPENDENCY_LOCK_NAMES)


def valid_dependency_locks(value):
    if (not isinstance(value, dict) or set(value) != {'files', 'limited'} or type(value['limited']) is not bool or
            not isinstance(value['files'], list) or len(value['files']) > DEPENDENCY_LOCK_LIMIT):
        return False
    paths = set()
    for item in value['files']:
        if (not isinstance(item, dict) or set(item) != {'file', 'sha256'} or not dependency_lock_path(item['file']) or
                item['file'] in paths or
                not valid_source_digest(item['sha256'])):
            return False
        paths.add(item['file'])
    return True


def report_spec(request):
    runtime = request['runtime']
    spec = REPORT_COMMANDS.get(runtime)
    coverage_slot = 'python-coverage' if runtime == 'python' else 'coverage'
    if runtime in ('node', 'python') and request.get('captureStackFrames'):
        stack_args = NODE_STACK_REPORTER if runtime == 'node' else PYTHON_STACK_REPORTER
        if request['argv'] == [*COVERAGE_COMMANDS[runtime], *stack_args]:
            return 'JUnit', coverage_slot
        return spec[1:] if request['argv'] == [*spec[0], *stack_args] else None
    if spec is not None and request['argv'] == COVERAGE_COMMANDS[runtime]:
        return spec[1], coverage_slot
    if runtime == 'dotnet' and request['argv'] == TRX_BUNDLE_COMMAND:
        return 'Trx', None
    if runtime == 'dotnet' and request['argv'] == [
            '/usr/share/dotnet/dotnet', 'test', '--no-restore', '--results-directory', REPORT_SLOT,
            '--logger', 'trx;LogFileName=tests.trx']:
        return 'Trx', 'tests.trx'
    return spec[1:] if spec is not None and request['argv'] == spec[0] else None


def report_unavailable(spec):
    return {'format': spec[0], 'state': 'Unavailable'} if spec else None


class ReportCollectionError(Exception):
    pass


def trx_report_names(output):
    names = []
    with os.scandir(output) as entries:
        for index, entry in enumerate(entries):
            if index >= REPORT_SLOT_MAX_ENTRIES:
                raise ReportCollectionError('TooLarge')
            if entry.name.startswith('tests_') and entry.name.endswith('.trx'):
                names.append(entry.name)
                if len(names) > TRX_BUNDLE_MAX_FILES:
                    raise ReportCollectionError('TooLarge')
    if not names:
        raise FileNotFoundError
    return sorted(names)


def copy_report(driver, output, name, write, remaining, *, bundle):
    entry = os.stat(name, dir_fd=output, follow_symlinks=False)
    if not stat.S_ISREG(entry.st_mode):
        raise ReportCollectionError('Rejected')
    with driver.opened(output, name, READ) as source:
        identity = os.fstat(source)
        if (identity != entry or identity.st_uid != RUN_UID or identity.st_gid != RUN_UID
                or identity.st_nlink != 1 or identity.st_size == 0):
            raise ReportCollectionError('Rejected')
        if identity.st_size + (4 if bundle else 0) > remaining:
            raise ReportCollectionError('TooLarge')
        if bundle:
            write(struct.pack('<I', identity.st_size))
        count = 0
        while block := os.read(source, min(65536, identity.st_size + 1 - count)):
            count += len(block)
            if count > identity.st_size:
                raise ReportCollectionError('Rejected')
            write(block)
        after = os.fstat(source)
        if (count != identity.st_size or after.st_ctime_ns != identity.st_ctime_ns
                or after.st_mtime_ns != identity.st_mtime_ns or after.st_size != identity.st_size):
            raise ReportCollectionError('Rejected')


def copy_test_reports(driver, output, name, target):
    if name is not None:
        copy_report(driver, output, name, target.write, REPORT_LIMIT - target.tell(), bundle=False)
        return
    names = trx_report_names(output)
    target.write(TRX_BUNDLE_MAGIC + struct.pack('<I', len(names)))
    for member in names:
        copy_report(driver, output, member, target.write, REPORT_LIMIT - target.tell(), bundle=True)


def copy_coverage_reports(driver, output, format_name, target, *, python=False):
    if format_name == 'JUnit':
        filename = 'coverage.cobertura.xml' if python else 'coverage.lcov'
        copy_report(driver, output, filename, target.write, REPORT_LIMIT - target.tell(), bundle=True)
        return 1
    folders = []
    with os.scandir(output) as entries:
        for index, entry in enumerate(entries):
            if index >= REPORT_SLOT_MAX_ENTRIES:
                raise ReportCollectionError('TooLarge')
            if COVERAGE_DIRECTORY.fullmatch(entry.name):
                folders.append(entry.name)
    count = 0
    for name in sorted(folders):
        with driver.opened(output, name, DIRECTORY) as folder:
            info = os.fstat(folder)
            if info.st_uid != RUN_UID or info.st_gid != RUN_UID:
                raise ReportCollectionError('Rejected')
            try:
                copy_report(driver, folder, 'coverage.cobertura.xml', target.write,
                            REPORT_LIMIT - target.tell(), bundle=True)
            except FileNotFoundError:
                continue
            count += 1
            if count > COVERAGE_MAX_FILES:
                raise ReportCollectionError('TooLarge')
    if count == 0:
        raise FileNotFoundError
    return count


def collection_failure(error):
    if isinstance(error, ReportCollectionError):
        return str(error)
    if isinstance(error, FileNotFoundError):
        return 'Missing'
    if error.errno in (errno.ELOOP, errno.EXDEV, errno.ENXIO, errno.ENODEV, errno.EISDIR, errno.ENOTDIR):
        return 'Rejected'
    return 'Unavailable'


def copy_coverage_collection(driver, output, format_name, target, *, python=False):
    # Both groups share one signed transfer. Individual failures leave the
    # other group's verified bytes intact.
    target.write(COVERAGE_MAGIC)
    test_header = target.tell()
    target.write(bytes(5))
    test_start = target.tell()
    test_state = 'Present'
    try:
        copy_test_reports(driver, output, 'tests.xml' if format_name == 'JUnit' else None, target)
        # Reserve the second group's header, even if coverage is absent.
        if target.tell() + 2 > REPORT_LIMIT:
            raise ReportCollectionError('TooLarge')
    except (OSError, ReportCollectionError) as error:
        test_state = collection_failure(error)
        target.seek(test_start)
        target.truncate()
    coverage_header = target.tell()
    target.seek(test_header)
    target.write(struct.pack('<BI', COLLECTION_STATUS[test_state], coverage_header - test_start))
    target.seek(coverage_header)
    target.write(bytes(2))
    coverage_start = target.tell()
    coverage_state = 'Present'
    try:
        count = copy_coverage_reports(driver, output, format_name, target, python=python)
    except (OSError, ReportCollectionError) as error:
        coverage_state = collection_failure(error)
        count = 0
        target.seek(coverage_start)
        target.truncate()
    end = target.tell()
    target.seek(coverage_header)
    target.write(struct.pack('<BB', COLLECTION_STATUS[coverage_state], count))
    target.seek(end)


def seal_report(driver, output, directory, spec):
    """Copy the bounded report bytes after the workload has stopped."""
    format_name, name = spec
    result = {'format': format_name}
    staging = '.report-' + uuid.uuid4().hex
    try:
        flags = os.O_RDWR | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC
        with os.fdopen(os.open(staging, flags, 0o600, dir_fd=directory), 'w+b') as target:
            if name in ('coverage', 'python-coverage'):
                copy_coverage_collection(driver, output, format_name, target, python=name == 'python-coverage')
            else:
                copy_test_reports(driver, output, name, target)
            count = target.tell()
            target.flush()
            os.fsync(target.fileno())
            target.seek(0)
            digest = hashlib.file_digest(target, 'sha256').hexdigest()
        driver.files.exchange(directory, staging, directory, REPORT, 1)
        os.fsync(directory)
        return dict(result, state='Present', size=count, sha256=digest)
    except (OSError, ReportCollectionError) as error:
        return dict(result, state=collection_failure(error))
    finally:
        with contextlib.suppress(FileNotFoundError):
            os.unlink(staging, dir_fd=directory)


def valid_report(value, spec, status):
    if not isinstance(value, dict) or value.get('format') != spec[0]:
        return False
    state = value.get('state')
    if state == 'Present':
        return (status in ('Succeeded', 'Failed') and set(value) == {'format', 'state', 'size', 'sha256'}
                and type(value['size']) is int and 0 < value['size'] <= REPORT_LIMIT
                and isinstance(value['sha256'], str) and re.fullmatch(r'[a-f0-9]{64}', value['sha256']) is not None)
    return (set(value) == {'format', 'state'} and state in ('Missing', 'Rejected', 'TooLarge', 'Unavailable')
            and (status in ('Succeeded', 'Failed') or state == 'Unavailable'))


def diagnostic_path(path, suffixes=DIAGNOSTIC_SOURCE_SUFFIXES):
    return isinstance(path, str) and path.lower().endswith(suffixes) and safe_report_path(path)


def safe_report_path(path):
    if not isinstance(path, str) or any(not (char.isalnum() or char in ' /._-+()') for char in path):
        return False
    return (len(path.encode('utf-8')) <= DIAGNOSTIC_PATH_BYTES
            and all(part and part[0] != ' ' and part[-1] != ' ' and part not in ('.', '..') for part in path.split('/')))


class ExecutionOutput:
    """Keep only structured fields from recognized stdout and stderr lines."""

    compiler = re.compile(rb'(?:^|:)[ \t]*(error|warning)[ \t]+(' + DIAGNOSTIC_ERROR_CODE.pattern + rb')\b')
    pytest_counts = re.compile(rb'([0-9]{1,7}) (passed|failed|skipped|errors?)\b')
    spec_count = re.compile(rb'(?:\xe2\x84\xb9[ \t]+)?(tests|pass|fail|skipped) ([0-9]{1,7})\Z')
    trx_counts = re.compile(rb'(?:Passed|Failed|Skipped)![ \t]+-[ \t]+Failed:[ \t]*([0-9]{1,7}),'
                            rb'[ \t]*Passed:[ \t]*([0-9]{1,7}),[ \t]*Skipped:[ \t]*([0-9]{1,7}),')
    collected = re.compile(rb'collected ([0-9]{1,7}) items?(?:[ \t]+/.*)?\Z')
    counters = {
        b'tests': 'TestsCollected', b'pass': 'TestsPassed', b'passed': 'TestsPassed', b'fail': 'TestsFailed',
        b'failed': 'TestsFailed', b'error': 'TestsFailed', b'errors': 'TestsFailed', b'skipped': 'TestsSkipped',
    }
    statuses = {
        b'Determining projects to restore...': 'RestoreStarted',
        b'All projects are up-to-date for restore.': 'RestoreCurrent',
        b'Build succeeded.': 'BuildSucceeded',
        b'Build FAILED.': 'BuildFailed',
    }

    def __init__(self):
        self.items = deque(maxlen=OUTPUT_LIMIT)
        self.pending = {'stdout': b'', 'stderr': b''}
        self.hidden = set()
        self.sequence = 0
        self.limited = False

    def add(self, elapsed, stream, kind, **details):
        self.sequence += 1
        self.limited |= len(self.items) == OUTPUT_LIMIT
        self.items.append(dict(sequence=self.sequence, elapsedMs=elapsed, stream=stream, kind=kind, **details))

    def add_count(self, elapsed, stream, kind, count):
        if int(count) <= OUTPUT_COUNT_LIMIT:
            self.add(elapsed, stream, kind, count=int(count))

    def line(self, line, stream, elapsed):
        line = line.strip()
        if not line:
            return
        if kind := self.statuses.get(line):
            self.add(elapsed, stream, kind)
        elif match := self.compiler.search(line):
            self.add(elapsed, stream, 'CompilerError' if match[1] == b'error' else 'CompilerWarning',
                     code=match[2].decode('ascii'))
        elif match := self.collected.fullmatch(line):
            self.add_count(elapsed, stream, 'TestsCollected', match[1])
        elif match := self.spec_count.fullmatch(line):
            self.add_count(elapsed, stream, self.counters[match[1]], match[2])
        elif match := self.trx_counts.match(line):
            for kind, count in zip(('TestsFailed', 'TestsPassed', 'TestsSkipped'), match.groups()):
                self.add_count(elapsed, stream, kind, count)
        elif line.startswith(b'===') and line.endswith(b'===') and (counts := self.pytest_counts.findall(line)):
            for count, result in counts:
                self.add_count(elapsed, stream, self.counters[result], count)
        else:
            self.hide(stream, elapsed)

    def hide(self, stream, elapsed):
        if stream not in self.hidden:
            self.hidden.add(stream)
            self.add(elapsed, stream, 'DetailHidden')

    def consume(self, data, stream, elapsed):
        parts = data.split(b'\n')
        for part in parts[:-1]:
            self.fragment(part, stream, elapsed)
            pending = self.pending[stream]
            if pending is not None:
                self.line(pending, stream, elapsed)
            self.pending[stream] = b''
        self.fragment(parts[-1], stream, elapsed)

    def fragment(self, data, stream, elapsed):
        pending = self.pending[stream]
        if pending is None:
            return
        if len(pending) + len(data) > OUTPUT_LINE_LIMIT:
            self.pending[stream] = None
            self.limited = True
            self.hide(stream, elapsed)
        else:
            self.pending[stream] = pending + data

    def snapshot(self):
        return {'items': list(self.items), 'limited': self.limited} if self.items else None


def valid_output_log(log):
    if (not isinstance(log, dict) or set(log) != {'items', 'limited'} or type(log['limited']) is not bool
            or not isinstance(log['items'], list) or not 0 < len(log['items']) <= OUTPUT_LIMIT):
        return False
    sequence, elapsed = None, 0
    for item in log['items']:
        if not isinstance(item, dict) or not {'sequence', 'elapsedMs', 'stream', 'kind'} <= set(item):
            return False
        number, moment, stream, kind = item['sequence'], item['elapsedMs'], item['stream'], item['kind']
        if (type(number) is not int or not 1 <= number <= DIAGNOSTIC_SCAN_LIMIT or type(moment) is not int
                or not elapsed <= moment <= RESOURCE_TIMELINE_MAX_MS or stream not in ('stdout', 'stderr')
                or (number != sequence + 1 if sequence is not None else number > 1 and not log['limited'])):
            return False
        keys = {'sequence', 'elapsedMs', 'stream', 'kind'}
        if kind in ('CompilerError', 'CompilerWarning'):
            code = item.get('code')
            if not isinstance(code, str) or not code.isascii() or not DIAGNOSTIC_ERROR_CODE.fullmatch(code.encode('ascii')):
                return False
            keys.add('code')
        elif kind in ExecutionOutput.counters.values():
            count = item.get('count')
            if type(count) is not int or not 0 <= count <= OUTPUT_COUNT_LIMIT:
                return False
            keys.add('count')
        elif kind not in ExecutionOutput.statuses.values() and kind != 'DetailHidden':
            return False
        if keys != set(item):
            return False
        sequence, elapsed = number, moment
    return True


class ExecutionDiagnostics:
    """Untrusted output is scanned in memory; no arbitrary text is retained."""

    def __init__(self, *, capture_locations=False, capture_stack_frames=False, stack_runtime='dotnet',
                 capture_resource_timeline=False, capture_output=False):
        self.output = ExecutionOutput() if capture_output else None
        self.capture_locations = capture_locations
        self.capture_stack_frames = capture_stack_frames
        self.stack_runtime = stack_runtime
        self.location_tails = {}
        self.locations = set()
        self.locations_limited = False
        self.stack_frames = {}
        self.stack_frames_limited = False
        self.output_bytes = 0
        self.scanned_bytes = 0
        self.tails = {}
        self.codes = set()
        self.codes_limited = False
        self.categories = set()
        self.resources = {}
        self.samples = 0
        self.timeline = [] if capture_resource_timeline else None
        self.latest_point = None
        self.timeline_interval_ms = 200
        self.timeline_limited = False

    def consume(self, block, stream='merged', elapsed=0):
        self.output_bytes += len(block)
        allowed = min(len(block), DIAGNOSTIC_SCAN_LIMIT - self.scanned_bytes)
        if self.output is not None:
            self.output.limited |= allowed < len(block)
        if allowed <= 0:
            return
        block = block[:allowed]
        data = self.tails.get(stream, b'') + block
        self.scanned_bytes += allowed
        if self.output is not None:
            self.output.consume(block, stream, elapsed)
        if self.capture_locations or self.capture_stack_frames:
            self.consume_locations(block, stream)
        for match in re.findall(rb'\berror[ \t]+(' + DIAGNOSTIC_ERROR_CODE.pattern + rb')\b', data):
            code = match.decode('ascii')
            if len(self.codes) < 32 or code in self.codes:
                self.codes.add(code)
            else:
                self.codes_limited = True
        lower = data.lower()
        for needle, category in DIAGNOSTIC_CATEGORIES.items():
            if needle in lower:
                self.categories.add(category)
        # Bounded overlap also recognizes codes split across pipe reads.
        self.tails[stream] = data[-96:]

    def consume_locations(self, block, stream):
        data = self.location_tails.get(stream, b'') + block
        if self.capture_locations:
            for file, line, match in self.source_matches(DIAGNOSTIC_LOCATION, data):
                column = int(match[3])
                if column > 1_000_000:
                    continue
                position = (file, line, column, match[4].decode('ascii'))
                if len(self.locations) < DIAGNOSTIC_LOCATION_LIMIT or position in self.locations:
                    self.locations.add(position)
                else:
                    self.locations_limited = True
        if self.capture_stack_frames:
            if self.stack_runtime == 'node':
                frames = self.node_stack_matches(data)
            else:
                pattern = PYTHON_STACK_FRAME if self.stack_runtime == 'python' else DIAGNOSTIC_STACK_FRAME
                frames = ((file, line) for file, line, _ in self.source_matches(pattern, data, STACK_SUFFIXES[self.stack_runtime]))
            for position in frames:
                if len(self.stack_frames) < DIAGNOSTIC_LOCATION_LIMIT or position in self.stack_frames:
                    self.stack_frames[position] = None
                else:
                    self.stack_frames_limited = True
        offset = max(0, len(data) - (1024 if self.stack_runtime == 'node' else 512))
        # Preserve enough of a split compiler prefix to resume scanning. If the
        # bounded tail begins mid-line, keep that fragment from gaining an
        # artificial start-of-line at the beginning of the next pipe read.
        self.location_tails[stream] = (b'\0' if offset and data[offset - 1] != 10 else b'') + data[offset:]

    @staticmethod
    def source_matches(pattern, data, suffixes=DIAGNOSTIC_SOURCE_SUFFIXES):
        for match in pattern.finditer(data):
            try:
                file = match[1].decode('utf-8', errors='strict')
            except UnicodeError:
                continue
            line = int(match[2])
            if diagnostic_path(file, suffixes) and line <= 1_000_000:
                yield file, line, match

    @staticmethod
    def node_stack_matches(data):
        for match in NODE_STACK_FRAME.finditer(data):
            raw = match[2]
            if match[1]:
                if UNSUPPORTED_FILE_URL_ESCAPE.search(raw):
                    continue
                raw = unquote_to_bytes(raw)
            try:
                file = raw.decode('utf-8', errors='strict')
            except UnicodeError:
                continue
            line, column = int(match[3]), int(match[4])
            if diagnostic_path(file, NODE_SOURCE_SUFFIXES) and line <= 1_000_000 and column <= 1_000_000:
                yield file, line, column

    def verified_locations(self, driver, payload, source):
        items = [dict(file=file, line=line, column=column, code=code)
                 for file, line, column, code in self.verified_positions(driver, payload, source, sorted(self.locations))]
        return {'items': items, 'limited': self.locations_limited}

    def verified_stack_frames(self, driver, payload, source):
        items = [dict(zip(('file', 'line', 'column'), position))
                 for position in self.verified_positions(driver, payload, source, self.stack_frames)]
        return {'items': items, 'limited': self.stack_frames_limited}

    @staticmethod
    def verified_positions(driver, payload, source, positions):
        if not positions:
            return
        try:
            with driver.opened(payload, 'work', DIRECTORY) as work:
                for position in positions:
                    file = position[0]
                    try:
                        source.source_path(driver.files, file, False)
                        if source.TOKEN.search(file.encode('utf-8')):
                            continue
                        with driver.opened(work, file, os.O_PATH) as descriptor:
                            info = os.fstat(descriptor)
                            if stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and info.st_uid == RUN_UID:
                                yield position
                    except (OSError, driver.files.Rejected, source.SourceError):
                        continue
        except (OSError, driver.files.Rejected):
            return

    @staticmethod
    def read_resource(path):
        try:
            fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
            try:
                raw = os.read(fd, 4097)
                return raw if len(raw) <= 4096 else b''
            finally:
                os.close(fd)
        except OSError:
            return b''

    @staticmethod
    def resource_value(raw):
        return int(raw) if raw.isdigit() and len(raw) <= 20 and int(raw) <= MAX_EXACT_NUMBER else None

    def sample(self, group, elapsed_ms=None):
        if group is None:
            return
        observed = {}
        for filename, fields in DIAGNOSTIC_RESOURCE_FIELDS.items():
            raw = self.read_resource(group / filename)
            lines = [(b'bytes', raw.strip())] if filename == 'memory.peak' else [line.split() for line in raw.splitlines()]
            for parts in lines:
                if len(parts) != 2:
                    continue
                key, value = parts
                key = key.decode('ascii', errors='replace')
                number = self.resource_value(value)
                if key not in fields or number is None:
                    continue
                name = filename + ':' + key
                observed[name] = number
                self.resources[name] = max(self.resources.get(name, 0), number)
        self.samples += int(bool(observed))
        if self.timeline is not None and elapsed_ms is not None and 0 <= elapsed_ms <= RESOURCE_TIMELINE_MAX_MS:
            cpu = observed.get('cpu.stat:usage_usec')
            memory = self.resource_value(self.read_resource(group / 'memory.current').strip())
            if cpu is not None and memory is not None:
                self.timeline_sample(elapsed_ms, cpu, memory)

    def timeline_sample(self, elapsed_ms, cpu, memory):
        if self.latest_point and (elapsed_ms <= self.latest_point['elapsedMs'] or cpu < self.latest_point['cpuUsageUsec']):
            return
        point = {'elapsedMs': elapsed_ms, 'cpuUsageUsec': cpu, 'memoryCurrentBytes': memory}
        self.latest_point = point
        if self.timeline and elapsed_ms - self.timeline[-1]['elapsedMs'] < self.timeline_interval_ms:
            return
        if len(self.timeline) == RESOURCE_TIMELINE_LIMIT:
            self.timeline = self.timeline[::2]
            self.timeline_interval_ms *= 2
            self.timeline_limited = True
        self.timeline.append(point)

    def summary(self):
        summary = {'outputBytes': self.output_bytes, 'scannedBytes': self.scanned_bytes,
                   'scanLimitBytes': DIAGNOSTIC_SCAN_LIMIT, 'scanLimited': self.output_bytes > self.scanned_bytes,
                   'untrustedErrorCodes': sorted(self.codes), 'errorCodesLimited': self.codes_limited,
                   'untrustedCategories': sorted(self.categories),
                   'resourceSamples': self.samples, 'resourceMaxima': self.resources}
        if self.timeline is not None:
            points = self.timeline
            limited = self.timeline_limited
            if points and points[-1] != self.latest_point:
                limited = limited or len(points) == RESOURCE_TIMELINE_LIMIT
                points = [*points[:RESOURCE_TIMELINE_LIMIT - 1], self.latest_point]
            summary['resourceTimeline'] = {'points': points, 'limited': limited}
        return summary


def valid_diagnostics_summary(value, *, capture_locations=False, capture_stack_frames=False, stack_runtime='dotnet',
                              capture_resource_timeline=False):
    if not isinstance(value, dict):
        return False
    expected = {
            'outputBytes', 'scannedBytes', 'scanLimitBytes', 'scanLimited', 'untrustedErrorCodes',
            'errorCodesLimited', 'untrustedCategories', 'resourceSamples', 'resourceMaxima'}
    if capture_locations:
        expected.add('locations')
    if capture_stack_frames:
        expected.add('stackFrames')
    if capture_resource_timeline:
        expected.add('resourceTimeline')
    if set(value) != expected:
        return False
    if capture_locations and not valid_diagnostic_locations(value['locations']):
        return False

    def count(number, maximum):
        return type(number) is int and 0 <= number <= maximum

    output, scanned = value['outputBytes'], value['scannedBytes']
    if capture_stack_frames and not valid_diagnostic_stack_frames(value['stackFrames'], scanned, stack_runtime):
        return False
    errors, categories = value['untrustedErrorCodes'], value['untrustedCategories']
    maxima, samples = value['resourceMaxima'], value['resourceSamples']
    return (
        count(output, MAX_EXACT_NUMBER) and count(scanned, DIAGNOSTIC_SCAN_LIMIT)
        and scanned == min(output, DIAGNOSTIC_SCAN_LIMIT)
        and type(value['scanLimitBytes']) is int and value['scanLimitBytes'] == DIAGNOSTIC_SCAN_LIMIT
        and value['scanLimited'] is (output > scanned)
        and isinstance(errors, list) and len(errors) <= 32
        and isinstance(categories, list) and len(categories) <= len(DIAGNOSTIC_CATEGORIES)
        and (scanned > 0 or not (errors or categories))
        and all(isinstance(code, str) and code.isascii() and DIAGNOSTIC_ERROR_CODE.fullmatch(code.encode('ascii')) for code in errors)
        and errors == sorted(set(errors))
        and all(isinstance(item, str) and item in DIAGNOSTIC_CATEGORIES.values() for item in categories)
        and categories == sorted(set(categories))
        and type(value['errorCodesLimited']) is bool and (not value['errorCodesLimited'] or len(errors) == 32)
        and count(samples, 20000) and isinstance(maxima, dict)
        and bool(samples) == bool(maxima)
        and all(key in DIAGNOSTIC_RESOURCES and count(amount, MAX_EXACT_NUMBER) for key, amount in maxima.items())
        and (not capture_resource_timeline or valid_resource_timeline(
            value['resourceTimeline'], samples, maxima.get('cpu.stat:usage_usec', -1)))
    )


def valid_resource_timeline(value, samples=RESOURCE_TIMELINE_LIMIT, maximum_cpu=MAX_EXACT_NUMBER):
    if not isinstance(value, dict) or set(value) != {'points', 'limited'} or type(value['limited']) is not bool:
        return False
    points = value['points']
    if (not isinstance(points, list) or len(points) > min(samples, RESOURCE_TIMELINE_LIMIT)
            or not points and value['limited']):
        return False
    last_ms, last_cpu = -1, 0
    for point in points:
        if (not isinstance(point, dict) or set(point) != {'elapsedMs', 'cpuUsageUsec', 'memoryCurrentBytes'}
                or any(type(field) is not int for field in point.values())
                or not last_ms < point['elapsedMs'] <= RESOURCE_TIMELINE_MAX_MS
                or not last_cpu <= point['cpuUsageUsec'] <= maximum_cpu
                or not 0 <= point['memoryCurrentBytes'] <= MAX_EXACT_NUMBER):
            return False
        last_ms, last_cpu = point['elapsedMs'], point['cpuUsageUsec']
    return True


def valid_diagnostic_locations(value):
    if (not isinstance(value, dict) or set(value) != {'items', 'limited'} or
            type(value['limited']) is not bool or not isinstance(value['items'], list) or
            len(value['items']) > DIAGNOSTIC_LOCATION_LIMIT):
        return False
    seen = set()
    for item in value['items']:
        if (not isinstance(item, dict) or set(item) != {'file', 'line', 'column', 'code'} or
                not diagnostic_path(item['file']) or not isinstance(item['code'], str) or
                not item['code'].isascii() or DIAGNOSTIC_ERROR_CODE.fullmatch(item['code'].encode('ascii')) is None or
                any(type(item[key]) is not int or not 1 <= item[key] <= 1_000_000 for key in ('line', 'column'))):
            return False
        location = (item['file'], item['line'], item['column'], item['code'])
        if location in seen:
            return False
        seen.add(location)
    return True


def valid_diagnostic_stack_frames(value, scanned, stack_runtime):
    suffixes = STACK_SUFFIXES.get(stack_runtime)
    if (suffixes is None or not isinstance(value, dict) or set(value) != {'items', 'limited'} or
            type(value['limited']) is not bool or not isinstance(value['items'], list) or
            len(value['items']) > DIAGNOSTIC_LOCATION_LIMIT or
            (scanned == 0 and (value['items'] or value['limited']))):
        return False
    seen = set()
    keys = {'file', 'line', 'column'} if stack_runtime == 'node' else {'file', 'line'}
    for item in value['items']:
        if not isinstance(item, dict) or set(item) != keys:
            return False
        coordinates = [item['line'], item['column']] if 'column' in item else [item['line']]
        if not diagnostic_path(item['file'], suffixes) or any(type(n) is not int or not 1 <= n <= 1_000_000 for n in coordinates):
            return False
        position = (item['file'], *coordinates)
        if position in seen:
            return False
        seen.add(position)
    return True


def monitored_process(argv, deadline, diagnostics, group, options, *, readiness=None, publish_resources=None):
    stderr = subprocess.PIPE if diagnostics.output is not None else subprocess.STDOUT
    process = subprocess.Popen(argv, **(options | {'stdout': subprocess.PIPE, 'stderr': stderr}))
    try:
        with selectors.DefaultSelector() as selector:
            for stream, pipe in (('stdout', process.stdout), ('stderr', process.stderr)):
                if pipe is not None:
                    os.set_blocking(pipe.fileno(), False)
                    selector.register(pipe, selectors.EVENT_READ, stream)
            started = time.monotonic()
            end, next_sample = started + deadline, 0
            next_publication = started
            last_published_point = None
            ready_until = min(end, time.monotonic() + 20)
            while selector.get_map() or process.poll() is None:
                now = time.monotonic()
                if now >= next_sample:
                    diagnostics.sample(group, int((now - started) * 1000))
                    next_sample = now + 0.2
                    if publish_resources is not None and now >= next_publication:
                        if diagnostics.latest_point and diagnostics.latest_point != last_published_point:
                            timeline = diagnostics.summary()['resourceTimeline']
                            if diagnostics.output is None:
                                publish_resources(timeline)
                            else:
                                publish_resources(timeline, diagnostics.output.snapshot())
                            last_published_point = diagnostics.latest_point
                        next_publication = now + 1
                    if readiness is not None and process.poll() is None:
                        cgroup = str(group).removeprefix('/sys/fs/cgroup')
                        if readiness.ready:
                            readiness.refresh_previews(cgroup, now)
                        else:
                            if now >= ready_until:
                                raise subprocess.TimeoutExpired(argv, deadline)
                            readiness.publish_if_ready(cgroup)
                if now >= end:
                    raise subprocess.TimeoutExpired(argv, deadline)
                for key, _ in selector.select(min(0.1, end - now)):
                    block = os.read(key.fd, 65536)
                    if block:
                        if diagnostics.output is None:
                            diagnostics.consume(block)
                        else:
                            diagnostics.consume(block, key.data, int((time.monotonic() - started) * 1000))
                    else:
                        selector.unregister(key.fileobj)
            code = process.wait(timeout=max(0.01, end - time.monotonic()))
            if diagnostics.timeline is not None:
                diagnostics.sample(group, int((time.monotonic() - started) * 1000))
            return subprocess.CompletedProcess(argv, code)
    finally:
        process.stdout.close()
        if process.stderr is not None:
            process.stderr.close()
        if process.poll() is None:
            process.kill()
            process.wait(timeout=5)


def persist_diagnostics(rootfs, directory, binding, status, code, diagnostics):
    # Authoritative execution/cleanup receipts are committed first. Optional
    # telemetry must never turn a completed task into a host failure, including
    # a workspace that exhausted its hard quota. Readers must parse the entire
    # sidecar; missing or incomplete telemetry is unavailable, never zero.
    try:
        rootfs.write_metadata(directory, DIAGNOSTICS,
                              {'schemaVersion': 1, **binding, 'status': status, 'runtimeExitCode': code,
                               **diagnostics.summary()})
    except OSError:
        return False
    return True


def execute(bundle, workspace_id, run_id, deadline, *, diagnostics=None, cgroup_parent=None, readiness=None,
            control=None, slot=None, publish_resources=None):
    if cgroup_parent is not None and (control is None or not control.valid_scope(cgroup_parent, workspace_id, slot)):
        refuse('DELEGATION_UNAVAILABLE')
    state = bundle / '.runner-state'
    state.mkdir(mode=0o700)
    name = 'whaledeck-dev-' + workspace_id.replace('-', '') + '-' + run_id
    prefix = [RUNC, '--root', str(state)]
    options = {'stdin': subprocess.DEVNULL, 'stdout': subprocess.DEVNULL, 'stderr': subprocess.DEVNULL,
               'env': {'PATH': '/usr/bin:/bin', 'LANG': 'C'}}
    diagnostics = diagnostics if diagnostics is not None else ExecutionDiagnostics()
    group = Path('/sys/fs/cgroup' + cgroup_parent) / 'workload' if cgroup_parent is not None else None
    if readiness is not None and group is None:
        refuse('DELEGATION_UNAVAILABLE')

    def delete_runtime():
        try:
            subprocess.run(prefix + ['delete', '--force', name], timeout=15, check=True, **options)
        except (OSError, subprocess.SubprocessError):
            refuse('CLEANUP_UNCONFIRMED')

    try:
        job = monitored_process(prefix + ['run', '--bundle', str(bundle), name], deadline, diagnostics, group,
                                options, readiness=readiness, publish_resources=publish_resources)
    except subprocess.TimeoutExpired:
        delete_runtime()
        status, code = 'TimedOut', None
    except OSError:
        if readiness is not None:
            delete_runtime()
        raise
    else:
        code = job.returncode
        if code == 0 and readiness is not None and not readiness.ready:
            code = 1
        status = 'Succeeded' if code == 0 else 'Failed'
    if (code is not None and code < 0) or any(state.iterdir()):
        refuse('CLEANUP_UNCONFIRMED')
    return status, code


@contextlib.contextmanager
def lock_run(directory, *, wait=False, shared=False):
    try:
        fcntl.flock(directory, (fcntl.LOCK_SH if shared else fcntl.LOCK_EX) | (0 if wait else fcntl.LOCK_NB))
    except BlockingIOError:
        refuse('BUSY')
    try:
        yield
    finally:
        fcntl.flock(directory, fcntl.LOCK_UN)


def require_request(driver, directory, binding):
    try:
        recorded = driver.read_json(directory, REQUEST, 512)
    except FileNotFoundError:
        refuse('INTERRUPTED')
    if recorded != binding:
        refuse('REQUEST_CONFLICT')


def observation_options(request):
    return {'capture_source': request.get('captureSource', False),
            'capture_diagnostics': request.get('captureDiagnostics', False),
            'capture_locations': request.get('captureDiagnosticLocations', False),
            'capture_stack_frames': request.get('captureStackFrames', False),
            'capture_dependency_locks': request.get('captureDependencyLocks', False),
            'capture_resource_timeline': request.get('captureResourceTimeline', False),
            'stack_runtime': request['runtime'],
            'workspace_services': request.get('workspaceServices', False) and request['runtime'] != 'code-server'}


def terminal_result(driver, directory, binding, spec, *, capture_source=False, capture_diagnostics=False,
                    capture_locations=False, capture_stack_frames=False, capture_dependency_locks=False,
                    stack_runtime='dotnet', capture_resource_timeline=False, workspace_services=False):
    try:
        result = driver.read_json(directory, RESULT, RECEIPT_LIMIT)
    except FileNotFoundError:
        return None
    state, code = result.get('status'), result.get('runtimeExitCode')
    expected = set(binding) | {'status', 'runtimeExitCode'} | ({'testReport'} if spec else set())
    if 'source' in result and capture_source:
        source = result['source']
        required = {'fingerprint'} | ({'dependencyLocks'} if capture_dependency_locks else set())
        if (not isinstance(source, dict) or not required <= set(source) <= required | {'changedDuringRun'}
                or not valid_source_digest(source['fingerprint'])
                or (capture_dependency_locks and not valid_dependency_locks(source['dependencyLocks']))
                or ('changedDuringRun' in source and
                    (type(source['changedDuringRun']) is not bool or state not in ('Succeeded', 'Failed', 'TimedOut')))):
            refuse('RECEIPT_INVALID')
        expected.add('source')
    if 'diagnostics' in result and capture_diagnostics:
        if state not in ('Succeeded', 'Failed', 'TimedOut') or not valid_diagnostics_summary(
                result['diagnostics'], capture_locations=capture_locations, capture_stack_frames=capture_stack_frames,
                stack_runtime=stack_runtime, capture_resource_timeline=capture_resource_timeline):
            refuse('RECEIPT_INVALID')
        expected.add('diagnostics')
    if (set(result) != expected
            or any(result.get(key) != value for key, value in binding.items())
            or state not in ('Succeeded', 'Failed', 'TimedOut', 'Cancelled', 'Interrupted', 'DependencyFailed')
            or (state in ('TimedOut', 'Cancelled', 'Interrupted', 'DependencyFailed') and code is not None)
            or (state == 'DependencyFailed' and not workspace_services)
            or (state in ('Succeeded', 'Failed') and (
                type(code) is not int or not 0 <= code <= 255 or (code == 0) != (state == 'Succeeded')))
            or (spec and not valid_report(result.get('testReport'), spec, state))):
        refuse('RECEIPT_INVALID')
    return result


def read_result(driver, directory, binding, spec, **options):
    with lock_run(directory):
        require_request(driver, directory, binding)
        result = terminal_result(driver, directory, binding, spec, **options)
        if result is None:
            refuse('INTERRUPTED')
        return result


def persist_result(driver, rootfs, directory, binding, status, code=None, *, report=None, source=None, diagnostics=None):
    result = dict(binding, status=status, runtimeExitCode=code)
    if report is not None:
        result['testReport'] = report
    if source is not None:
        result['source'] = source
    if diagnostics is not None:
        result['diagnostics'] = diagnostics
    staging = '.result-' + uuid.uuid4().hex
    try:
        rootfs.write_metadata(directory, staging, result)
        driver.files.exchange(directory, staging, directory, RESULT, 1)
        os.fsync(directory)
    finally:
        with contextlib.suppress(FileNotFoundError):
            os.unlink(staging, dir_fd=directory)
    return result


@contextlib.contextmanager
def open_run(driver, rootfs, payload, binding):
    with contextlib.ExitStack() as stack:
        try:
            runs = stack.enter_context(driver.opened(payload, RUNS, DIRECTORY))
            rootfs.private_directory(runs)
            directory = stack.enter_context(driver.opened(runs, binding['runId'], DIRECTORY))
            rootfs.private_directory(directory)
        except FileNotFoundError:
            refuse('NOT_FOUND')
        yield directory


def discard_bundle(driver, rootfs, directory, name='bundle'):
    try:
        with driver.opened(directory, name, DIRECTORY) as bundle:
            info = rootfs.private_directory(bundle)
            path = os.readlink(f'/proc/self/fd/{bundle}')
            if not os.path.isabs(path) or not os.path.samestat(info, os.stat(path, follow_symlinks=False)):
                refuse('CLEANUP_UNCONFIRMED')
    except FileNotFoundError:
        # Confirm a missing slot, rather than a directory disappearing during
        # verification. Other errors such as symlinks/mounts fail closed.
        try:
            os.stat(name, dir_fd=directory, follow_symlinks=False)
        except FileNotFoundError:
            return
        refuse('CLEANUP_UNCONFIRMED')
    with open('/proc/self/mountinfo', encoding='utf-8') as stream:
        mounts = stream.read(1024 * 1024 + 1)
    if len(mounts) > 1024 * 1024:
        refuse('CLEANUP_UNCONFIRMED')
    for line in mounts.splitlines():
        mount = re.sub(r'\\([0-7]{3})', lambda value: chr(int(value[1], 8)), line.split()[4])
        if mount == path or mount.startswith(path + '/'):
            refuse('CLEANUP_UNCONFIRMED')
    shutil.rmtree(name, dir_fd=directory)
    os.fsync(directory)


def observe(driver, isolation, rootfs, request, *, ide=None):
    _, binding = request_binding(driver, isolation, rootfs, request, ide=ide)
    with driver.attested_payload(request['storage']) as (payload, _):
        try:
            fcntl.flock(payload, fcntl.LOCK_SH | fcntl.LOCK_NB)
        except BlockingIOError:
            refuse('BUSY')
        with open_run(driver, rootfs, payload, binding) as directory:
            return read_result(driver, directory, binding, report_spec(request), **observation_options(request))


def publish_live_resources(rootfs, directory, binding, timeline, output=None, *, include_output=False):
    if not timeline['points']:
        return
    try:
        with lock_run(directory):
            clear_live_resources(directory, staging_only=True)
            record = {**binding, 'recordedNs': time.monotonic_ns(), 'resourceTimeline': timeline}
            if include_output:
                record['outputLog'] = output
            flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC
            fd = os.open(LIVE_RESOURCES_STAGING, flags, 0o600, dir_fd=directory)
            with os.fdopen(fd, 'wb') as stream:
                stream.write(rootfs.canonical(record))
            os.replace(LIVE_RESOURCES_STAGING, LIVE_RESOURCES, src_dir_fd=directory, dst_dir_fd=directory)
    except (OSError, RunError):
        # This snapshot is expendable and cannot affect the terminal receipt.
        pass


def clear_live_resources(directory, *, staging_only=False):
    names = (LIVE_RESOURCES_STAGING,) if staging_only else (LIVE_RESOURCES, LIVE_RESOURCES_STAGING)
    for name in names:
        with contextlib.suppress(OSError):
            os.unlink(name, dir_fd=directory)


def read_live_resources(driver, isolation, rootfs, control, request):
    _, binding = request_binding(driver, isolation, rootfs, request)
    if not request.get('captureResourceTimeline'):
        refuse('REQUEST_INVALID')
    pending = dict(binding, resourceTimeline=None)
    include_output = request.get('captureOutput', False)
    if include_output:
        pending['outputLog'] = None
    with driver.attested_payload(request['storage']) as (payload, proof):
        driver.require_active(request['storage'], proof)
        try:
            fcntl.flock(payload, fcntl.LOCK_SH | fcntl.LOCK_NB)
        except BlockingIOError:
            refuse('BUSY')
        with open_run(driver, rootfs, payload, binding) as directory, lock_run(directory, shared=True):
            require_request(driver, directory, binding)
            if terminal_result(driver, directory, binding, report_spec(request), **observation_options(request)) is not None:
                return pending
            try:
                recorded = driver.read_json(directory, LIVE_RESOURCES, LIVE_RESOURCES_LIMIT)
            except FileNotFoundError:
                return pending
            if (set(recorded) != set(pending) | {'recordedNs'}
                    or any(recorded.get(key) != value for key, value in binding.items())
                    or type(recorded['recordedNs']) is not int or not valid_resource_timeline(recorded['resourceTimeline'])
                    or (recorded.get('outputLog') is not None and not valid_output_log(recorded['outputLog']))):
                refuse('RECEIPT_INVALID')
            if (not 0 <= time.monotonic_ns() - recorded['recordedNs'] <= LIVE_RESOURCES_MAX_AGE_NS
                    or not control.active_workload(driver, directory, refuse=refuse,
                                                   workspace=request['storage']['workspaceId'], slot=run_slot(request))):
                return pending
            return {key: recorded[key] for key in pending}


def artifact(driver, isolation, rootfs, request, *, retire):
    if set(request) != {'run', 'requestSha256', 'artifactSha256', 'size'} or not isinstance(request['run'], dict):
        refuse('REQUEST_INVALID')
    run = request['run']
    _, binding = request_binding(driver, isolation, rootfs, run)
    spec = report_spec(run)
    if (not spec or type(request['size']) is not int or not 0 < request['size'] <= REPORT_LIMIT
            or not isinstance(request['artifactSha256'], str) or not re.fullmatch(r'[a-f0-9]{64}', request['artifactSha256'])):
        refuse('REQUEST_INVALID')
    if binding['requestSha256'] != request['requestSha256']:
        refuse('REQUEST_CONFLICT')
    manifest = {'format': spec[0], 'state': 'Present', 'size': request['size'], 'sha256': request['artifactSha256']}
    with driver.attested_payload(run['storage']) as (payload, _):
        with open_run(driver, rootfs, payload, binding) as directory, lock_run(directory):
            require_request(driver, directory, binding)
            result = terminal_result(driver, directory, binding, spec, **observation_options(run))
            if result is None:
                refuse('INTERRUPTED')
            if result['testReport'] != manifest:
                refuse('REPORT_CONFLICT')
            proof = dict(binding, testReport=manifest)
            try:
                retired = driver.read_json(directory, REPORT_RETIRED, 1024)
            except FileNotFoundError:
                retired = None
            if retired is not None and retired != proof:
                refuse('REPORT_CHANGED')
            if retired and not retire:
                refuse('REPORT_RETIRED')
            try:
                visible = os.stat(REPORT, dir_fd=directory, follow_symlinks=False)
                if not stat.S_ISREG(visible.st_mode):
                    refuse('REPORT_CHANGED')
                with driver.opened(directory, REPORT, READ) as descriptor:
                    entry = os.fstat(descriptor)
                    if not os.path.samestat(visible, entry):
                        refuse('REPORT_CHANGED')
                    raw = driver.read_file(descriptor, manifest['size'], private=True)
                    if (len(raw) != manifest['size'] or hashlib.sha256(raw).hexdigest() != manifest['sha256']
                            or not same_report_file(entry, os.fstat(descriptor))):
                        refuse('REPORT_CHANGED')
                    if not retire:
                        return raw
                    if not retired:
                        # Recover a process cut during staging without accumulating orphan files.
                        with contextlib.suppress(FileNotFoundError):
                            os.unlink(REPORT_RETIRE_STAGING, dir_fd=directory)
                        try:
                            rootfs.write_metadata(directory, REPORT_RETIRE_STAGING, proof)
                            driver.files.exchange(directory, REPORT_RETIRE_STAGING, directory, REPORT_RETIRED, 1)
                            os.fsync(directory)
                        finally:
                            with contextlib.suppress(FileNotFoundError):
                                os.unlink(REPORT_RETIRE_STAGING, dir_fd=directory)
                    if not same_report_file(entry, os.stat(REPORT, dir_fd=directory, follow_symlinks=False)):
                        refuse('REPORT_CHANGED')
                    os.unlink(REPORT, dir_fd=directory)
            except FileNotFoundError:
                if not retired:
                    refuse('REPORT_CHANGED')
            except OSError as error:
                if error.errno in (errno.ELOOP, errno.EXDEV):
                    refuse('REPORT_CHANGED')
                raise
            os.fsync(directory)
            return proof


def same_report_file(before, after):
    return (os.path.samestat(before, after) and before.st_size == after.st_size
            and before.st_mtime_ns == after.st_mtime_ns and before.st_ctime_ns == after.st_ctime_ns)


def reconcile(driver, isolation, rootfs, control, request, *, stop, ide=None):
    _, binding = request_binding(driver, isolation, rootfs, request, ide=ide)
    with driver.attested_payload(request['storage']) as (payload, _):
        with open_run(driver, rootfs, payload, binding) as directory, lock_run(directory):
            require_request(driver, directory, binding)
            spec = report_spec(request)
            options = observation_options(request)
            result = terminal_result(driver, directory, binding, spec, **options)
            if result is not None:
                return result
            status = control.settle(driver, directory, stop=stop, refuse=refuse,
                                    workspace=request['storage']['workspaceId'], slot=run_slot(request))
            if ide is not None:
                ide.withdraw(request['storage']['workspaceId'], binding['runId'])
            discard_bundle(driver, rootfs, directory)
            clear_live_resources(directory)
            if spec:
                for name in os.listdir(directory):
                    if name == REPORT or re.fullmatch(r'\.report-[a-f0-9]{32}', name):
                        os.unlink(name, dir_fd=directory)
                os.fsync(directory)
            source = (surviving_source(driver, directory, capture_dependency_locks=options['capture_dependency_locks'])
                      if options['capture_source'] else None)
            return persist_result(driver, rootfs, directory, binding, status, report=report_unavailable(spec), source=source)


def run_slot(request):
    parallel = request.get('parallelSlot')
    if type(parallel) is int and parallel in (1, 2):
        return f'branch{parallel}'
    return 'ide' if request['runtime'] == 'code-server' else 'task'


@contextlib.contextmanager
def postgres_dependency(driver, isolation, rootfs, unpacker, namespace, bundle, cache, proof,
                        service, parent, run_id, config):
    postgres = load('whaledeck-development-runner-postgres.py')
    with contextlib.ExitStack() as stack:
        service_bundle = workspace_directory(driver, rootfs, bundle, 'postgres-container', proof)
        stack.callback(os.close, service_bundle)
        data = workspace_directory(driver, rootfs, bundle, 'postgres-data', proof)
        stack.callback(os.close, data)
        work = workspace_directory(driver, rootfs, data, 'work', proof)
        stack.callback(os.close, work)
        sockets = workspace_directory(driver, rootfs, work, 'socket', proof)
        stack.callback(os.close, sockets)
        os.fchown(work, postgres.UID, postgres.UID)
        os.fchown(sockets, postgres.UID, postgres.UID)
        os.fchmod(sockets, 0o755)

        image = service['image']
        digest = rootfs.reference_digest(image)[7:]
        try:
            source = stack.enter_context(driver.opened(cache, digest, DIRECTORY))
        except FileNotFoundError:
            raise ServiceDependencyError('POSTGRES_IMAGE_UNAVAILABLE') from None
        rootfs.materialize(driver.files, source, service_bundle, image, lambda fd, staged, output:
            unpacker.unpack(driver.files, rootfs, isolation, fd, staged, output, cgroup_parent=parent))
        with namespace.project(data, service_bundle, os.fstat(data).st_ino) as projected:
            try:
                with postgres.launch(isolation, rootfs, driver.files, service_bundle, projected, image,
                                     parent, sockets, run_id):
                    postgres.mount_client(config, sockets)
                    yield
            except postgres.ServiceError as error:
                if str(error) in ('POSTGRES_INITIALIZATION_FAILED', 'POSTGRES_START_FAILED', 'POSTGRES_READY_TIMEOUT'):
                    raise ServiceDependencyError(str(error)) from None
                refuse(str(error))


@contextlib.contextmanager
def image_cache(driver):
    paths = load('whaledeck-runtime-cache-paths.py')
    with paths.RuntimeCachePaths(driver.files, driver).directory(legacy=IMAGE_ROOT, read_only=True) as (descriptor, _):
        yield descriptor


def start(driver, isolation, rootfs, unpacker, request, *, cgroup_parent=None, control=None, ide=None):
    image, binding = request_binding(driver, isolation, rootfs, request, ide=ide)
    ide_digest = rootfs.reference_digest(image) if ide is not None else None
    if (ide is not None and cgroup_parent is None) or (cgroup_parent is not None and control is None):
        refuse('DELEGATION_UNAVAILABLE')
    slot = run_slot(request)
    shared = cgroup_parent is not None and control.shared_budget(driver, cgroup_parent, request, slot=slot, refuse=refuse)
    parallel = 'parallelSlot' in request
    if (parallel or request.get('workspaceServices')) and not shared:
        refuse('DELEGATION_UNAVAILABLE')
    spec = report_spec(request)
    capture_source = request.get('captureSource', False)
    capture_diagnostics = request.get('captureDiagnostics', False)
    capture_locations = request.get('captureDiagnosticLocations', False)
    capture_stack_frames = request.get('captureStackFrames', False)
    options = observation_options(request)
    postgres_service = (rootfs.decode(request['environment'])['services'][0]
                        if request.get('workspaceServices') and ide is None else None)
    source_reader = (load('whaledeck-development-source.py')
                     if parallel or capture_source or capture_locations or capture_stack_frames else None)
    run_id = binding['runId']
    enforce_staging_quota()
    namespace = isolation.RunnerMountNamespace()
    files = driver.files
    with driver.attested_payload(request['storage']) as (payload, proof), contextlib.ExitStack() as stack:
        driver.require_active(request['storage'], proof)
        try:
            # The payload lock fences publishers and legacy runners.
            fcntl.flock(payload, (fcntl.LOCK_SH if shared else fcntl.LOCK_EX) | fcntl.LOCK_NB)
            if ide is None:
                # Shared-budget ordinary tasks write the original tree. Hold a
                # read lock for branch runs and a write lock for ordinary tasks.
                work = stack.enter_context(driver.opened(payload, 'work', DIRECTORY))
                fcntl.flock(work, (fcntl.LOCK_SH if parallel else fcntl.LOCK_EX) | fcntl.LOCK_NB)
        except BlockingIOError:
            refuse('BUSY')
        runs = workspace_directory(driver, rootfs, payload, RUNS, proof)
        stack.callback(os.close, runs)
        try:
            os.mkdir(run_id, mode=0o700, dir_fd=runs)
        except FileExistsError:
            with driver.opened(runs, run_id, DIRECTORY) as directory:
                rootfs.private_directory(directory)
                return read_result(driver, directory, binding, spec, **options)
        os.fsync(runs)
        directory = stack.enter_context(driver.opened(runs, run_id, DIRECTORY))
        rootfs.private_directory(directory)
        with lock_run(directory):
            if cgroup_parent:
                control.record(driver, rootfs, directory, cgroup_parent,
                               workspace=proof['workspaceId'], slot=slot)
            rootfs.write_metadata(directory, REQUEST, binding)
        verify_work(driver, payload, proof)
        digest = rootfs.reference_digest(image)[7:]
        cache = stack.enter_context(image_cache(driver))
        rootfs.private_directory(cache)
        source = stack.enter_context(driver.opened(cache, digest, DIRECTORY))
        bundle = workspace_directory(driver, rootfs, directory, 'bundle', proof)
        stack.callback(os.close, bundle)
        output = None
        projection, projection_inode = payload, proof['payloadInode']
        try:
            rootfs.materialize(files, source, bundle, image, lambda fd, staged, output:
                unpacker.unpack(files, rootfs, isolation, fd, staged, output, cgroup_parent=cgroup_parent))
            if parallel:
                projection = workspace_directory(driver, rootfs, bundle, 'snapshot', proof)
                stack.callback(os.close, projection)
                target = workspace_directory(driver, rootfs, projection, 'work', proof)
                stack.callback(os.close, target)
                copy_parallel_worktree(driver, source_reader, work, target, proof)
                projection_inode = os.fstat(projection).st_ino
        except (OSError, files.Rejected, RunError, rootfs.RootfsError, unpacker.UnpackError) as error:
            if str(error) != 'WORKSPACE_UNPACK_CLEANUP_UNCONFIRMED':
                shutil.rmtree('bundle', dir_fd=directory)
                os.fsync(directory)
            raise
        status, code = 'DependencyFailed', None
        before = after = summary = None
        with contextlib.suppress(ServiceDependencyError), namespace.project(projection, bundle, projection_inode) as projected:
            verify_work(driver, projected, proof)
            config = isolation.oci_config(files, bundle, projected, request['argv'], RUN_UID, request['cpuMillis'],
                                          request['memoryMiB'], rootfs_policy=rootfs, runtime_image=image,
                                          dotnet_toolchain=ide is not None and ide_digest in ide.DOTNET_IMAGES)
            if spec:
                output = workspace_directory(driver, rootfs, bundle, 'test-output', proof)
                stack.callback(os.close, output)
                os.fchown(output, RUN_UID, RUN_UID)
                config['mounts'].append({
                    'destination': REPORT_SLOT, 'type': 'bind',
                    'source': os.path.join(os.readlink(f'/proc/self/fd/{bundle}'), 'test-output'),
                    'options': ['bind', 'rw', 'nosuid', 'nodev', 'noexec', 'rprivate'],
                })
                if spec == ('JUnit', 'python-coverage'):
                    config['process']['env'].append('COVERAGE_FILE=' + REPORT_SLOT + '/.coverage')
            if cgroup_parent:
                config['linux']['cgroupsPath'] = cgroup_parent + '/workload'
            diagnostics = ExecutionDiagnostics(capture_locations=capture_locations, capture_stack_frames=capture_stack_frames,
                                               stack_runtime=request['runtime'],
                                               capture_resource_timeline=options['capture_resource_timeline'],
                                               capture_output=request.get('captureOutput', False))
            with contextlib.ExitStack() as execution:
                if postgres_service is not None:
                    execution.enter_context(postgres_dependency(driver, isolation, rootfs, unpacker, namespace, bundle,
                                                                  cache, proof, postgres_service, cgroup_parent, run_id, config))
                readiness = None
                if ide is not None:
                    readiness = execution.enter_context(ide.stage(proof['workspaceId'], run_id, RUN_UID))
                    readiness.configure(config)
                    isolation.configure_ide_terminal(config)
                    ide.configure_debugger(config, ide_digest)
                rootfs.write_metadata(bundle, 'config.json', config)
                before = (source_snapshot(driver, projected, source_reader,
                                          capture_dependency_locks=options['capture_dependency_locks'])
                          if capture_source else None)
                if before is not None:
                    with lock_run(directory, wait=True):
                        existing = terminal_result(driver, directory, binding, spec, **options)
                        if existing is not None:
                            return existing
                        preserve_source_snapshot(driver, rootfs, directory, before)
                publish_resources = (functools.partial(publish_live_resources, rootfs, directory, binding,
                                                       include_output=request.get('captureOutput', False))
                                     if shared and options['capture_resource_timeline'] else None)
                status, code = execute(Path(os.readlink(f'/proc/self/fd/{bundle}')), proof['workspaceId'],
                                       run_id, request['deadlineSeconds'], diagnostics=diagnostics,
                                       cgroup_parent=cgroup_parent, readiness=readiness, control=control, slot=slot,
                                       publish_resources=publish_resources)
                after = source_snapshot(driver, projected, source_reader) if before is not None else None
                summary = diagnostics.summary() if capture_diagnostics else None
                if capture_locations:
                    summary['locations'] = diagnostics.verified_locations(driver, projected, source_reader)
                if capture_stack_frames:
                    summary['stackFrames'] = diagnostics.verified_stack_frames(driver, projected, source_reader)
        with lock_run(directory, wait=True):
            existing = terminal_result(driver, directory, binding, spec, **options)
            if existing is not None:
                return existing
            report = (seal_report(driver, output, directory, spec) if output is not None and code is not None
                      else report_unavailable(spec))
            discard_bundle(driver, rootfs, directory)
            clear_live_resources(directory)
            result = persist_result(driver, rootfs, directory, binding, status, code, report=report,
                                    source=source_result(before, after),
                                    diagnostics=summary)
            if status != 'DependencyFailed':
                persist_diagnostics(rootfs, directory, binding, status, code, diagnostics)
            return result


def load(filename):
    path = Path(__file__).with_name(filename)
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1
            or info.st_mode & 0o7022 or not 0 < info.st_size <= 256 * 1024):
        raise PermissionError()
    spec = importlib.util.spec_from_file_location(filename[:-3], path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def delegated_parent(control, request):
    with open('/proc/self/cgroup', encoding='ascii') as stream:
        match = SERVICE_CGROUP.fullmatch(stream.read(4097))
    if not match or not control.valid_scope(match[1], request['storage']['workspaceId'], run_slot(request)):
        refuse('DELEGATION_UNAVAILABLE')
    parent = match[1]
    available = (Path('/sys/fs/cgroup' + parent) / 'cgroup.controllers').read_text(encoding='ascii').split()
    if not {'cpu', 'memory', 'pids'} <= set(available):
        refuse('DELEGATION_UNAVAILABLE')
    return parent


def main():
    if os.geteuid() != 0 or sys.argv[1:] not in (
            [], ['observe'], ['service-start'], ['service-observe'], ['service-cancel'], ['service-reclaim'],
            ['service-readtest'], ['service-retiretest'], ['service-resources']):
        return 2
    try:
        files = load('whaledeck-files.py')
        storage = load('whaledeck-development-storage.py')
        quota = load('whaledeck-development-project-quota.py')
        isolation = load('whaledeck-development-runner-isolation.py')
        rootfs = load('whaledeck-development-rootfs.py')
        unpacker = load('whaledeck-development-unpack.py')
        control = load('whaledeck-development-runner-control.py')
    except (ImportError, OSError):
        print('WORKSPACE_RUN_HELPER_UNAVAILABLE', file=sys.stderr)
        return 2
    try:
        mode = sys.argv[1] if len(sys.argv) == 2 else ''
        limit = REQUEST_LIMIT + (512 if mode in ('service-readtest', 'service-retiretest') else 0)
        raw = sys.stdin.buffer.read(limit + 1)
        if not 0 < len(raw) <= limit:
            refuse('REQUEST_INVALID')
        driver = storage.WorkspaceStorage(files, quota=quota, sandboxed=mode.startswith('service-'),
                                          read_only=mode == 'service-resources')
        request = rootfs.decode(raw)
        ide = load('whaledeck-development-runner-ide.py') if request.get('runtime') == 'code-server' else None
        if mode in ('service-readtest', 'service-retiretest'):
            result = artifact(driver, isolation, rootfs, request, retire=mode == 'service-retiretest')
            if mode == 'service-readtest':
                sys.stdout.buffer.write(result)
                return 0
        elif mode in ('observe', 'service-observe'):
            result = observe(driver, isolation, rootfs, request, ide=ide)
        elif mode == 'service-resources':
            result = read_live_resources(driver, isolation, rootfs, control, request)
        elif mode in ('service-cancel', 'service-reclaim'):
            result = reconcile(driver, isolation, rootfs, control, request, stop=mode == 'service-cancel', ide=ide)
        else:
            if mode == 'service-start':
                driver.validate_request(request.get('storage'))
            parent = delegated_parent(control, request) if mode == 'service-start' else None
            result = start(driver, isolation, rootfs, unpacker, request, cgroup_parent=parent, control=control, ide=ide)
        print(json.dumps(dict(result, inputSha256=hashlib.sha256(raw).hexdigest()), separators=(',', ':')))
        return 0
    except (RunError, files.Rejected, rootfs.RootfsError, unpacker.UnpackError) as error:
        code = str(error)
        if not re.fullmatch(r'WORKSPACE_[A-Z_]{1,64}', code):
            code = 'WORKSPACE_RUN_REFUSED'
    except OSError as error:
        code = 'WORKSPACE_RUN_CAPACITY' if error.errno in (errno.ENOSPC, errno.EDQUOT) else 'WORKSPACE_RUN_UNAVAILABLE'
    except (ValueError, RuntimeError, quota.QuotaError):
        code = 'WORKSPACE_RUN_REFUSED'
    print(code, file=sys.stderr)
    return 2


if __name__ == '__main__':
    sys.exit(main())
