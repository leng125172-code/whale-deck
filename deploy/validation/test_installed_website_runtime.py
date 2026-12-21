import json
import subprocess
import unittest
from unittest.mock import patch

from installed_website_runtime import startup_failure


class RuntimeFailureTest(unittest.TestCase):
    fields = dict(Stage='runtime-creation', Step='create-container', Kind='Timeout',
                  ElapsedMilliseconds=45001)

    def read(self, raw, invocation=b'a' * 32):
        with patch('installed_website_runtime.subprocess.run', side_effect=[
            subprocess.CompletedProcess([], 0, invocation),
            subprocess.CompletedProcess([], 0, raw)]) as run:
            result = startup_failure()
        if invocation == b'a' * 32:
            args = run.call_args.args[0]
            self.assertIn('_SYSTEMD_INVOCATION_ID=' + 'a' * 32, args)
            self.assertIn('-b', args)
            self.assertIn('whaledeck-agent.service', args)
        else:
            self.assertEqual(run.call_count, 1)
        return result

    def event(self, **extra):
        return json.dumps(dict(Message='WEBSITE_RUNTIME_REGISTRATION_DEFERRED',
                               Properties={**self.fields, 'Extra': 'private', **extra},
                               Exception='private')).encode()

    def test_only_known_fields(self):
        self.assertEqual(self.read(self.event()), self.fields)

    def test_no_fallback_to_previous_invocation(self):
        for invocation in (b'', b'--all', b'f' * 33):
            self.assertIsNone(self.read(self.event(), invocation))

    def test_invalid_fields(self):
        for key in ('Stage', 'Step', 'Kind', 'ElapsedMilliseconds'):
            self.assertIsNone(self.read(self.event(**{key: 'private'})))
        for value in (True, -1, 1.5, 86400001):
            self.assertIsNone(self.read(self.event(ElapsedMilliseconds=value)))

    def test_invalid_journal(self):
        for raw in (b'', b'{}', self.event() * 2, self.event() + bytes(17000),
                    b'WEBSITE_RUNTIME_REGISTRATION_DEFERRED', self.event().replace(b'DEFERRED', b'OTHER')):
            self.assertIsNone(self.read(raw))

    def test_probe_failure_preserves_original_failure(self):
        for error in (FileNotFoundError(), subprocess.TimeoutExpired('journalctl', 5),
                      subprocess.CalledProcessError(1, 'systemctl')):
            with patch('installed_website_runtime.subprocess.run', side_effect=error):
                self.assertIsNone(startup_failure())
