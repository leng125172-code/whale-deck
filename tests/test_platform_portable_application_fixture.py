"""Host refusal, fixed-reader contract and bounded diagnostics for isolated UI QA."""
import importlib.util
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import hashlib
from pathlib import Path
import subprocess
import sys
import sqlite3
import tempfile
import threading
import unittest
from unittest.mock import patch

PATH = Path(__file__).resolve().parents[1] / 'deploy/validation/installed_portable_application_fixture.py'
SPEC = importlib.util.spec_from_file_location('portable_application_qa_test', PATH)
M = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(M)


class PortableApplicationFixtureTests(unittest.TestCase):
    def test_unprivileged_cli_refuses_before_readers_docker_or_context_files(self):
        import os
        if os.geteuid() == 0:
            self.skipTest('This boundary requires an unprivileged caller')
        for action in ['setup', 'inspect', 'write', 'business', 'failure', 'cleanup']:
            with self.subTest(action=action):
                result = subprocess.run([sys.executable, '-B', '-I', str(PATH), action], capture_output=True, text=True, timeout=5)
                self.assertEqual(1, result.returncode)
                self.assertEqual('', result.stdout)
                self.assertEqual('This fixed fixture is restricted to root inside a disposable QA VM.\n', result.stderr)

    def test_reader_failure_or_malformed_output_never_chooses_a_legacy_directory(self):
        for value in ['', 'OTHER\t/srv/data', 'WHALEDECK_MANAGED_DATA_ROOT\t/srv/../data',
                      'WHALEDECK_MANAGED_DATA_ROOT\t/srv/data\nOTHER\t/srv/extra']:
            with self.subTest(value=value), patch.object(M, 'run', return_value=value), self.assertRaises(ValueError):
                M.directory()
        with patch.object(M, 'run', side_effect=ValueError('reader refused')) as command, self.assertRaises(ValueError):
            M.directory()
        self.assertEqual(1, command.call_count)

    def test_actual_command_output_is_read_without_shell_or_replay(self):
        self.assertEqual('fixed-result', M.run(sys.executable, '-c', 'print("fixed-result")'))

    def test_actual_failed_command_does_not_expose_diagnostic_body(self):
        with self.assertRaises(ValueError) as captured:
            M.run(sys.executable, '-c', 'import sys;sys.stderr.write("private-fixture-diagnostic");sys.exit(2)')
        self.assertEqual('The fixed portable application QA command failed', str(captured.exception))

    def test_failure_refuses_other_or_running_application_before_reading_retained_data(self):
        good = {'Image': M.IMAGE, 'Id': 'a' * 64,
                'Config': {'User': '1000:1000', 'Entrypoint': M.FAILED_ENTRYPOINT,
                           'Labels': {'com.docker.compose.project': M.PROJECT,
                                      'com.docker.compose.service': 'app'}},
                'State': {'Running': False, 'Status': 'created', 'ExitCode': 127, 'Pid': 0,
                          'Error': 'fixed missing entrypoint'},
                'Mounts': [{'Type': 'volume', 'Name': M.VOLUME,
                            'Destination': '/var/lib/purchase-list-generator', 'RW': True}]}
        import copy
        for field, value in [('Image', 'different'), ('Running', True), ('Entrypoint', ['/other']),
                             ('Volume', 'other-volume'), ('Readonly', False), ('Error', '')]:
            bad = copy.deepcopy(good)
            if field in ('Running', 'Error'): bad['State'][field] = value
            elif field == 'Entrypoint': bad['Config'][field] = value
            elif field == 'Volume': bad['Mounts'][0]['Name'] = value
            elif field == 'Readonly': bad['Mounts'][0]['RW'] = value
            else: bad[field] = value
            with (self.subTest(field=field), patch.object(M, 'directory', return_value=Path('/unused')),
                  patch.object(M, 'run', return_value=json.dumps([bad])), patch.object(M.time, 'sleep'),
                  patch.object(M, 'retained_data') as retained):
                with self.assertRaises(ValueError): M.failure()
                retained.assert_not_called()

    def test_restart_backoff_requires_exit_127_no_live_process_and_actual_restart_flag(self):
        value = {'RestartCount': 3, 'State': {'Running': True, 'Restarting': True,
                 'Status': 'restarting', 'ExitCode': 127, 'Pid': 0}}
        self.assertTrue(M.failed_state(value))
        import copy
        for key, replacement in [('ExitCode', 0), ('Pid', 42), ('Restarting', False), ('Status', 'running')]:
            invalid = copy.deepcopy(value); invalid['State'][key] = replacement
            with self.subTest(key=key): self.assertFalse(M.failed_state(invalid))
        value['RestartCount'] = 0
        self.assertFalse(M.failed_state(value))

    def test_business_transport_uses_fixed_origin_and_bounds_real_http_responses(self):
        received = []

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_POST(self):
                received.append((self.path, self.headers.get('Origin'),
                                 json.loads(self.rfile.read(int(self.headers['Content-Length'])))))
                self.send_response(201)
                self.send_header('Content-Length', '15')
                self.end_headers()
                self.wfile.write(b'{"stored":true}')

            def do_GET(self):
                raw = b'x' * (8 * 1024 * 1024 + 1) if self.path == '/oversized' else b'private-service-error'
                self.send_response(200 if self.path == '/oversized' else 503)
                self.send_header('Content-Length', str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

        server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        connection = http.client.HTTPConnection

        def private_transport(host, port, timeout):
            self.assertEqual(('127.0.0.1', 18766, 15), (host, port, timeout))
            return connection('127.0.0.1', server.server_port, timeout=timeout)

        try:
            # Redirect only this test to an ephemeral synthetic server. Never contact
            # the real procurement port on the development workstation.
            with patch.object(M.http.client, 'HTTPConnection', side_effect=private_transport):
                self.assertEqual({'stored': True}, json.loads(M.request('/write', {'title': 'synthetic'}, expected=201)))
                for path in ['/refused', '/oversized']:
                    with self.subTest(path=path), self.assertRaises(ValueError) as captured:
                        M.request(path)
                    self.assertEqual('The fixed synthetic business request failed', str(captured.exception))
            self.assertEqual([('/write', 'http://127.0.0.1:18766', {'title': 'synthetic'})], received)
        finally:
            server.shutdown(); server.server_close(); thread.join(timeout=5)
            self.assertFalse(thread.is_alive())

    def test_retained_probe_reads_checkpointed_wal_database_and_refuses_pending_wal(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            path = root / 'purchase.sqlite3'
            db = sqlite3.connect(path)
            db.execute('PRAGMA journal_mode=WAL')
            db.execute('CREATE TABLE lists(id INTEGER PRIMARY KEY,title TEXT,revision INTEGER)')
            db.execute("INSERT INTO lists VALUES(1,'synthetic-retention',1)")
            db.commit(); db.close()
            self.assertEqual(b'\x02\x02', path.read_bytes()[18:20])
            self.assertFalse((root / 'purchase.sqlite3-wal').exists())
            before = hashlib.sha256(path.read_bytes()).hexdigest()
            path.chmod(0o400); root.chmod(0o500)
            try:
                result = subprocess.run([sys.executable, '-c', M.retained_sqlite_probe(str(root)), '1'],
                                        capture_output=True, text=True, timeout=10)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual({'integrity': [['ok']], 'foreignKeys': [],
                    'list': ['synthetic-retention', 1], 'originalDataFileUnchanged': True},
                    json.loads(result.stdout))
                self.assertEqual(['purchase.sqlite3'], [p.name for p in root.iterdir()])
                self.assertEqual(before, hashlib.sha256(path.read_bytes()).hexdigest())
            finally:
                root.chmod(0o700); path.chmod(0o600)
            db = sqlite3.connect(path)
            try:
                db.execute('PRAGMA wal_autocheckpoint=0')
                db.execute("INSERT INTO lists VALUES(2,'uncheckpointed',1)")
                db.commit()
                wal = root / 'purchase.sqlite3-wal'
                self.assertTrue(wal.exists())
                pending = hashlib.sha256(wal.read_bytes()).hexdigest()
                result = subprocess.run([sys.executable, '-c', M.retained_sqlite_probe(str(root)), '1'],
                                        capture_output=True, text=True, timeout=10)
                self.assertNotEqual(0, result.returncode)
                self.assertEqual('', result.stdout)
                self.assertIn('WAL; immutable inspection was refused', result.stderr)
                self.assertEqual(pending, hashlib.sha256(wal.read_bytes()).hexdigest())
            finally:
                db.close()


if __name__ == '__main__':
    unittest.main()
