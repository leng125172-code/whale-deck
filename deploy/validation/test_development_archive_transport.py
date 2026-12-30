"""Bounded request/dispatch tests and real forked Landlock/seccomp proofs.

Task codec/FDs are real; the launch manager, storage attestation and cgroup
execution in dispatch tests are explicit doubles. Native systemd is separate.
"""
import errno
import hashlib
import io
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

import test_development_archive_operations as task_tests
import validate_development_archive_helper_native as native_helper
import validate_development_retirement_helper_native as retirement_helper

fixture = task_tests.fixture
transport = fixture.load('archive_transport_tests', 'whaledeck-development-archive-transport.py')
guard = fixture.load('archive_guard_tests', 'whaledeck-development-archive-guard.py')


@unittest.skipUnless(os.geteuid() == 0, 'Disposable root-owned journal required')
class DispatchTests(unittest.TestCase):
    setUp = task_tests.OperationTests.setUp
    write_config = task_tests.OperationTests.write_config
    write_mountinfo = task_tests.OperationTests.write_mountinfo
    enable_quota = task_tests.OperationTests.enable_quota
    stop = task_tests.OperationTests.stop
    snapshot = task_tests.OperationTests.snapshot

    finish = task_tests.OperationTests.finish
    restore_adapter = task_tests.OperationTests.restore_adapter

    def test_restore_observer_only_reads_accepted_bound_submission(self):
        with self.restore_adapter() as (adapter, value, granted, journal, scratch):
            token = adapter().submit(value)
            def inspect(raw):
                with patch.object(transport, 'RESTORES', journal.parent):
                    return transport.observe_restore(io.BytesIO(raw), self.tasks, task_tests.operations,
                                                     task_tests.captures.archives)
            def snapshot():
                return {p.name: (p.stat().st_ino, p.stat().st_ctime_ns, p.read_bytes()) for p in journal.iterdir()}
            original = snapshot()
            envelope = dict(requestSha256=token, submission=value)
            raw = self.engine.canonical(envelope)
            self.assertEqual(dict(requestSha256=token, status='Pending', taskId=value['taskId'],
                submissionSha256=hashlib.sha256(self.engine.canonical(value)).hexdigest()), inspect(raw))
            with self.assertRaisesRegex(fixture.files.Rejected, '^WORKSPACE_STORAGE_DIRECTORY_CONFLICT$'):
                inspect(self.engine.canonical(dict(envelope, requestSha256='0' * 64)))
            for bad in (b'', b'{}', b'[]', raw + b' ' * 4096, b'{"submission":{},' + raw[1:],
                        self.engine.canonical(dict(envelope, path='other')),
                        self.engine.canonical(dict(envelope, submission=dict(value, taskId='../other')))):
                with self.assertRaises(fixture.files.Rejected):
                    inspect(bad)
            self.assertEqual(original, snapshot())
            self.assertFalse(any(scratch.iterdir()))

    def test_restore_actions_bind_authority_to_one_submission_and_allocation(self):
        with self.restore_adapter() as (adapter, value, _, journal, scratch), patch.object(transport, 'RESTORES', journal.parent):
            scopes = []
            policies = []
            paths = SimpleNamespace(install=lambda fds: scopes.append([os.fstat(fd).st_ino for fd in fds]))
            quota = SimpleNamespace(install=lambda module, *, read_only: policies.append(read_only))

            def invoke(action, **fields):
                raw = self.engine.canonical(dict(submission=value, **fields))
                return transport.restore_action(io.BytesIO(raw), self.tasks, task_tests.operations,
                                                task_tests.captures.archives, action, paths, quota)

            for action, extra in [('cleanup', {}), ('submit', dict(path='/tmp')), ('submit', dict(requestSha256='a' * 64)),
                                  ('run', {}), ('recover', dict(requestSha256=None))]:
                with self.assertRaises(fixture.files.Rejected):
                    invoke(action, **extra)
            self.assertFalse(journal.exists())
            self.assertFalse(scratch.exists())
            self.assertFalse(scopes)
            reply = invoke('submit')
            self.assertEqual(reply, invoke('submit'))
            self.assertEqual(reply['submissionSha256'], hashlib.sha256(self.engine.canonical(value)).hexdigest())
            self.assertEqual([journal.parent.stat().st_ino, self.root.stat().st_ino], scopes[0])
            token = reply['requestSha256']
            self.assertEqual(token, adapter().submit(value))
            with self.assertRaises(fixture.files.Rejected):
                invoke('run', requestSha256='0' * 64)
            self.assertEqual(2, len(scopes))
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                invoke('recover', requestSha256=token)
            self.assertEqual([journal.stat().st_ino, scratch.stat().st_ino], scopes[-1])
            self.assertEqual([False, False, True], policies)
            self.assertFalse(any(scratch.iterdir()))
            self.assertEqual('Pending', adapter().execute(value, token, 'observe'))

    def test_restore_removal_rejects_wrong_task_digest_and_early_quota_release(self):
        with self.restore_adapter() as (adapter, value, _, journal, scratch), patch.object(transport, 'RESTORES', journal.parent):
            key = adapter().submit(value)
            paths, limits = Mock(), Mock()

            def invoke(action, digest):
                raw = self.engine.canonical(dict(submission=value, requestSha256=digest))
                return transport.restore_action(io.BytesIO(raw), self.tasks, task_tests.operations,
                                                task_tests.captures.archives, action, paths, limits)

            for action in ('cancel', 'cleanup', 'release'):
                with self.assertRaisesRegex(fixture.files.Rejected, 'DIRECTORY_CONFLICT'):
                    invoke(action, '0' * 64)
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                invoke('release', key)
            paths.restore_removal.assert_not_called()
            limits.install.assert_not_called()
            with self.assertRaisesRegex(fixture.files.Rejected, 'PHASE_CHANGED'):
                invoke('cleanup', key)
            self.assertTrue(scratch.is_dir())
            limits.install.assert_called_once_with(self.quota, read_only=True)
            project = json.loads((journal / 'restore.json').read_bytes())['projectId']
            flags = fixture.quota_module.PROJINHERIT
            with (patch.object(self.quota, 'PROJINHERIT', flags, create=True),
                  patch.object(self.quota, 'REALTIME_FLAGS', fixture.quota_module.REALTIME_FLAGS, create=True),
                  patch.object(self.quota, 'read_attributes', create=True, return_value=(flags, 0, 0, project, 0))):
                self.assertEqual(invoke('cancel', key), invoke('cancel', key))
            self.assertFalse(scratch.exists())
            self.assertIn(project, self.quota.projects)
            with patch.object(self.quota, 'release_empty', create=True, side_effect=lambda _, n, size: self.quota.projects.pop(n)):
                self.assertEqual(invoke('release', key), invoke('release', key))
            limits.install.assert_called_with(self.quota, release_only=True)
            self.assertNotIn(project, self.quota.projects)

    def test_dispatch_once(self):
        with patch.object(transport.subprocess, 'run', return_value=subprocess.CompletedProcess([], 0)) as manager:
            self.assertEqual('Pending', transport.dispatch(self.tasks, self.base)['status'])
            self.assertEqual('Pending', transport.dispatch(self.tasks, self.base)['status'])
        self.assertEqual(1, manager.call_count)
        args, kwargs = manager.call_args
        self.assertEqual([transport.PRIVILEGED, 'development-archive-run', self.base['taskId'].replace('-', '')], args[0])
        self.assertEqual(6, kwargs['timeout']); self.assertEqual(subprocess.DEVNULL, kwargs['stdin'])

    def test_ambiguous_launch_never_repeats_and_cancel_rejects_delayed_execution(self):
        with patch.object(transport.subprocess, 'run', side_effect=subprocess.TimeoutExpired('inert manager', 6)) as manager:
            with self.assertRaisesRegex(fixture.files.Rejected, 'DISPATCH_UNCONFIRMED'):
                transport.dispatch(self.tasks, self.base)
            self.assertEqual('Pending', transport.dispatch(self.tasks, self.base)['status'])
        self.assertEqual(1, manager.call_count)
        self.assertEqual('Stopped', self.tasks.cancel(self.base)['status'])
        with patch.object(self.capture, 'plan', side_effect=AssertionError('late work')):
            self.assertEqual('Stopped', self.tasks.run(self.base)['status'])

    def test_failed_manager_keeps_dispatch_fence(self):
        with patch.object(transport.subprocess, 'run', return_value=subprocess.CompletedProcess([], 1)) as manager:
            with self.assertRaisesRegex(fixture.files.Rejected, 'DISPATCH_UNCONFIRMED'):
                transport.dispatch(self.tasks, self.base)
            self.assertEqual('Pending', transport.dispatch(self.tasks, self.base)['status'])
        self.assertEqual(1, manager.call_count)

    def test_cancel_confinement_keeps_the_task_lock_until_the_tombstone_is_committed(self):
        outcomes, errors = [], []
        contended = threading.Event()
        original_flock = task_tests.operations.fcntl.flock
        main = threading.get_ident()
        def flock(fd, flags):
            try: return original_flock(fd, flags)
            except BlockingIOError:
                if threading.get_ident() != main: contended.set()
                raise
        def concurrent_run():
            try: outcomes.append(self.tasks.run(self.base)['status'])
            except Exception as error: errors.append(type(error).__name__)
        thread = threading.Thread(target=concurrent_run)
        def install_guard(_directories):
            thread.start(); self.assertTrue(contended.wait(1))
            self.assertTrue(thread.is_alive())
            self.assertEqual(0, self.execution.identity_calls)
        path_guard = SimpleNamespace(install=install_guard)
        quota_guard = SimpleNamespace(install=lambda *_args, **_kwargs: None)
        try:
            with patch.object(task_tests.operations.fcntl, 'flock', side_effect=flock):
                result = transport.cancel(self.tasks, self.base, path_guard, quota_guard, None, task_tests.operations, task_tests.control)
        finally:
            if thread.ident is not None: thread.join(3)
        self.assertFalse(thread.is_alive()); self.assertEqual([], errors)
        self.assertEqual(['Stopped'], outcomes)
        self.assertEqual('Stopped', result['status'])
        self.assertEqual(0, self.execution.identity_calls)
        self.assertEqual('Stopped', self.tasks.run(self.base)['status'])

    def test_bounded_stdin_rejects_duplicates_malformed_and_extra_fields(self):
        raw = self.engine.canonical(self.base)
        self.assertEqual(self.base, transport.read_request(io.BytesIO(raw), self.tasks))
        for raw in (b'', b' ' * 4097, b'null', b'{', b'{"schemaVersion":1,"schemaVersion":1}',
                    self.engine.canonical(dict(self.base, path='/untrusted'))):
            with self.subTest(raw=raw[:30]), self.assertRaises(fixture.files.Rejected):
                transport.read_request(io.BytesIO(raw), self.tasks)


class KernelGuardTests(unittest.TestCase):
    def test_rpc_bridge_reaps_after_broken_stdin_and_keeps_tree_if_exit_is_uncertain(self):
        # Process double only: native proof separately exercises real children.
        for uncertain, timed_out in ((False, False), (False, True), (True, False)):
            with self.subTest(uncertain=uncertain, timed_out=timed_out), tempfile.TemporaryDirectory() as root:
                home = Path(root) / 'owned'; home.mkdir(mode=0o700)
                helper = Path(root) / 'fixed-helper'; helper.write_bytes(b'unchanged')
                process = SimpleNamespace(stdin=SimpleNamespace(close=Mock(side_effect=BrokenPipeError())),
                    stdout=SimpleNamespace(close=Mock()), wait=Mock(return_value=0), kill=Mock(),
                    poll=Mock(return_value=None if uncertain else 0))
                if timed_out: process.wait.side_effect = [subprocess.TimeoutExpired('owned', 8), 0]
                bridge = native_helper.RpcBridge.__new__(native_helper.RpcBridge)
                bridge.home = home; bridge.original = home.stat(); bridge.process = process; bridge.errors = None
                bridge.fixed_helper = helper; bridge.fixed_original = helper.stat()
                bridge.fixed_sha256 = hashlib.sha256(helper.read_bytes()).hexdigest()
                if uncertain:
                    with self.assertRaisesRegex(AssertionError, 'PROCESS_STILL_ALIVE'): bridge.close()
                    self.assertTrue(home.exists())
                else:
                    bridge.close(); self.assertFalse(home.exists())
                self.assertTrue(process.wait.called)
                self.assertEqual(int(timed_out), process.kill.call_count)
                self.assertEqual(b'unchanged', helper.read_bytes())

    def test_rpc_probe_accepts_only_opt_in_to_the_fixed_repository_project(self):
        with patch.dict(os.environ, {}, clear=True):
            self.assertIsNone(native_helper.rpc_publication())
        for option in ('/untrusted/assemblies', 'true', '', '0'):
            with patch.dict(os.environ, {'WHALEDECK_ARCHIVE_RPC_PROBE': option}, clear=True):
                with self.assertRaisesRegex(ValueError, 'OPTION_INVALID'): native_helper.rpc_publication()
        with patch.dict(os.environ, {'WHALEDECK_ARCHIVE_RPC_PROBE': '1'}, clear=True):
            self.assertEqual(Path(native_helper.__file__).resolve().parent /
                'DevelopmentArchiveRpcProbe/bin/Release/net10.0/publish', native_helper.rpc_publication())
        with patch.dict(os.environ, {}, clear=True):
            self.assertIsNone(retirement_helper.rpc_publication())
        for option in ('/untrusted/assemblies', 'true', '', '0'):
            with patch.dict(os.environ, {'WHALEDECK_RETIREMENT_RPC_PROBE': option}, clear=True):
                with self.assertRaisesRegex(ValueError, 'OPTION_INVALID'): retirement_helper.rpc_publication()
        with patch.dict(os.environ, {'WHALEDECK_RETIREMENT_RPC_PROBE': '1'}, clear=True):
            self.assertEqual(Path(retirement_helper.__file__).resolve().parent /
                'DevelopmentRetirementRpcProbe/bin/Release/net10.0/publish', retirement_helper.rpc_publication())

    def test_runtime_caps_are_exact_and_resource_bypass_or_missing_seccomp_is_refused(self):
        def status(caps):
            return ''.join(name + ': ' + format(caps, '016x') + chr(10) for name in ('CapEff', 'CapPrm', 'CapBnd')) + 'NoNewPrivs: 1' + chr(10) + 'Seccomp: 2' + chr(10)
        allowed = (1 << 21) | (1 << 2)
        for mode in transport.RESTORE_MODES:
            transport.attest_runtime(mode, status(1 << 21))
            for invalid in (0, allowed, (1 << 21) | (1 << 24)):
                with self.assertRaisesRegex(RuntimeError, 'ISOLATION_UNCONFIRMED'):
                    transport.attest_runtime(mode, status(invalid))
        transport.attest_runtime('restore-observe', status(0))
        transport.attest_runtime('start', status(0)); transport.attest_runtime('run', status(allowed))
        for mode, text in (('run', status(allowed | (1 << 24))), ('start', status(allowed)),
                           ('restore-observe', status(allowed)), ('restore-observe', status(1)),
                           ('run', status(allowed).replace('Seccomp: 2', 'Seccomp: 0')),
                           ('run', status(allowed).replace('NoNewPrivs: 1', 'NoNewPrivs: 0')),
                           ('run', status(allowed) + 'CapEff: 0000000000200004' + chr(10))):
            with self.subTest(mode=mode, text=text), self.assertRaisesRegex(RuntimeError, 'ISOLATION_UNCONFIRMED'):
                transport.attest_runtime(mode, text)

    def test_native_fixture_rewrite_never_rewrites_an_inserted_path_or_disk_root(self):
        text = '/var/lib/whaledeck-development /var/lib/whaledeck-development-disks /data/DevSpace/file'
        actual = native_helper.isolate_text(text, {
            '/var/lib/whaledeck-development': '/var/lib/whaledeck-development-disks/qa/base',
            '/data/DevSpace': '/run/qa/hdd'})
        self.assertEqual('/var/lib/whaledeck-development-disks/qa/base /var/lib/whaledeck-development-disks /run/qa/hdd/file', actual)

    def test_restore_removal_guard_separates_file_unlink_from_directory_cleanup(self):
        for release in (False, True):
            with self.subTest(release=release), tempfile.TemporaryDirectory() as home:
                journal, parent = Path(home) / 'journal', Path(home) / 'parent'
                journal.mkdir()
                parent.mkdir()
                scratch = parent / 'scratch'
                scratch.mkdir()
                claim = parent / 'claim'
                claim.write_bytes(b'claim')
                pid = os.fork()
                if not pid:
                    try:
                        guard.restore_removal(os.open(journal, os.O_RDONLY), os.open(parent, os.O_RDONLY),
                            release=release, scratch=None if release else os.open(scratch, os.O_RDONLY))
                        (journal / 'proof').write_bytes(b'ok')
                        for denied in (lambda: claim.write_bytes(b'changed'), lambda: (parent / 'new').touch(),
                                       scratch.rmdir if release else claim.unlink):
                            with self.assertRaises(PermissionError):
                                denied()
                        (claim.unlink if release else scratch.rmdir)()
                        os._exit(0)
                    finally:
                        os._exit(91)
                self.assertEqual(0, os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1]))
                self.assertEqual(release, scratch.exists())
                self.assertEqual(not release, claim.exists())

    def test_actual_landlock_confines_new_file_and_truncate_unlink_rename_hardlink(self):
        with tempfile.TemporaryDirectory() as home:
            root = Path(home); allowed = root / 'allowed'; allowed.mkdir()
            source = root / 'source'; source.write_bytes(b'unchanged')
            code = '''
import errno,importlib.util,json,os,pathlib,subprocess,sys
spec=importlib.util.spec_from_file_location('guard',sys.argv[1]);guard=importlib.util.module_from_spec(spec);spec.loader.exec_module(guard)
allowed=pathlib.Path(sys.argv[2]);source=pathlib.Path(sys.argv[3]);fd=os.open(allowed,os.O_RDONLY|os.O_DIRECTORY);sink=os.open('/dev/null',os.O_RDWR|os.O_CLOEXEC)
guard.install([fd]);os.close(fd)
(allowed/'owned').write_bytes(b'allowed');assert source.read_bytes()==b'unchanged'
os.symlink(source,allowed/'alias')
checks=[]
for action in (lambda:source.write_bytes(b'bad'),lambda:source.unlink(),lambda:source.rename(allowed/'moved'),lambda:os.link(source,allowed/'hardlink'),lambda:(source.parent/'outside').write_bytes(b'bad'),lambda:(allowed/'alias').write_bytes(b'bad')):
    try:action();raise AssertionError('Source mutation allowed')
    except OSError as error:assert error.errno in (errno.EACCES,errno.EXDEV,errno.EPERM);checks.append(error.errno)
assert subprocess.run(['/usr/bin/true'],stdin=sink,stdout=sink,stderr=sink,timeout=3).returncode==0;os.close(sink)
print(json.dumps(checks))
'''
            result = subprocess.run([sys.executable, '-B', '-c', code, str(Path(guard.__file__)), str(allowed), str(source)],
                check=True, capture_output=True, text=True, timeout=10)
            self.assertEqual(6, len(json.loads(result.stdout)))
            self.assertEqual(b'unchanged', source.read_bytes())
            self.assertEqual(b'allowed', (allowed / 'owned').read_bytes())

    def test_observer_can_read_with_openat2_but_cannot_edit_or_create_journal_files(self):
        code = '''
import errno, importlib.util, os, pathlib, sys
def load(name):
    spec = importlib.util.spec_from_file_location(name, pathlib.Path(sys.argv[1]) / ('whaledeck-' + name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module
files = load('files')
paths = load('development-archive-guard')
quota = load('development-project-quota')
guard = load('development-quota-guard')
record = pathlib.Path(sys.argv[2])
paths.install([])
guard.install(quota, read_only=True)
directory = os.open(record.parent, os.O_RDONLY | os.O_DIRECTORY)
with os.fdopen(files.open_at(directory, record.name, os.O_RDONLY), 'rb') as stream:
    assert stream.read() == b'accepted'
os.close(directory)
for action in (lambda: record.write_bytes(b'bad'), record.unlink, lambda: record.with_name('new').touch()):
    try:
        action()
        raise AssertionError('Write allowed')
    except OSError as error:
        assert error.errno in (errno.EACCES, errno.EPERM)
'''
        with tempfile.TemporaryDirectory() as home:
            record = Path(home) / 'accepted.json'
            record.write_bytes(b'accepted')
            subprocess.run([sys.executable, '-IB', '-c', code, str(Path(guard.__file__).parent), str(record)],
                           check=True, timeout=10)
            self.assertEqual([record], list(record.parent.iterdir()))
            self.assertEqual(b'accepted', record.read_bytes())

    def test_actual_archive_quota_guard_allows_getflags_and_denies_setflags_and_execution(self):
        code = '''
import errno,fcntl,importlib.util,os,sys,tempfile
def load(name):
    spec=importlib.util.spec_from_file_location(name,sys.argv[1]+'/'+name);m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);return m
quota=load('whaledeck-development-project-quota.py');guard=load('whaledeck-development-quota-guard.py')
with tempfile.TemporaryFile() as f:
    guard.install(quota,read_only=True,archive_flags=True)
    flags=fcntl.ioctl(f.fileno(),0x80086601,bytes(8))
    try:fcntl.ioctl(f.fileno(),0x40086602,flags);raise AssertionError('SETFLAGS allowed')
    except OSError as error:assert error.errno==errno.EPERM
    try:os.execv('/usr/bin/true',['true']);raise AssertionError('Execution allowed')
    except OSError as error:assert error.errno==errno.EPERM
print('read-only-archive-ioctl-and-exec-guard-passed')
'''
        result = subprocess.run([sys.executable, '-B', '-c', code, str(Path(guard.__file__).parent)],
            check=True, capture_output=True, text=True, timeout=10)
        self.assertIn('read-only-archive-ioctl-and-exec-guard-passed', result.stdout)


if __name__ == '__main__':
    unittest.main()
