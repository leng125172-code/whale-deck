#!/usr/bin/env python3
"""Start, observe or cancel one offline release scan and publish the finished ZIP."""

import argparse
import contextlib
import ctypes
import fcntl
import grp
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import shutil
import stat
import subprocess
import sys
import tempfile


STATE = Path('/var/lib/whaledeck-release-scan')
INPUT = Path('/var/lib/whaledeck-release-audit-inputs')
REPORTS = Path('/var/lib/whaledeck-release-audits')
SCAN_USER = 'whaledeck-release-scan'
SCAN_ID = re.compile(r'[a-f0-9]{32}\Z')
SHA = re.compile(r'[a-f0-9]{64}\Z')
FINAL = ('Succeeded', 'Failed', 'Canceled')
GIB = 1024 ** 3
REPORT_LIMIT = 256 * 1024 ** 2
EXCEPTION_LIMIT = 1024 ** 2
RENAME_NOREPLACE = 1


class ScanError(Exception):
    pass


def require(condition, code):
    if not condition:
        raise ScanError(code)


def sealed_directory(path):
    info = path.lstat()
    require(stat.S_ISDIR(info.st_mode) and info.st_uid == 0 and not info.st_mode & 0o022,
            'RELEASE_SCAN_DIRECTORY_UNSAFE')


@contextlib.contextmanager
def regular_file(path, owner):
    fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW | os.O_CLOEXEC)
    with os.fdopen(fd, 'rb') as stream:
        info = os.fstat(stream.fileno())
        require(stat.S_ISREG(info.st_mode) and info.st_uid == owner and info.st_nlink == 1
                and not info.st_mode & 0o022, 'RELEASE_SCAN_FILE_UNSAFE')
        yield stream, info


def atomic_write(path, value, *, group=0, mode=0o600):
    descriptor, temporary = tempfile.mkstemp(prefix='.pending-', dir=path.parent)
    try:
        with os.fdopen(descriptor, 'w', encoding='utf-8') as stream:
            os.fchown(stream.fileno(), 0, group)
            os.fchmod(stream.fileno(), mode)
            stream.write(value)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
        sync_directory(path.parent)
    finally:
        with contextlib.suppress(FileNotFoundError):
            os.unlink(temporary)


def sync_directory(path):
    fd = os.open(path, os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def publish_file(pending, target):
    """Commit the report with one name and preserve an existing digest entry."""
    libc = ctypes.CDLL(None, use_errno=True)
    directory = os.open(target.parent, os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        result = libc.renameat2(directory, os.fsencode(Path(pending).name),
                               directory, os.fsencode(target.name), RENAME_NOREPLACE)
        if result != 0:
            error = ctypes.get_errno()
            raise OSError(error, os.strerror(error))
    finally:
        os.close(directory)


def systemctl(*arguments):
    result = subprocess.run(['/usr/bin/systemctl', '--no-ask-password', *arguments], check=False,
                            stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=20)
    require(result.returncode == 0, 'RELEASE_SCAN_SERVICEMANAGER_UNAVAILABLE')
    return result.stdout


class Control:
    def __init__(self, state, inputs, reports, scan_uid, scan_gid, report_gid):
        self.state, self.inputs, self.reports = state, inputs, reports
        self.scan_uid, self.scan_gid, self.report_gid = scan_uid, scan_gid, report_gid

    def unit(self, job):
        return f'whaledeck-release-scan@{job}.service'

    def record(self, job, digest, state, code, report=None):
        data = {'jobId': job, 'releaseSha256': digest, 'state': state, 'code': code}
        if report is not None:
            data['reportSha256'] = report
        atomic_write(self.state / 'records' / job, json.dumps(data))
        return data

    def stored(self, job):
        try:
            with regular_file(self.state / 'records' / job, 0) as (stream, info):
                require(info.st_size <= 4096, 'RELEASE_SCAN_STATE_INVALID')
                return json.load(stream)
        except FileNotFoundError:
            return None

    def active(self):
        try:
            with regular_file(self.state / 'active', 0) as (stream, info):
                require(info.st_size == 32, 'RELEASE_SCAN_STATE_INVALID')
                job = stream.read().decode('ascii')
                require(SCAN_ID.fullmatch(job), 'RELEASE_SCAN_STATE_INVALID')
                return job
        except FileNotFoundError:
            return None

    def finish(self, job, digest, state, code, report=None):
        data = self.record(job, digest, state, code, report)
        if self.active() == job:
            self.clear_active(job)
        return data

    def clear_active(self, job):
        if self.active() != job:
            return
        # The caller has already observed the service exit or finished stopping it.
        self.remove_scratch(job)
        (self.state / 'active').unlink()
        sync_directory(self.state)

    def remove_scratch(self, job):
        work = self.state / 'work' / job
        if work.exists():
            require(shutil.rmtree.avoids_symlink_attacks, 'RELEASE_SCAN_CLEANUP_UNAVAILABLE')
            shutil.rmtree(work)
        (self.state / 'requests' / job).unlink(missing_ok=True)
        (self.state / 'requests' / (job + '.exceptions.json')).unlink(missing_ok=True)
        sync_directory(self.state / 'requests')
        sync_directory(self.state / 'work')

    def publish(self, path):
        sealed_directory(self.reports)
        try:
            with regular_file(path, self.scan_uid) as (source, info):
                require(0 < info.st_size <= REPORT_LIMIT, 'RELEASE_SCAN_REPORT_INVALID')
                fd, pending = tempfile.mkstemp(prefix='.scan-', dir=self.reports)
                try:
                    with os.fdopen(fd, 'wb') as destination:
                        digest = hashlib.sha256()
                        remaining = info.st_size
                        while remaining:
                            chunk = source.read(min(remaining, 1024 * 1024))
                            require(chunk, 'RELEASE_SCAN_REPORT_CHANGED')
                            remaining -= len(chunk)
                            digest.update(chunk)
                            destination.write(chunk)
                        require(not source.read(1), 'RELEASE_SCAN_REPORT_CHANGED')
                        after = os.fstat(source.fileno())
                        require(info.st_ctime_ns == after.st_ctime_ns, 'RELEASE_SCAN_REPORT_CHANGED')
                        os.fchown(destination.fileno(), 0, self.report_gid)
                        os.fchmod(destination.fileno(), 0o640)
                        destination.flush()
                        os.fsync(destination.fileno())
                    identity = digest.hexdigest()
                    target = self.reports / (identity + '.zip')
                    try:
                        publish_file(pending, target)
                    except FileExistsError:
                        with regular_file(target, 0) as (existing, metadata):
                            require(metadata.st_size == info.st_size and
                                    hashlib.file_digest(existing, 'sha256').hexdigest() == identity,
                                    'RELEASE_SCAN_REPORT_CONFLICT')
                    return identity
                finally:
                    Path(pending).unlink(missing_ok=True)
                    sync_directory(self.reports)
        except FileNotFoundError:
            return None

    def reconcile(self, job, data):
        if data['state'] in FINAL:
            self.clear_active(job)
            return data
        if self.active() != job:
            # The Start request did not reach systemd before the slot was reserved.
            self.remove_scratch(job)
            return self.record(job, data['releaseSha256'], 'Failed', 'RELEASE_SCAN_INTERRUPTED')
        status = dict(line.split('=', 1) for line in systemctl(
            'show', '--property=ActiveState,SubState,Result,Job,ExecMainCode,ExecMainStatus',
            self.unit(job)).splitlines() if '=' in line)
        active = status.get('ActiveState')
        if active in ('activating', 'reloading', 'deactivating') or status.get('SubState') == 'running' or status.get('Job', '') not in ('', '0'):
            if data['state'] == 'Canceling' and active != 'deactivating':
                systemctl('stop', '--no-block', self.unit(job))
            return data
        require(active in ('active', 'inactive', 'failed'), 'RELEASE_SCAN_SERVICEMANAGER_UNAVAILABLE')
        digest = data['releaseSha256']
        result = self.publish(self.state / 'work' / job / 'report.zip')
        if result is not None:
            return self.finish(job, digest, 'Succeeded', 'RELEASE_SCAN_COMPLETED', result)
        if data['state'] == 'Canceling':
            return self.finish(job, digest, 'Canceled', 'RELEASE_SCAN_CANCELED')
        code = 'RELEASE_SCAN_EXECUTION_FAILED' if active == 'failed' else 'RELEASE_SCAN_INTERRUPTED'
        if active == 'failed' and status.get('Result') == 'exit-code' and status.get('ExecMainCode') == '1':
            code = {'3': 'RELEASE_SCAN_DATABASE_INVALID', '4': 'RELEASE_SCAN_DATABASE_STALE',
                    '5': 'RELEASE_SCAN_EXCEPTION_INVALID'}.get(
                status.get('ExecMainStatus'), code)
        return self.finish(job, digest, 'Failed', code)

    def approved_exceptions(self, digest):
        directory = self.inputs / 'exceptions'
        sealed_directory(directory)
        try:
            with regular_file(directory / (digest + '.json'), 0) as (source, before):
                require(0 < before.st_size <= EXCEPTION_LIMIT, 'RELEASE_SCAN_EXCEPTION_INVALID')
                content = source.read(EXCEPTION_LIMIT + 1)
                after = os.fstat(source.fileno())
                require(len(content) == before.st_size and before.st_ctime_ns == after.st_ctime_ns,
                        'RELEASE_SCAN_EXCEPTION_INVALID')
                return content.decode('utf-8')
        except FileNotFoundError:
            return None

    def start(self, job, digest):
        current = self.active()
        if current is not None:
            data = self.stored(current)
            require(data is not None, 'RELEASE_SCAN_STATE_INVALID')
            require(self.reconcile(current, data)['state'] in FINAL, 'RELEASE_SCAN_BUSY')
        try:
            cache = self.inputs / 'grype-db' / '6'
            for path in (self.inputs, self.inputs / 'releases', cache.parent, cache):
                sealed_directory(path)
            with regular_file(self.inputs / 'releases' / (digest + '.tar'), 0) as (_, media):
                require(0 < media.st_size <= 48 * GIB, 'RELEASE_SCAN_MEDIA_INVALID')
            for name in ('syft.tar.gz', 'grype.tar.gz'):
                with regular_file(self.inputs / name, 0): pass
            with regular_file(cache / 'vulnerability.db', 0) as (_, db):
                require(0 < db.st_size <= 16 * GIB, 'RELEASE_SCAN_MEDIA_INVALID')
            with regular_file(cache / 'import.json', 0) as (_, metadata):
                require(0 < metadata.st_size <= 64 * 1024, 'RELEASE_SCAN_MEDIA_INVALID')
        except FileNotFoundError:
            return self.record(job, digest, 'Failed', 'RELEASE_SCAN_INPUT_UNAVAILABLE')
        except (ScanError, OSError):
            return self.record(job, digest, 'Failed', 'RELEASE_SCAN_INPUT_INVALID')
        if shutil.disk_usage(self.state / 'work').free < 4 * media.st_size + db.st_size + GIB:
            return self.record(job, digest, 'Failed', 'RELEASE_SCAN_SPACE_INSUFFICIENT')
        try:
            exceptions = self.approved_exceptions(digest)
        except (ScanError, OSError, UnicodeDecodeError):
            return self.record(job, digest, 'Failed', 'RELEASE_SCAN_EXCEPTION_INVALID')
        work = self.state / 'work' / job
        # A crash before reserving the slot can leave an unused job directory.
        # No service can start until both the record and the reservation exist.
        if work.exists():
            self.remove_scratch(job)
        work.mkdir(mode=0o700)
        os.chown(work, self.scan_uid, self.scan_gid)
        atomic_write(self.state / 'requests' / job, digest, group=self.scan_gid, mode=0o640)
        if exceptions is not None:
            atomic_write(self.state / 'requests' / (job + '.exceptions.json'),
                         exceptions, group=self.scan_gid, mode=0o640)
        data = self.record(job, digest, 'Running', 'RELEASE_SCAN_RUNNING')
        atomic_write(self.state / 'active', job)
        systemctl('start', '--no-block', self.unit(job))
        return data

    def dispatch(self, action, job, digest):
        record = self.stored(job)
        if record is not None:
            require(record['releaseSha256'] == digest, 'RELEASE_SCAN_ID_CONFLICT')
            if action == 'cancel' and record['state'] not in FINAL and self.active() == job:
                # Keep the cancellation intent across an RPC or manager restart.
                record = self.record(job, digest, 'Canceling', 'RELEASE_SCAN_CANCEL_REQUESTED')
            return self.reconcile(job, record)
        if action == 'start':
            return self.start(job, digest)
        if action == 'cancel':
            # Fence a late Start even if cancellation wins before dispatch.
            self.remove_scratch(job)
            return self.record(job, digest, 'Canceled', 'RELEASE_SCAN_CANCELED')
        raise ScanError('RELEASE_SCAN_UNKNOWN')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('start', 'observe', 'cancel'))
    parser.add_argument('job')
    parser.add_argument('digest')
    args = parser.parse_args()
    os.umask(0o077)
    try:
        require(os.geteuid() == 0 and SCAN_ID.fullmatch(args.job) and SHA.fullmatch(args.digest),
                'RELEASE_SCAN_REQUEST_INVALID')
        for path in (STATE, STATE / 'work', STATE / 'requests', STATE / 'records'):
            sealed_directory(path)
        scan = pwd.getpwnam(SCAN_USER)
        controller = Control(STATE, INPUT, REPORTS, scan.pw_uid, scan.pw_gid, grp.getgrnam('whaledeck').gr_gid)
        fd = os.open(STATE / 'lock', os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_CLOEXEC, 0o600)
        with os.fdopen(fd, 'rb') as lock:
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError as error:
                raise ScanError('RELEASE_SCAN_BUSY') from error
            print(json.dumps(controller.dispatch(args.action, args.job, args.digest), separators=(',', ':')))
    except ScanError as error:
        print(error, file=sys.stderr)
        return 2
    except (OSError, ValueError, KeyError, subprocess.TimeoutExpired):
        print('RELEASE_SCAN_HOST_UNAVAILABLE', file=sys.stderr)
        return 2
    return 0


if __name__ == '__main__':
    sys.exit(main())
