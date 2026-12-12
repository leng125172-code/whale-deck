"""Host refusal, fixed-reader contract and bounded diagnostics for isolated UI QA."""
import importlib.util
from pathlib import Path
import subprocess
import sys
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
        for action in ['setup', 'inspect', 'cleanup']:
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


if __name__ == '__main__':
    unittest.main()
