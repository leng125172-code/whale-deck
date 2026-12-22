import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest

from report_acme_failure import main, summarize


class AcmeFailureReportTests(unittest.TestCase):
    def test_only_known_frames_and_categories_are_reported(self):
        log = b"""Assert.Equal() Failure: private value
System.TimeoutException: https://example.invalid/private
  at Example.Run() in /private/WebsiteHttpTests.Http01.cs:line 338
  at Example.Run() in /private/WebsiteHttpTests.Http01.cs:line 338
  at Example.Run() in /private/Other.cs:line 55
  at Example.Run() in /private/NativeWebsiteHttp01Tests.cs:line 132
"""
        self.assertEqual(summarize(log), {
            'categories': ['assertion', 'timeout'],
            'locations': ['WebsiteHttpTests.Http01.cs:338', 'NativeWebsiteHttp01Tests.cs:132']})

    def test_ignore_completed_suite_and_symlinks_and_read_tail(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for suffix in ('passed', 'failed', 'linked'):
                (root / ('website-acme.' + suffix)).mkdir()
            passed = root / 'website-acme.passed'
            (passed / 'result.json').write_text('{}')
            (passed / 'test.log').write_bytes(b'Assert.Throws')
            (root / 'website-acme.linked/test.log').symlink_to(passed / 'test.log')
            (root / 'website-acme.failed/test.log').write_bytes(
                b'Assert.Throws' + b'x' * 1048576 + b'\nRpcException: private')
            output = io.StringIO()
            with contextlib.redirect_stdout(output):
                main(root)
            self.assertEqual(json.loads(output.getvalue()),
                             {'suite': 'website-acme', 'categories': ['rpc'], 'locations': []})
