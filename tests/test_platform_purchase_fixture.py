"""Real loopback HTTP checks for the disposable VM fixture's transport."""
import importlib.util
import http.client
import os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import threading
import unittest
from unittest.mock import patch


PATH = Path(__file__).resolve().parents[1] / 'deploy/validation/installed_purchase_fixture.py'
SPEC = importlib.util.spec_from_file_location('installed_purchase_fixture_http_test', PATH)
FIXTURE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(FIXTURE)


class PurchaseFixtureRegistrationTests(unittest.TestCase):
    def test_fixed_reader_selects_existing_legacy_portable_and_custom_namespaces(self):
        for root in ['/data/WhaleDeck', '/var/lib/whaledeck-data', '/srv/custom/managed']:
            with self.subTest(root=root), patch.object(FIXTURE, 'run', return_value='WHALEDECK_MANAGED_DATA_ROOT\t' + root) as command:
                with patch.dict(os.environ, {'WHALEDECK_MANAGED_DATA_ROOT': '/ignored/path'}):
                    self.assertEqual(Path(root) / 'apps/purchase-list-generator', FIXTURE.registered_install())
                command.assert_called_once_with('python3', '-B', '-I', '/usr/local/libexec/whaledeck-managed-paths.py', 'environment')

    def test_invalid_reader_output_is_refused_without_a_legacy_fallback(self):
        for response in ['', 'OTHER\t/srv/data', 'WHALEDECK_MANAGED_DATA_ROOT\trelative/data',
                         'WHALEDECK_MANAGED_DATA_ROOT\t/srv/../data', 'WHALEDECK_MANAGED_DATA_ROOT\t/srv/./data',
                         'WHALEDECK_MANAGED_DATA_ROOT\t/srv/a b', 'WHALEDECK_MANAGED_DATA_ROOT\t/srv/data\nEXTRA\t/srv/other']:
            with self.subTest(response=response), patch.object(FIXTURE, 'run', return_value=response), self.assertRaises(ValueError):
                FIXTURE.registered_install()

    def test_reader_refusal_propagates_without_retry_or_fallback(self):
        failure = FIXTURE.FixtureCommandFailure('fixed-command', 1, 2)
        with patch.object(FIXTURE, 'run', side_effect=failure) as command, self.assertRaises(FIXTURE.FixtureCommandFailure):
            FIXTURE.registered_install()
        self.assertEqual(1, command.call_count)


class PurchaseFixtureHttpTests(unittest.TestCase):
    def setUp(self):
        self.requests = []
        self.connections = []
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def respond(self):
                body = self.rfile.read(int(self.headers.get('Content-Length', '0')))
                owner.requests.append((self.command, self.path, dict(self.headers), body))
                response = b'{"saved":true}'
                self.send_response(503 if self.path == '/refused' else 200)
                self.send_header('Content-Length', str(len(response) + (10 if self.path == '/interrupted' else 0)))
                self.end_headers()
                self.wfile.write(response)
            do_GET = respond
            do_POST = respond
            def log_message(self, *_):
                pass

        self.server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.original_port = FIXTURE.PORT
        FIXTURE.PORT = self.server.server_port

        class Connection(http.client.HTTPConnection):
            def __init__(connection, *args, **kwargs):
                super().__init__(*args, **kwargs)
                owner.connections.append(connection)
                connection.was_closed = False
            def close(connection):
                connection.was_closed = True
                return super().close()

        self.connection_patch = patch.object(http.client, 'HTTPConnection', Connection)
        self.connection_patch.start()

    def tearDown(self):
        self.connection_patch.stop()
        FIXTURE.PORT = self.original_port
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=2)

    def test_read_uses_the_imported_http_module_and_closes_connection(self):
        self.assertEqual(FIXTURE.get('/overview'), {'saved': True})
        self.assertEqual(self.requests[0][:2], ('GET', '/overview'))
        self.assertTrue(all(connection.was_closed for connection in self.connections))

    def test_write_preserves_canonical_body_origin_and_single_attempt(self):
        payload = {'title': 'isolated test', 'count': 4}
        self.assertEqual(FIXTURE.request('/lists', payload), (200, b'{"saved":true}'))
        self.assertEqual(len(self.requests), 1)
        method, path, headers, body = self.requests[0]
        self.assertEqual((method, path), ('POST', '/lists'))
        self.assertEqual(headers['Origin'], f'http://127.0.0.1:{FIXTURE.PORT}')
        self.assertEqual(body, FIXTURE.canonical(payload))
        self.assertTrue(all(connection.was_closed for connection in self.connections))

    def test_http_refusal_is_returned_once_without_replay(self):
        self.assertEqual(FIXTURE.request('/refused', {'once': True})[0], 503)
        self.assertEqual(len(self.requests), 1)

    def test_interrupted_response_does_not_repeat_a_post_and_closes_connection(self):
        with self.assertRaises(http.client.IncompleteRead):
            FIXTURE.request('/interrupted', {'once': True})
        self.assertEqual(len(self.requests), 1)
        self.assertTrue(all(connection.was_closed for connection in self.connections))


if __name__ == '__main__':
    unittest.main()
