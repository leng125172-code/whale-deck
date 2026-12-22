import contextlib
import hashlib
import errno
import importlib.util
import json
import os
import re
from pathlib import Path
import socket
import struct
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch


def load(filename):
    path = Path(__file__).resolve().parents[1] / 'host' / filename
    spec = importlib.util.spec_from_file_location(filename[:-3], path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


runner = load('whaledeck-development-runner.py')
source = load('whaledeck-development-source.py')
ide = load('whaledeck-development-runner-ide.py')
rootfs = load('whaledeck-development-rootfs.py')
isolation = load('whaledeck-development-runner-isolation.py')
storage = load('whaledeck-development-storage.py')
files = load('whaledeck-files.py')
control = load('whaledeck-development-runner-control.py')


class RunnerTests(unittest.TestCase):
    def test_agent_retains_every_approved_ide_image(self):
        policy = Path(__file__).resolve().parents[2] / 'src/WhaleDeck.Agent/Services/ImageCleanupPlan.cs'
        pins = re.findall(r'"(sha256:[a-f0-9]{64})"', policy.read_text(encoding='utf-8'))
        self.assertCountEqual(ide.APPROVED_IMAGES, pins)

    def test_diagnostic_receipt_accepts_counters_and_allowlisted_codes_without_raw_output(self):
        diagnostic = runner.ExecutionDiagnostics()
        diagnostic.consume(b'qa-private-content error CS0103: permission denied')
        with tempfile.TemporaryDirectory() as parent:
            group = Path(parent)
            (group / 'memory.peak').write_text('123456\n')
            (group / 'cpu.stat').write_text('usage_usec 43\nsecret 12\n')
            diagnostic.sample(group)
            summary = diagnostic.summary()
            self.assertTrue(runner.valid_diagnostics_summary(summary))
            self.assertEqual(['CS0103'], summary['untrustedErrorCodes'])
            self.assertEqual({'cpu.stat:usage_usec': 43, 'memory.peak:bytes': 123456}, summary['resourceMaxima'])
            for change in (
                    {'untrustedErrorCodes': ['qa-private-content']},
                    {'untrustedCategories': ['qa-private-content']},
                    {'resourceSamples': 0},
                    {'resourceMaxima': {'cpu.stat:secret': 1}},
                    {'resourceMaxima': {'cpu.stat:usage_usec': 9007199254740992}},
                    {'scanLimited': True},
                    {'scannedBytes': 1}):
                self.assertFalse(runner.valid_diagnostics_summary(summary | change))
            self.assertNotIn('qa-private-content', json.dumps(summary))

    @unittest.skipUnless(os.geteuid() == 0, 'Requires workload file ownership in the fixture')
    def test_compiler_locations_keep_only_existing_workspace_files_with_bounded_coordinates(self):
        with tempfile.TemporaryDirectory() as parent:
            work = Path(parent) / 'work'
            work.mkdir()
            sample = work / '源文件.cs'
            sample.write_text('class Program {}')
            os.chown(sample, runner.RUN_UID, runner.RUN_UID)
            (work / 'link.cs').symlink_to(sample)
            protected = work / '.ssh'
            protected.mkdir()
            protected_file = protected / 'private.cs'
            protected_file.write_text('class Program {}')
            os.chown(protected_file, runner.RUN_UID, runner.RUN_UID)
            diagnostic = runner.ExecutionDiagnostics(capture_locations=True)
            line = ' /work/源文件.cs(7,11): error CS0103: private output\n'.encode('utf-8')
            diagnostic.consume(line[:10])
            diagnostic.consume(line[10:])
            diagnostic.consume(b'/etc/private.cs(1,2): error CS0103: private\n'
                               b'/work/link.cs(1,2): error CS0103: private\n'
                               b'/work/.ssh/private.cs(1,2): error CS0103: private\n'
                               b'/work/missing.cs(1,2): error CS0103: private\n'
                               b'/work/../outside.cs(1,2): error CS0103: private\n')
            fd = os.open(parent, os.O_RDONLY | os.O_DIRECTORY)
            try:
                result = diagnostic.verified_locations(self.driver, fd, source)
                self.assertEqual({'items': [{'file': '源文件.cs', 'line': 7, 'column': 11, 'code': 'CS0103'}],
                                  'limited': False}, result)
                summary = diagnostic.summary() | {'locations': result}
                self.assertTrue(runner.valid_diagnostics_summary(summary, capture_locations=True))
                self.assertNotIn('private', json.dumps(summary))
                for number in range(10, 32):
                    diagnostic.consume(f'/work/源文件.cs({number},1): error CS0103: x\n'.encode('utf-8'))
                limited = diagnostic.verified_locations(self.driver, fd, source)
                self.assertTrue(limited['limited'])
                self.assertLessEqual(len(limited['items']), runner.DIAGNOSTIC_LOCATION_LIMIT)
            finally:
                os.close(fd)

    @unittest.skipUnless(os.geteuid() == 0, 'Requires workload file ownership in the fixture')
    def test_stack_frames_keep_observation_order_and_relative_positions_only(self):
        with tempfile.TemporaryDirectory() as parent:
            work = Path(parent) / 'work'
            work.mkdir()
            for name in ('Test.cs', 'Caller.cs'):
                sample = work / name
                sample.touch()
                os.chown(sample, runner.RUN_UID, runner.RUN_UID)
            (work / 'link.cs').symlink_to(work / 'Test.cs')
            credential_name = 'ghp_' + 'A' * 40 + '.cs'
            protected = work / credential_name
            protected.touch()
            os.chown(protected, runner.RUN_UID, runner.RUN_UID)
            diagnostic = runner.ExecutionDiagnostics(capture_locations=True, capture_stack_frames=True)
            diagnostic.consume(b'   at Test.Failure(private-name) in /work/Test.cs:line 1')
            diagnostic.consume(b'0\r\n   at Caller.Invoke() in /work/Caller.cs:line 2\n')
            diagnostic.consume(b'   at Test.Failure(private-name) in /work/Test.cs:line 10\n'
                               b'   at Test.NotSource() in /work/link.cs:line 1\n'
                               b'   at Test.Outside() in /etc/Private.cs:line 2\n'
                               b'   at Test.Partial() in /work/Test.cs:line 89 invalid\n')
            diagnostic.consume(f'   at Test.Sensitive() in /work/{credential_name}:line 2\n'.encode())
            fd = os.open(parent, os.O_RDONLY | os.O_DIRECTORY)
            try:
                frames = diagnostic.verified_stack_frames(self.driver, fd, source)
                self.assertEqual({'items': [{'file': 'Test.cs', 'line': 10}, {'file': 'Caller.cs', 'line': 2}],
                                  'limited': False}, frames)
                summary = diagnostic.summary() | {'locations': {'items': [], 'limited': False}, 'stackFrames': frames}
                self.assertTrue(runner.valid_diagnostics_summary(summary, capture_locations=True, capture_stack_frames=True))
                self.assertFalse(runner.valid_diagnostics_summary(summary, capture_locations=True))
                self.assertNotIn('private-name', json.dumps(summary))
                self.assertNotIn(credential_name, json.dumps(summary))
                for number in range(20, 32):
                    diagnostic.consume(f'   at Test.Fail() in /work/Test.cs:line {number}\n'.encode())
                self.assertTrue(diagnostic.verified_stack_frames(self.driver, fd, source)['limited'])
            finally:
                os.close(fd)

    @unittest.skipUnless(os.geteuid() == 0, 'Requires workload file ownership in the fixture')
    def test_node_stack_decodes_file_urls_without_expanding_protected_paths(self):
        with tempfile.TemporaryDirectory() as parent:
            work = Path(parent) / 'work'
            work.mkdir()
            for name in ('示例 case.test.mjs', 'Caller.test.cjs'):
                sample = work / name
                sample.touch()
                os.chown(sample, runner.RUN_UID, runner.RUN_UID)
            diagnostic = runner.ExecutionDiagnostics(capture_stack_frames=True, stack_runtime='node')
            diagnostic.consume(b'      at privateFunction (file:///work/%E7%A4')
            diagnostic.consume(b'%BA%E4%BE%8B%20case.test.mjs:3:9)\n'
                               b'      at TestContext.<anonymous> (/work/Caller.test.cjs:5:38)\n'
                               b'      at file:///work/Caller.test.cjs:5:77\n'
                               b'      at escaped (file:///work/%2FCaller.test.cjs:1:2)\n'
                               b'      at outside (file:///etc/private.cjs:1:2)\n'
                               b'      at escaped (file:///work/%2e%2e/Caller.test.cjs:1:2)\n')
            fd = os.open(parent, os.O_RDONLY | os.O_DIRECTORY)
            try:
                frames = diagnostic.verified_stack_frames(self.driver, fd, source)
                self.assertEqual({'items': [
                    {'file': '示例 case.test.mjs', 'line': 3, 'column': 9},
                    {'file': 'Caller.test.cjs', 'line': 5, 'column': 38},
                    {'file': 'Caller.test.cjs', 'line': 5, 'column': 77},
                ], 'limited': False}, frames)
                summary = diagnostic.summary() | {'stackFrames': frames}
                self.assertTrue(runner.valid_diagnostics_summary(summary, capture_stack_frames=True, stack_runtime='node'))
                self.assertNotIn('privateFunction', json.dumps(summary))
            finally:
                os.close(fd)

    def test_python_stack_frames_drop_private_text_and_outside_paths(self):
        diagnostics = runner.ExecutionDiagnostics(capture_stack_frames=True, stack_runtime='python')
        diagnostics.consume('  File "/work/tests/示例'.encode('utf-8'))
        diagnostics.consume((' case.py", line 17, in private_test\n'
                             '  File "/work/tests/helper.py", line 2\n'
                             '  File "/opt/py/fixture.py", line 8, in private_tool\n'
                             '  File "/work/../unsafe.py", line 3, in private_tool\n'
                             '  File "/work/tests/wrong.js", line 1, in private_tool\n'
                             'AssertionError: synthetic failure text\n').encode('utf-8'))
        frames = list(diagnostics.stack_frames)
        self.assertEqual([('tests/示例 case.py', 17), ('tests/helper.py', 2)], frames)
        summary = diagnostics.summary() | {'stackFrames': {
            'items': [{'file': file, 'line': line} for file, line in frames], 'limited': False}}
        self.assertTrue(runner.valid_diagnostics_summary(summary, capture_stack_frames=True, stack_runtime='python'))
        self.assertFalse(runner.valid_diagnostics_summary(summary, capture_stack_frames=True, stack_runtime='node'))
        self.assertNotIn('synthetic failure', json.dumps(summary))

    def test_resource_timeline_retains_first_and_latest_measured_points(self):
        with tempfile.TemporaryDirectory() as temporary:
            group = Path(temporary)
            diagnostics = runner.ExecutionDiagnostics(capture_resource_timeline=True)
            for index in range(512):
                (group / 'cpu.stat').write_text(f'usage_usec {index * 20000}\n')
                (group / 'memory.current').write_text(f'{10000 + index * 8}\n')
                diagnostics.sample(group, index * 201)
            final_ms = 511 * 201 + 1
            (group / 'cpu.stat').write_text('usage_usec 10500000\n')
            (group / 'memory.current').write_text('9932\n')
            diagnostics.sample(group, final_ms)
            (group / 'memory.current').unlink()
            diagnostics.sample(group, final_ms + 200)
            summary = diagnostics.summary()
            series = summary['resourceTimeline']
            self.assertTrue(series['limited'])
            self.assertLessEqual(len(series['points']), runner.RESOURCE_TIMELINE_LIMIT)
            self.assertEqual({'elapsedMs': 0, 'cpuUsageUsec': 0, 'memoryCurrentBytes': 10000}, series['points'][0])
            self.assertEqual({'elapsedMs': final_ms, 'cpuUsageUsec': 10500000, 'memoryCurrentBytes': 9932}, series['points'][-1])
            self.assertTrue(runner.valid_diagnostics_summary(summary, capture_resource_timeline=True))
            self.assertFalse(runner.valid_diagnostics_summary(summary))
            series['points'][-1]['cpuUsageUsec'] = 1
            self.assertFalse(runner.valid_diagnostics_summary(summary, capture_resource_timeline=True))
            legacy = runner.ExecutionDiagnostics()
            legacy.sample(group, 0)
            self.assertNotIn('resourceTimeline', legacy.summary())

    def test_live_resource_snapshot_requires_a_fresh_bound_record_and_active_workload(self):
        request = self.request | {'argv': runner.REPORT_COMMANDS['node'][0],
                                  'captureDiagnostics': True, 'captureResourceTimeline': True}
        _, binding = self.binding(request)
        timeline = {'points': [{'elapsedMs': 0, 'cpuUsageUsec': 43, 'memoryCurrentBytes': 123456}], 'limited': False}
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary)
            fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY)
            self.addCleanup(os.close, fd)
            driver = Mock()
            driver.attested_payload.side_effect = lambda _: contextlib.nullcontext((fd, object()))
            driver.read_json.side_effect = lambda _, name, limit: json.loads((path / name).read_bytes()[:limit])
            workload = Mock()
            workload.active_workload.return_value = True
            rootfs.write_metadata(fd, runner.REQUEST, binding)
            with (patch.object(runner, 'open_run', side_effect=lambda *args: contextlib.nullcontext(fd)),
                  patch.object(runner, 'terminal_result', return_value=None) as terminal,
                  patch.object(runner.time, 'monotonic_ns', return_value=10) as clock):
                def read():
                    return runner.read_live_resources(driver, isolation, rootfs, workload, request)['resourceTimeline']

                self.assertIsNone(read())
                runner.publish_live_resources(rootfs, fd, binding, timeline)
                self.assertEqual(timeline, read())
                replacement = {'points': timeline['points'] + [
                    {'elapsedMs': 210, 'cpuUsageUsec': 50, 'memoryCurrentBytes': 120000}], 'limited': False}
                runner.publish_live_resources(rootfs, fd, binding, replacement)
                self.assertEqual(replacement, read())
                self.assertFalse((path / runner.LIVE_RESOURCES_STAGING).exists())
                clock.return_value += runner.LIVE_RESOURCES_MAX_AGE_NS + 1
                self.assertIsNone(read())
                clock.return_value = 10
                workload.active_workload.return_value = False
                self.assertIsNone(read())
                workload.active_workload.return_value = True
                terminal.return_value = {'status': 'Succeeded'}
                self.assertIsNone(read())
                terminal.return_value = None
                runner.publish_live_resources(rootfs, fd, binding | {'runId': '2' * 32}, replacement)
                with self.assertRaisesRegex(runner.RunError, 'RECEIPT_INVALID'):
                    read()
                runner.clear_live_resources(fd)
                self.assertIsNone(read())

    def test_source_snapshot_tracks_reverted_edits_without_exposing_private_files(self):
        with tempfile.TemporaryDirectory() as parent:
            work = Path(parent) / 'work'
            work.mkdir()
            sample = work / 'sample.js'
            sample.write_text('export const value = 1\n')
            fd = os.open(parent, os.O_RDONLY | os.O_DIRECTORY)
            try:
                before = runner.source_snapshot(self.driver, fd, source)
                self.assertEqual({'fingerprint': before['fingerprint'], 'changedDuringRun': False},
                                 runner.source_result(before, runner.source_snapshot(self.driver, fd, source)))
                sample.write_text('export const value = 2\n')
                sample.write_text('export const value = 1\n')
                after = runner.source_snapshot(self.driver, fd, source)
                self.assertEqual(before['fingerprint'], after['fingerprint'])
                self.assertTrue(runner.source_result(before, after)['changedDuringRun'])
                self.assertEqual({'fingerprint': before['fingerprint']}, runner.source_result(before, None))

                protected = work / '.env.local'
                protected.write_text('QA_PRIVATE=stub')
                self.assertIsNone(runner.source_snapshot(self.driver, fd, source))
                protected.unlink()
                (work / 'link.js').symlink_to(sample)
                self.assertIsNone(runner.source_snapshot(self.driver, fd, source))
                (work / 'link.js').unlink()
                with patch.object(runner, 'SOURCE_SCAN_SECONDS', 0):
                    self.assertIsNone(runner.source_snapshot(self.driver, fd, source))
            finally:
                os.close(fd)

    def test_dependency_locks_come_from_the_start_snapshot_and_remain_bounded(self):
        with tempfile.TemporaryDirectory() as root:
            work = Path(root) / 'work'
            node = work / '前端' / 'pnpm-lock.yaml'
            dotnet = work / 'backend' / 'packages.lock.json'
            for lock in (node, dotnet):
                lock.parent.mkdir(parents=True)
                lock.write_bytes(b'private-fixture-content')
            (work / 'private.txt').write_text('not a lock file')
            with self.driver.absolute(Path(root)) as fd:
                before = runner.source_snapshot(self.driver, fd, source, capture_dependency_locks=True)
                expected = hashlib.sha256(b'private-fixture-content').hexdigest()
                self.assertEqual({'limited': False, 'files': [
                    {'file': 'backend/packages.lock.json', 'sha256': expected},
                    {'file': '前端/pnpm-lock.yaml', 'sha256': expected},
                ]}, before['dependencyLocks'])
                node.write_text('changed during execution')
                after = runner.source_snapshot(self.driver, fd, source)
                result = runner.source_result(before, after)
                self.assertTrue(result['changedDuringRun'])
                self.assertEqual(result['dependencyLocks'], before['dependencyLocks'])
                self.assertNotIn('private-fixture-content', json.dumps(result))
                rows = {f'package-{index}/package-lock.json': ('File', 1, expected, False) for index in range(12)}
                limited = runner.dependency_locks(rows)
                self.assertEqual(8, len(limited['files']))
                self.assertTrue(limited['limited'])
                self.assertTrue(runner.valid_dependency_locks(limited))
                self.assertFalse(runner.valid_dependency_locks({'files': [limited['files'][0]] * 2, 'limited': False}))
                self.assertFalse(runner.valid_dependency_locks({'files': [{'file': '../yarn.lock', 'sha256': expected}], 'limited': False}))

    @unittest.skipUnless(os.geteuid() == 0, 'Requires a root-owned receipt fixture')
    def test_source_snapshot_recovery_reads_only_the_published_record(self):
        with tempfile.TemporaryDirectory() as parent, self.driver.absolute(Path(parent)) as directory:
            record = {'fingerprint': 'a' * 64, 'version': 'b' * 64}

            def incomplete(fd, name, snapshot):
                self.assertEqual(record, snapshot)
                descriptor = os.open(name, os.O_WRONLY | os.O_EXCL | os.O_CREAT, 0o600, dir_fd=fd)
                with os.fdopen(descriptor, 'wb') as interrupted:
                    interrupted.write(b'{')
                raise OSError(errno.EDQUOT, 'test scope full')

            with patch.object(rootfs, 'write_metadata', side_effect=incomplete):
                runner.preserve_source_snapshot(self.driver, rootfs, directory, record)
            self.assertEqual([], os.listdir(directory))
            self.assertIsNone(runner.surviving_source(self.driver, directory))
            runner.preserve_source_snapshot(self.driver, rootfs, directory, record)
            self.assertEqual({'fingerprint': record['fingerprint']}, runner.surviving_source(self.driver, directory))
            runner.preserve_source_snapshot(self.driver, rootfs, directory, {'fingerprint': 'c' * 64, 'version': 'd' * 64})
            self.assertEqual({'fingerprint': record['fingerprint']}, runner.surviving_source(self.driver, directory))

    def test_private_diagnostics_are_bound_to_original_run_and_never_overwrite(self):
        diagnostics = runner.ExecutionDiagnostics()
        diagnostics.consume(b'not-a-real-secret: sample-value; error CS0103: source text')
        binding = {'runId': '1' * 32, 'requestSha256': 'a' * 64}
        with tempfile.TemporaryDirectory() as folder:
            fd = os.open(folder, os.O_RDONLY | os.O_DIRECTORY)
            try:
                self.assertTrue(runner.persist_diagnostics(rootfs, fd, binding, 'Failed', 1, diagnostics))
                path = Path(folder) / runner.DIAGNOSTICS
                raw = path.read_bytes()
                value = json.loads(raw)
                self.assertEqual(binding['requestSha256'], value['requestSha256'])
                self.assertEqual(['CS0103'], value['untrustedErrorCodes'])
                self.assertEqual(0o600, path.stat().st_mode & 0o777)
                self.assertNotIn(b'sample-value', raw)
                self.assertFalse(runner.persist_diagnostics(rootfs, fd, binding, 'Succeeded', 0, diagnostics))
                self.assertEqual(raw, path.read_bytes())
                with patch.object(rootfs, 'write_metadata', side_effect=OSError(errno.EDQUOT, 'quota')):
                    self.assertFalse(runner.persist_diagnostics(rootfs, fd, binding, 'Failed', 1, diagnostics))
            finally:
                os.close(fd)

    def monitored(self, code, diagnostics, deadline=5):
        return runner.monitored_process([sys.executable, '-c', code], deadline, diagnostics, None,
            {'stdin': subprocess.DEVNULL, 'env': {'PATH': '/usr/bin:/bin', 'LANG': 'C'}})

    def test_real_output_flood_is_drained_with_bounded_summary_and_no_arbitrary_text(self):
        diagnostics = runner.ExecutionDiagnostics()
        code = (r'import os; os.write(1,b"private-key-value\nerror MSB3021: Permission denied\n");'
                'os.write(2,b"x"*(3*1024*1024));raise SystemExit(1)')
        result = self.monitored(code, diagnostics)
        summary = diagnostics.summary()
        self.assertEqual(1, result.returncode)
        self.assertGreater(summary['outputBytes'], 3 * 1024 * 1024)
        self.assertEqual(runner.DIAGNOSTIC_SCAN_LIMIT, summary['scannedBytes'])
        self.assertTrue(summary['scanLimited'])
        self.assertEqual(['MSB3021'], summary['untrustedErrorCodes'])
        self.assertEqual(['PermissionDenied'], summary['untrustedCategories'])
        self.assertNotIn('private-key-value', json.dumps(summary))
        self.assertLess(len(json.dumps(summary)), 4096)
        self.assertLessEqual(len(diagnostics.tails['merged']), 96)

    def test_split_errors_and_many_codes_remain_bounded(self):
        diagnostics = runner.ExecutionDiagnostics()
        diagnostics.consume(b'error MS')
        diagnostics.consume(b'B3021: No space left on device')
        diagnostics.consume(b' '.join(('error CS' + str(number)).encode() for number in range(1000, 1200)))
        summary = diagnostics.summary()
        self.assertIn('MSB3021', summary['untrustedErrorCodes'])
        self.assertEqual(32, len(summary['untrustedErrorCodes']))
        self.assertTrue(summary['errorCodesLimited'])
        self.assertEqual(['NoSpace'], summary['untrustedCategories'])

    def test_real_child_timeout_kills_and_reaps_the_launcher(self):
        with tempfile.TemporaryDirectory() as folder:
            pidfile = Path(folder) / 'pid'
            code = f'import os,time;open({str(pidfile)!r},"w").write(str(os.getpid()));time.sleep(10)'
            with self.assertRaises(subprocess.TimeoutExpired):
                self.monitored(code, runner.ExecutionDiagnostics(), deadline=0.5)
            pid = int(pidfile.read_text())
            with self.assertRaises(ProcessLookupError):
                os.kill(pid, 0)

    def test_resource_maxima_are_allowlisted_and_missing_samples_are_not_zero(self):
        diagnostics = runner.ExecutionDiagnostics()
        with tempfile.TemporaryDirectory() as folder:
            group = Path(folder)
            diagnostics.sample(group)
            self.assertEqual({}, diagnostics.summary()['resourceMaxima'])
            self.assertEqual(0, diagnostics.summary()['resourceSamples'])
            (group / 'memory.events').write_text('oom 2\nsecret 900\noom_kill 1\n')
            (group / 'memory.peak').write_text('123456')
            (group / 'pids.events').write_text('max 3\n')
            diagnostics.sample(group)
            (group / 'memory.peak').write_text('120000')
            diagnostics.sample(group)
            self.assertEqual({'memory.events:oom': 2, 'memory.events:oom_kill': 1,
                              'memory.peak:bytes': 123456, 'pids.events:max': 3}, diagnostics.summary()['resourceMaxima'])

    def test_diagnostic_sampling_cannot_select_an_arbitrary_cgroup(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(runner, 'monitored_process') as process:
            with self.assertRaisesRegex(runner.RunError, 'DELEGATION_UNAVAILABLE'):
                runner.execute(Path(folder), self.request['storage']['workspaceId'], self.request['runId'],
                               1, cgroup_parent='/../../etc')
            process.assert_not_called()

    def test_shared_budget_binds_exact_workspace_slot_and_kernel_limits(self):
        workspace = self.request['storage']['workspaceId']
        identifier = workspace.replace('-', '')
        slice_path = f'/whaledeck.slice/whaledeck-workspace.slice/whaledeck-workspace-{identifier}.slice'
        task = slice_path + f'/whaledeck-development-run-start-{identifier}-task.service'
        legacy = '/system.slice/whaledeck-development-run-start-' + '1' * 32 + '.service'
        self.assertTrue(control.valid_scope(task, workspace, 'task'))
        self.assertFalse(control.valid_scope(task, workspace, 'ide'))
        self.assertFalse(control.valid_scope(task, '9' * 32, 'task'))
        self.assertFalse(control.valid_scope(slice_path, workspace, 'task'))
        self.assertFalse(control.valid_scope(task + '/workload', workspace, 'task'))
        self.assertFalse(control.valid_scope(task.replace(f'start-{identifier}', 'start-' + '9' * 32), workspace, 'task'))
        self.assertFalse(control.shared_budget(self.driver, legacy, self.request, slot='task', refuse=runner.refuse))

        with tempfile.TemporaryDirectory() as folder, patch.object(control, 'CGROUP_ROOT', Path(folder)):
            limits = Path(folder) / slice_path[1:]
            limits.mkdir(parents=True)
            expected = {
                'cpu.max': f"{self.request['cpuMillis'] * 100} 100000",
                'memory.max': str(self.request['memoryMiB'] * 1024 * 1024),
                'memory.swap.max': '0',
                'pids.max': '192',
            }
            for key, value in expected.items():
                (limits / key).write_text(value + '\n', encoding='ascii')
            self.assertTrue(control.shared_budget(self.driver, task, self.request, slot='task', refuse=runner.refuse))
            for key, value in expected.items():
                with self.subTest(control=key):
                    (limits / key).write_text('max\n', encoding='ascii')
                    with self.assertRaisesRegex(runner.RunError, 'WORKSPACE_RUN_BUDGET_MISMATCH'):
                        control.shared_budget(self.driver, task, self.request, slot='task', refuse=runner.refuse)
                    (limits / key).write_text(value + '\n', encoding='ascii')
            for memory, tasks, wrong_limit in ((4095, 192, 256), (4096, 256, 192)):
                with self.subTest(memory=memory):
                    request = self.request | {'memoryMiB': memory}
                    (limits / 'memory.max').write_text(str(memory * 1024 * 1024) + '\n')
                    (limits / 'pids.max').write_text(str(tasks) + '\n')
                    self.assertTrue(control.shared_budget(self.driver, task, request, slot='task', refuse=runner.refuse))
                    (limits / 'pids.max').write_text(str(wrong_limit) + '\n')
                    with self.assertRaisesRegex(runner.RunError, 'WORKSPACE_RUN_BUDGET_MISMATCH'):
                        control.shared_budget(self.driver, task, request, slot='task', refuse=runner.refuse)

    def test_dotnet_report_recognizes_restore_and_legacy_receipts(self):
        current = ['/usr/share/dotnet/dotnet', 'test', '--results-directory', runner.REPORT_SLOT,
                   '--logger', 'trx;LogFileName=tests.trx']
        legacy = current[:2] + ['--no-restore'] + current[2:]
        for command in (current, legacy):
            self.assertEqual(('Trx', 'tests.trx'), runner.report_spec({'runtime': 'dotnet', 'argv': command}))
        self.assertEqual(('Trx', None), runner.report_spec({'runtime': 'dotnet', 'argv': runner.TRX_BUNDLE_COMMAND}))
        self.assertIsNone(runner.report_spec({'runtime': 'dotnet', 'argv': current + ['--logger', 'other']}))

    def setUp(self):
        self.driver = storage.WorkspaceStorage(files)
        self.image = 'registry.example/test/sdk@sha256:' + 'a' * 64
        environment = json.dumps({'version': 1, 'runtimes': [
            {'key': 'node', 'version': '22', 'image': self.image},
        ]}, separators=(',', ':'))
        self.request = {
            'runId': '1' * 32, 'storage': {
                'schemaVersion': 1, 'rootId': 'nvme', 'workspaceId': 'ae89d511-53c9-4fd7-9ea4-e7cd6a2a9d38',
                'environmentSha256': hashlib.sha256(environment.encode()).hexdigest(), 'diskMiB': 512,
            }, 'environment': environment, 'runtime': 'node', 'argv': ['/usr/local/bin/node', '--test'],
            'cpuMillis': 500, 'memoryMiB': 256, 'deadlineSeconds': 30,
        }

    def binding(self, request):
        return runner.request_binding(self.driver, isolation, rootfs, request)

    def test_request_pins_runtime_and_fingerprints_arguments_and_budgets(self):
        image, binding = self.binding(self.request)
        self.assertEqual(self.image, image)
        for change in ({'cpuMillis': 1000}, {'argv': ['/usr/local/bin/node', '--version']}, {'deadlineSeconds': 120}):
            with self.subTest(change=change):
                self.assertNotEqual(binding, self.binding(self.request | change)[1])

    def test_parallel_slot_is_bound_to_approved_task_and_delegated_scope(self):
        report = self.request | {'argv': runner.REPORT_COMMANDS['node'][0]}
        workspace = report['storage']['workspaceId']
        compact = workspace.replace('-', '')
        shared = (f'/whaledeck.slice/whaledeck-workspace.slice/whaledeck-workspace-{compact}.slice/'
                  f'whaledeck-development-run-start-{compact}-')
        legacy = f'/system.slice/whaledeck-development-run-start-{compact}.service'
        bindings = [self.binding(report)[1]]
        for position in (1, 2):
            request = report | {'parallelSlot': position}
            bindings.append(self.binding(request)[1])
            slot = f'branch{position}'
            self.assertEqual(slot, runner.run_slot(request))
            self.assertTrue(control.valid_scope(f'{shared}{slot}.service', workspace, slot))
            self.assertFalse(control.valid_scope(f'{shared}branch{3 - position}.service', workspace, slot))
            self.assertFalse(control.valid_scope(f'{shared}{slot}.service', '0' * 32, slot))
            self.assertFalse(control.valid_scope(legacy, workspace, slot))
        self.assertEqual(3, len({binding['requestSha256'] for binding in bindings}))
        for value in (0, 3, True, '1'):
            with self.assertRaisesRegex(runner.RunError, 'REQUEST_INVALID'):
                self.binding(report | {'parallelSlot': value})
        with self.assertRaisesRegex(runner.RunError, 'REQUEST_INVALID'):
            self.binding(self.request | {'parallelSlot': 1})
        with self.assertRaisesRegex(runner.RunError, 'DELEGATION_UNAVAILABLE'):
            runner.start(self.driver, isolation, rootfs, None, report | {'parallelSlot': 1})

    def test_live_output_preserves_order_and_stream_without_exposing_raw_text(self):
        output = runner.ExecutionDiagnostics(capture_output=True)
        output.consume(b'Determining projects to restore...\n', stream='stdout', elapsed=20)
        output.consume(b'/work/Private.cs(3,2): error CS', stream='stderr', elapsed=21)
        output.consume(b'secret-do-not-copy \x1b[31mprivate text\n', stream='stdout', elapsed=22)
        output.consume(b'0001: private word\n', stream='stderr', elapsed=23)
        output.consume(b'==== 2 passed, 1 failed in 2.03s ====\n', stream='stdout', elapsed=24)
        log = output.output.snapshot()
        self.assertTrue(runner.valid_output_log(log))
        self.assertEqual(['RestoreStarted', 'DetailHidden', 'CompilerError', 'TestsPassed', 'TestsFailed'],
                         [item['kind'] for item in log['items']])
        self.assertEqual({'sequence': 3, 'elapsedMs': 23, 'stream': 'stderr', 'kind': 'CompilerError', 'code': 'CS0001'},
                         log['items'][2])
        self.assertNotIn('Private.cs', json.dumps(log))
        self.assertNotIn('secret-do-not-copy', json.dumps(log))

    def test_live_output_skips_overlong_lines_and_bounds_retained_snapshots(self):
        output = runner.ExecutionDiagnostics(capture_output=True)
        output.consume(b'a' * 1024 + b'Build FAILED.\n' + b'Build succeeded.\n' * (runner.OUTPUT_LIMIT + 1),
                       stream='stdout', elapsed=1)
        log = output.output.snapshot()
        self.assertTrue(runner.valid_output_log(log))
        self.assertTrue(log['limited'])
        self.assertEqual(runner.OUTPUT_LIMIT, len(log['items']))
        self.assertEqual(3, log['items'][0]['sequence'])
        self.assertEqual({'BuildSucceeded'}, {entry['kind'] for entry in log['items']})
        self.assertFalse(runner.valid_output_log(log | {'limited': False}))
        self.assertFalse(runner.valid_output_log(log | {'items': [log['items'][0] | {'message': 'raw detail'}]}))

    def test_postgres_dependency_is_pinned_to_the_versioned_environment_and_shared_budget(self):
        version = json.loads(self.request['environment'])
        version.update(version=2, services=[{
            'key': 'postgres', 'version': '18.6', 'image': 'docker.io/library/postgres@sha256:' + 'd' * 64,
        }])

        def request(environment):
            raw = json.dumps(environment, separators=(',', ':'))
            return self.request | {'environment': raw, 'storage': self.request['storage'] | {
                'environmentSha256': hashlib.sha256(raw.encode()).hexdigest()},
                'argv': runner.REPORT_COMMANDS['node'][0], 'workspaceServices': True, 'memoryMiB': 512}

        bound = request(version)
        self.binding(bound)
        with self.assertRaisesRegex(runner.RunError, 'ENVIRONMENT_INVALID'):
            self.binding({key: value for key, value in bound.items() if key != 'workspaceServices'})
        with self.assertRaisesRegex(runner.RunError, 'ENVIRONMENT_INVALID'):
            self.binding(bound | {'memoryMiB': 256})
        with self.assertRaisesRegex(runner.RunError, 'ENVIRONMENT_INVALID'):
            self.binding(request(version | {'services': [version['services'][0] | {'image': self.image}]}))
        with self.assertRaisesRegex(runner.RunError, 'DELEGATION_UNAVAILABLE'):
            runner.start(self.driver, isolation, rootfs, None, bound)

    def test_environment_and_process_rejections(self):
        with self.assertRaisesRegex(runner.RunError, 'ENVIRONMENT_CHANGED'):
            self.binding(self.request | {'environment': self.request['environment'] + ' '})
        with self.assertRaisesRegex(runner.RunError, 'RUNTIME_NOT_REGISTERED'):
            self.binding(self.request | {'runtime': 'dotnet'})
        with self.assertRaises(ValueError):
            self.binding(self.request | {'argv': ['relative-command']})

    def test_ide_registration_requires_the_pinned_image_and_fixed_arguments(self):
        def bind(reference, arguments):
            environment = json.dumps({'version': 1, 'runtimes': [
                {'key': 'code-server', 'version': '4.146.0', 'image': reference},
            ]}, separators=(',', ':'))
            request = self.request | {'runtime': 'code-server', 'environment': environment, 'argv': arguments,
                                      'storage': self.request['storage'] | {
                                          'environmentSha256': hashlib.sha256(environment.encode()).hexdigest()}}
            return runner.request_binding(self.driver, isolation, rootfs, request, ide=ide)

        pinned = 'codercom/code-server@' + ide.IMAGE
        self.assertEqual(pinned, bind(pinned, ide.ARGV.copy())[0])
        python = 'whaledeck/code-server-python@' + ide.PYTHON_IMAGE
        self.assertEqual(python, bind(python, ide.ARGV.copy())[0])
        dotnet = 'whaledeck/code-server-dotnet@' + ide.DOTNET_IMAGE
        self.assertEqual(dotnet, bind(dotnet, ide.ARGV.copy())[0])
        node = 'whaledeck/code-server-node@' + ide.NODE_IMAGE
        self.assertEqual(node, bind(node, ide.ARGV.copy())[0])
        dotnet_node = 'whaledeck/code-server-dotnet-node@' + ide.DOTNET_NODE_IMAGE
        self.assertEqual(dotnet_node, bind(dotnet_node, ide.ARGV.copy())[0])
        with self.assertRaisesRegex(runner.RunError, 'IDE_PIN_INVALID'):
            bind(self.image, ide.ARGV.copy())
        with self.assertRaisesRegex(runner.RunError, 'IDE_PIN_INVALID'):
            bind(pinned, ['/usr/bin/code-server', '--bind-addr', '0.0.0.0:8080'])

    def test_debugger_state_is_bounded_and_specific_to_the_ide_image(self):
        config = {'mounts': [], 'process': {'user': {'uid': 10001, 'gid': 10001}, 'env': []},
                  'linux': {'resources': {'pids': {'limit': 128}}}}
        ide.configure_debugger(config, ide.IMAGE)
        self.assertEqual([], config['mounts'])
        self.assertEqual([], config['process']['env'])

        ide.configure_debugger(config, ide.NODE_IMAGE)
        self.assertEqual([], config['mounts'])
        self.assertEqual(['UV_THREADPOOL_SIZE=2', 'NODE_OPTIONS=--v8-pool-size=1'], config['process']['env'])
        config['process']['env'].clear()

        dotnet_mount = {
            'destination': '/dev/shm', 'type': 'tmpfs', 'source': 'tmpfs',
            'options': ['nosuid', 'nodev', 'noexec', 'mode=0700', 'size=4m', 'nr_inodes=128',
                        'uid=10001', 'gid=10001'],
        }
        for digest, tasks in ((ide.DOTNET_IMAGE, 128), (ide.DOTNET_NODE_IMAGE, 144)):
            ide.configure_debugger(config, digest)
            self.assertEqual([dotnet_mount], config['mounts'])
            self.assertEqual(['UV_THREADPOOL_SIZE=2', 'NODE_OPTIONS=--v8-pool-size=1'], config['process']['env'])
            self.assertEqual({'limit': tasks}, config['linux']['resources']['pids'])
            config['mounts'].clear()
            config['process']['env'].clear()
            config['linux']['resources']['pids']['limit'] = 128

        ide.configure_debugger(config, ide.PYTHON_IMAGE)
        self.assertEqual(['UV_THREADPOOL_SIZE=2', 'NODE_OPTIONS=--v8-pool-size=1'], config['process']['env'])
        self.assertEqual([{
            'destination': '/usr/lib/code-server/lib/vscode/extensions/ms-python.debugpy/.noConfigDebugAdapterEndpoints',
            'type': 'tmpfs', 'source': 'tmpfs',
            'options': ['nosuid', 'nodev', 'noexec', 'mode=0700', 'size=1m', 'nr_inodes=128',
                        'uid=10001', 'gid=10001'],
        }], config['mounts'])

    def test_preview_rotation_and_peer_rejection_are_scoped_to_each_slot(self):
        cgroup = Path('/proc/self/cgroup').read_text().strip()
        if not cgroup.startswith('0::') or '\n' in cgroup:
            self.skipTest('Requires the cgroup v2 process view')
        with tempfile.TemporaryDirectory() as base, contextlib.ExitStack() as stack:
            tasks = Path(base) / 'tasks'
            registered = Path(base) / 'registered'
            tasks.mkdir()
            registered.mkdir()
            descriptors = []
            for directory in (base, tasks, registered):
                fd = os.open(directory, ide.DIR)
                stack.callback(os.close, fd)
                descriptors.append(fd)
            instance = ide.Instance(*descriptors, 'a' * 32, os.getuid(), os.getgid())

            def serve(slot):
                listener = stack.enter_context(socket.socket(socket.AF_UNIX, socket.SOCK_STREAM))
                path = tasks / f'preview-{slot}.sock'
                listener.bind(str(path))
                path.chmod(0o600)
                listener.listen(4)
                return path, listener

            first, listener = serve(1)
            serve(2)
            (tasks / 'preview-3.sock').symlink_to(first)
            (tasks / 'preview-4.sock').write_text('regular file')
            instance.refresh_previews(cgroup[3:], 0)
            frontend = (registered / 'active-1').readlink()
            backend = (registered / 'active-2').readlink()
            self.assertTrue(os.path.samefile(first, registered / (str(frontend) + '.sock')))
            self.assertFalse((registered / 'active-3').is_symlink())
            self.assertFalse((registered / 'active-4').is_symlink())

            listener.close()
            first.unlink()
            replacement, _ = serve(1)
            instance.refresh_previews(cgroup[3:], 3)
            successor = (registered / 'active-1').readlink()
            self.assertNotEqual(frontend, successor)
            self.assertTrue(os.path.samefile(replacement, registered / (str(successor) + '.sock')))
            self.assertFalse((registered / (str(frontend) + '.sock')).exists())
            self.assertEqual(backend, (registered / 'active-2').readlink())

            instance.refresh_previews(cgroup[3:] + '/different', 6)
            self.assertEqual([], list(registered.iterdir()))

    @unittest.skipUnless(os.geteuid() == 0, 'Requires a privileged test fixture for workload ownership')
    def test_trx_bundle_seals_all_members_and_rejects_partial_sets(self):
        with tempfile.TemporaryDirectory() as temporary:
            output = Path(temporary) / 'output'
            run = Path(temporary) / 'run'
            output.mkdir()
            run.mkdir()
            with self.driver.absolute(output) as slot, self.driver.absolute(run) as destination:
                def capture():
                    return runner.seal_report(self.driver, slot, destination, ('Trx', None))

                def member(name, content):
                    path = output / name
                    path.write_bytes(content)
                    os.chown(path, runner.RUN_UID, runner.RUN_UID)
                    return path

                self.assertEqual('Missing', capture()['state'])
                beta = member('tests_beta.trx', b'second')
                alpha = member('tests_alpha.trx', b'first')
                member('attachment.bin', b'not a report')
                unsafe = output / 'tests_extra.trx'
                unsafe.symlink_to(beta)
                self.assertEqual('Rejected', capture()['state'])
                self.assertEqual([], list(run.iterdir()))
                unsafe.unlink()
                with open(beta, 'wb') as stream:
                    stream.truncate(runner.REPORT_LIMIT - 1)
                self.assertEqual('TooLarge', capture()['state'])
                self.assertEqual([], list(run.iterdir()))
                beta.write_bytes(b'second')
                with patch.object(runner, 'TRX_BUNDLE_MAX_FILES', 1):
                    self.assertEqual('TooLarge', capture()['state'])
                expected = (b'WDTRX\x01' + struct.pack('<II', 2, 5) + b'first' +
                            struct.pack('<I', 6) + b'second')
                self.assertEqual({'format': 'Trx', 'state': 'Present', 'size': len(expected),
                                  'sha256': hashlib.sha256(expected).hexdigest()}, capture())
                self.assertEqual(expected, (run / runner.REPORT).read_bytes())
                self.assertEqual(b'first', alpha.read_bytes())

    @unittest.skipUnless(os.geteuid() == 0, 'Requires a privileged test fixture for workload ownership')
    def test_coverage_collection_binds_both_groups_and_preserves_independent_failure(self):
        with tempfile.TemporaryDirectory() as temporary:
            output = Path(temporary) / 'output'
            run = Path(temporary) / 'run'
            output.mkdir()
            run.mkdir()
            with self.driver.absolute(output) as slot, self.driver.absolute(run) as destination:
                def capture(format_name, expected):
                    manifest = runner.seal_report(self.driver, slot, destination, (format_name, 'coverage'))
                    report = run / runner.REPORT
                    self.assertEqual(expected, report.read_bytes())
                    self.assertEqual({'format': format_name, 'state': 'Present', 'size': len(expected),
                                      'sha256': hashlib.sha256(expected).hexdigest()}, manifest)
                    report.unlink()

                def member(path, content):
                    path.write_bytes(content)
                    os.chown(path, runner.RUN_UID, runner.RUN_UID)

                header = b'WDTEST\x01'
                tests = struct.pack('<BI', 0, 1) + b'J'
                coverage = bytes((0, 1)) + struct.pack('<I', 1) + b'L'
                member(output / 'tests.xml', b'J')
                member(output / 'coverage.lcov', b'L')
                capture('JUnit', header + tests + coverage)
                (output / 'tests.xml').unlink()
                capture('JUnit', header + struct.pack('<BI', 1, 0) + coverage)

                member(output / 'tests_a.trx', b'T')
                trx = b'WDTRX\x01' + struct.pack('<II', 1, 1) + b'T'
                tests = struct.pack('<BI', 0, len(trx)) + trx
                folder = output / '539dc038-d289-435c-9342-c0f7f9ff10fd'
                folder.mkdir()
                os.chown(folder, runner.RUN_UID, runner.RUN_UID)
                report = folder / 'coverage.cobertura.xml'
                member(report, b'C')
                coverage = bytes((0, 1)) + struct.pack('<I', 1) + b'C'
                capture('Trx', header + tests + coverage)
                with patch.object(runner, 'REPORT_LIMIT', len(header + tests + coverage) - 1):
                    capture('Trx', header + tests + bytes((3, 0)))
                report.unlink()
                report.symlink_to(output / 'coverage.lcov')
                capture('Trx', header + tests + bytes((2, 0)))
                report.unlink()
                capture('Trx', header + tests + bytes((1, 0)))

    @unittest.skipUnless(os.geteuid() == 0, 'Requires a privileged test fixture for workload ownership')
    def test_report_slot_refuses_indirection_and_seals_only_bounded_workload_output(self):
        with tempfile.TemporaryDirectory() as temporary:
            base = Path(temporary)
            output, run = base / 'output', base / 'run'
            output.mkdir()
            run.mkdir()
            sentinel = base / 'sentinel'
            sentinel.write_bytes(b'untouched')
            os.chown(sentinel, runner.RUN_UID, runner.RUN_UID)
            entry = output / 'tests.xml'
            with self.driver.absolute(output) as slot, self.driver.absolute(run) as destination:
                def capture():
                    return runner.seal_report(self.driver, slot, destination, ('JUnit', entry.name))

                self.assertEqual('Missing', capture()['state'])
                entry.symlink_to(sentinel)
                self.assertEqual('Rejected', capture()['state'])
                entry.unlink()
                os.link(sentinel, entry)
                self.assertEqual('Rejected', capture()['state'])
                entry.unlink()
                os.mkfifo(entry)
                self.assertEqual('Rejected', capture()['state'])
                entry.unlink()
                entry.touch()
                os.chown(entry, runner.RUN_UID, runner.RUN_UID)
                with entry.open('wb') as stream:
                    stream.truncate(runner.REPORT_LIMIT + 1)
                self.assertEqual('TooLarge', capture()['state'])
                self.assertEqual([], list(run.iterdir()))

                raw = b'<testsuite><testcase name="local"/></testsuite>'
                entry.write_bytes(raw)
                self.assertEqual({'format': 'JUnit', 'state': 'Present', 'size': len(raw),
                    'sha256': hashlib.sha256(raw).hexdigest()}, capture())
                sealed = run / runner.REPORT
                self.assertEqual([sealed], list(run.iterdir()))
                self.assertEqual(raw, sealed.read_bytes())
                self.assertEqual(0, sealed.stat().st_uid)
                self.assertEqual(0o600, sealed.stat().st_mode & 0o777)
                self.assertEqual(b'untouched', sentinel.read_bytes())

    @unittest.skipUnless(os.geteuid() == 0, 'Needs root or a private user namespace')
    def test_staging_cannot_regain_the_quota_override_after_exec(self):
        pid = os.fork()
        if pid == 0:
            try:
                runner.enforce_staging_quota()
                script = '''from pathlib import Path
for line in Path('/proc/self/status').read_text().splitlines():
    if line.startswith(('CapInh:', 'CapPrm:', 'CapEff:', 'CapBnd:', 'CapAmb:')):
        assert not int(line.split()[1], 16) & (1 << 24), line
'''
                os.execl(sys.executable, sys.executable, '-I', '-c', script)
            finally:
                os._exit(1)
        _, status = os.waitpid(pid, 0)
        self.assertEqual(0, os.waitstatus_to_exitcode(status))

    def test_timeout_cleanup_targets_the_exact_workspace_and_run(self):
        with tempfile.TemporaryDirectory() as folder:
            identifier = self.request['storage']['workspaceId']
            run_id = self.request['runId']
            timeout = subprocess.TimeoutExpired('runc', 30)
            with patch.object(runner, 'monitored_process', side_effect=timeout) as start_run, \
                    patch.object(runner.subprocess, 'run') as run:
                self.assertEqual(('TimedOut', None), runner.execute(Path(folder), identifier, run_id, 30))
            start, delete = start_run.call_args.args[0], run.call_args.args[0]
            name = f'whaledeck-dev-{identifier.replace("-", "")}-{run_id}'
            self.assertEqual(name, start[-1])
            self.assertEqual(start[:3] + ['delete', '--force', name], delete)

    def test_runtime_signal_or_uncertain_cleanup_never_returns_a_result(self):
        for first, second in ((subprocess.CompletedProcess('runc', -9), None),
                              (subprocess.TimeoutExpired('runc', 30), subprocess.CalledProcessError(1, 'runc'))):
            with tempfile.TemporaryDirectory() as folder, patch.object(runner, 'monitored_process', side_effect=
                    first if isinstance(first, BaseException) else None, return_value=first), \
                    patch.object(runner.subprocess, 'run', side_effect=second):
                with self.assertRaisesRegex(runner.RunError, 'CLEANUP_UNCONFIRMED'):
                    runner.execute(Path(folder), self.request['storage']['workspaceId'], self.request['runId'], 30)

    @unittest.skipUnless(os.geteuid() == 0, 'Needs root or a private user namespace')
    def test_reclaim_preserves_a_legacy_bundle_without_cgroup_proof(self):
        with tempfile.TemporaryDirectory() as folder:
            bundle = Path(folder) / 'bundle'
            bundle.mkdir()
            fd = os.open(folder, os.O_RDONLY | os.O_DIRECTORY)
            try:
                with self.assertRaisesRegex(runner.RunError, 'EXECUTION_PROOF_MISSING'):
                    control.settle(self.driver, fd, stop=False, refuse=runner.refuse)
                self.assertTrue(bundle.is_dir())
            finally:
                os.close(fd)

    @unittest.skipUnless(os.geteuid() == 0, 'Needs root or a private user namespace')
    def test_recreated_scope_path_never_receives_a_kill(self):
        with tempfile.TemporaryDirectory() as folder:
            group = Path(folder) / 'system.slice' / f'whaledeck-development-run-start-{"1" * 32}.service'
            group.mkdir(parents=True)
            kill = group / 'cgroup.kill'
            kill.write_bytes(b'0')
            fd = os.open(folder, os.O_RDONLY | os.O_DIRECTORY)
            try:
                rootfs.write_metadata(fd, control.EXECUTION, {'bootId': control.boot_identity(),
                    'path': '/' + str(group.relative_to(folder)), 'device': group.stat().st_dev, 'inode': group.stat().st_ino + 1})
                cancel = Path(folder) / control.CANCEL
                cancel.write_bytes(b'0')
                cancel.chmod(0o600)
                with patch.object(control, 'CGROUP_ROOT', Path(folder)), self.assertRaisesRegex(runner.RunError, 'EXECUTION_PROOF_CHANGED'):
                    control.settle(self.driver, fd, stop=True, refuse=runner.refuse)
                self.assertEqual(b'0', kill.read_bytes())
                self.assertEqual(b'0', cancel.read_bytes())
            finally:
                os.close(fd)

    def test_pinned_scope_is_not_empty_until_events_or_original_path_prove_it(self):
        with tempfile.TemporaryDirectory() as folder:
            group = Path(folder) / 'scope'
            group.mkdir()
            with self.driver.absolute(Path(folder)) as root, self.driver.opened(root, 'scope', os.O_RDONLY | os.O_DIRECTORY) as fd:
                identity = os.fstat(fd)
                self.assertFalse(control.scope_empty(self.driver, root, fd, 'scope', identity, runner.refuse))
                group.rmdir()
                self.assertTrue(control.scope_empty(self.driver, root, fd, 'scope', identity, runner.refuse))


if __name__ == '__main__':
    unittest.main()
