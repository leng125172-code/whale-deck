import importlib.util
import json
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import patch

# Only the immutable QA media file is substituted. Load a private module so the
# disposable test revision cannot escape into a guest command or another test.
spec = importlib.util.spec_from_file_location('packing_probe', Path(__file__).with_name('installed_website_business.py'))
probe = importlib.util.module_from_spec(spec)
media = Path('/mnt/wd-tavern-proof/revisions')
read_text = Path.read_text
stat = Path.stat
with patch.object(Path, 'stat', lambda p, **kw: SimpleNamespace(st_uid=0, st_mode=0o400) if p == media else stat(p, **kw)), \
     patch.object(Path, 'read_text', lambda p, **kw: '\n'.join(c * 40 for c in 'abc') if p == media else read_text(p, **kw)):
    spec.loader.exec_module(probe)


class InstalledSiteExamples(unittest.TestCase):
    def run_cases(self, mutate=lambda port, path, status, data: (status, data)):
        connections = []

        class Connection:
            def __init__(self, host, port, timeout):
                self.host, self.port, self.timeout = host, port, timeout
                self.closed = False
                connections.append(self)

            def request(self, method, path):
                self.method, self.path = method, path

            def getresponse(self):
                status = 200
                if self.path == '/healthz':
                    data = b'ok'
                elif self.path == '/api/packing?pieces=0':
                    status, data = 400, b'{"error":"invalid_quantity"}'
                else:
                    pieces = int(self.path.split('=')[1])
                    label = {18771: '.NET / C#', 18772: 'Node / Vue', 18773: 'Python'}[self.port]
                    data = json.dumps(dict(runtime=label, pieces=pieces, capacity=25,
                                           boxes=(pieces + 24) // 25, lastBox=pieces % 25 or 25)).encode()
                self.status, self.data = mutate(self.port, self.path, status, data)
                return self

            def read(self, size):
                return self.data[:size]

            def close(self):
                self.closed = True

        with patch.object(probe.http.client, 'HTTPConnection', Connection):
            try:
                result = probe.packing_calculations()
            finally:
                self.assertTrue(all(item.closed for item in connections))
        self.assertEqual(len(connections), 12)
        self.assertTrue(all((c.host, c.timeout, c.method) == ('127.0.0.1', 3, 'GET') for c in connections))
        self.assertEqual([c.port for c in connections], [18771] * 4 + [18772] * 4 + [18773] * 4)
        return result

    def test_tls_fixture_can_still_read_installed_revision(self):
        self.assertEqual(probe.SOURCE, 'b' * 40)

    def test_all_three_use_saved_capacity(self):
        samples = self.run_cases()
        self.assertEqual([s['id'] for s in samples], ['packing-dotnet', 'packing-node', 'packing-python'])
        for sample in samples:
            self.assertEqual(sample['samples'], [
                {'pieces': 125, 'boxes': 5, 'lastBox': 25}, {'pieces': 126, 'boxes': 6, 'lastBox': 1}])

    def test_rejects_default_capacity_and_wrong_results(self):
        for change in [dict(capacity=12), dict(boxes=5), dict(lastBox=True), dict(runtime='.NET / C#'),
                       dict(pieces=125), dict(extra='unexpected')]:
            with self.subTest(change=change):
                def mutate(port, path, status, data):
                    if port == 18773 and path.endswith('=126'):
                        data = json.dumps({**json.loads(data), **change}).encode()
                    return status, data

                with self.assertRaisesRegex(ValueError, 'PACKING_CALCULATION_MISMATCH'):
                    self.run_cases(mutate)

    def test_bad_health_wrong_status_and_oversized_responses_fail_closed(self):
        for path, code, body in [('/healthz', 200, b'no'), ('/healthz', 302, b'ok'),
                                 ('/api/packing?pieces=125', 200, b'x' * 4097),
                                 ('/api/packing?pieces=0', 200, b'{}'), ('/api/packing?pieces=0', 400, b'{}')]:
            with self.subTest(path=path, status=code), self.assertRaises(ValueError):
                self.run_cases(lambda _, p, s, d: (code, body) if p == path else (s, d))
