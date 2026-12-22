"""Run real Bash loader/dispatch with only CLI and systemd boundaries replaced.

This verifies argument expansion and rejection, not effective kernel isolation.
Actual Root policy, mount namespaces, Docker and reboot have separate VM gates.
"""
import json
import os
from pathlib import Path
import shlex
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class ApplicationBackupPathsTests(unittest.TestCase):
    def setUp(self):
        text = (ROOT / 'deploy/host/whaledeck-privileged').read_text()
        self.reader = text[text.index('application_backup_read() {'):text.index('load_application_backup_paths() {')]
        self.actions = text[text.index('  backup-target-capacity)'):text.index('  application-backup-run|')]
        for action in ('application-backup-export', 'application-backup-verify'):
            self.actions += '  ' + action + ')' + text.split('  ' + action + ')', 1)[1].split('\n    ;;', 1)[0] + '\n    ;;\n'
        self.loader = text.split('load_application_backup_paths() {', 1)[1].split('\n}\n', 1)[0]
        self.block = text.split('  application-backup-run|application-backup-cleanup-run)\n', 1)[1].split('\n    ;;', 1)[0]
        self.temporary = tempfile.TemporaryDirectory(prefix='wd-app-profile-'); self.addCleanup(self.temporary.cleanup)
        self.marker = Path(self.temporary.name) / 'reader-called'

    def execute(self, action, *arguments, root='/srv/native/persistent/whaledeck/application-backups', reply=None, code=0):
        cli = ('import os,sys; from pathlib import Path; Path(os.environ["PROFILE_MARKER"]).touch(); '
               'print(os.environ["PROFILE_REPLY"],end=""); sys.exit(int(os.environ["PROFILE_CODE"]))')
        loader = self.loader.replace('application_backup_read --environment',
            '"$PROFILE_PYTHON" -c ' + shlex.quote(cli))
        block = self.block.replace('exec /usr/bin/systemd-run',
            'exec "$PROFILE_PYTHON" -c ' + shlex.quote('import json,sys; print(json.dumps(sys.argv[1:]))'))
        script = 'set -Eeuo pipefail\naction=$1\nload_application_backup_paths() {' + loader + '\n}\n' + block
        return subprocess.run(['bash', '-c', script, 'profile', action, *arguments], capture_output=True, text=True, timeout=5,
            env={**os.environ, 'PROFILE_PYTHON': sys.executable, 'PROFILE_MARKER': str(self.marker),
                 'PROFILE_CODE': str(code), 'PROFILE_REPLY': 'WHALEDECK_APPLICATION_BACKUP_ROOT\t' + root + '\n' if reply is None else reply,
                 'approved_application_backup_root': '/unapproved/inherited', 'WHALEDECK_APPLICATION_BACKUP_ROOT': '/unapproved/request'})

    def test_legacy_and_registered_targets_have_exact_write_scopes_and_original_budgets(self):
        for root in ['/data/DockerData/whaledeck/application-backups', '/srv/native/persistent/whaledeck/application-backups']:
            for action, arguments in [('application-backup-run', ['demo', 'a' * 32, 'quiesced', 'b' * 64, '90']),
                                       ('application-backup-cleanup-run', ['demo', 'a' * 32, '14', '1', 'b' * 64])]:
                with self.subTest(root=root, action=action):
                    result = self.execute(action, *arguments, root=root); self.assertEqual(0, result.returncode, result.stderr)
                    argv = json.loads(result.stdout)
                    scopes = [x.removeprefix('--property=ReadWritePaths=') for x in argv if x.startswith('--property=ReadWritePaths=')]
                    self.assertEqual([root + ' /var/lib/whaledeck-application-backup'], scopes)
                    for value in ['RuntimeMaxSec=7200', 'TimeoutStopSec=120', 'NoNewPrivileges=yes', 'ProtectSystem=strict',
                                  'ProtectHome=yes', 'PrivateTmp=yes', 'PrivateDevices=yes', 'RestrictAddressFamilies=AF_UNIX',
                                  'CPUQuota=50%', 'MemoryMax=256M', 'IOWeight=50', 'KillMode=control-group', 'Restart=no',
                                  'CapabilityBoundingSet=CAP_DAC_READ_SEARCH CAP_DAC_OVERRIDE']:
                        self.assertIn('--property=' + value, argv)
                    self.assertIn('--property=ExecStopPost=/usr/bin/python3 /usr/local/libexec/whaledeck-application-backup.py recover-job ' + 'a' * 32, argv)
                    self.assertNotIn('/unapproved/inherited', result.stdout); self.assertNotIn('/unapproved/request', result.stdout)

    def test_reader_uses_fixed_command_and_only_export_can_write_lock_state(self):
        reader = self.reader.replace('exec /usr/bin/systemd-run',
            'exec "$PROFILE_PYTHON" -c ' + shlex.quote('import json,sys; print(json.dumps(sys.argv[1:]))'))
        script = 'set -Eeuo pipefail\n' + reader + '\naction=$1\ncase "$action" in\n' + self.actions + 'esac'
        job, digest = 'a' * 32, 'b' * 64
        for action, verb, args in [
                ('backup-target-capacity', 'capacity', []),
                ('application-backup-plan', 'plan', ['demo', 'quiesced', '90']),
                ('application-backup-cleanup-plan', 'cleanup-plan', ['demo', '14', '1']),
                ('application-backup-verify-plan', 'verify-plan', ['demo', job]),
                ('application-backup-verify', 'verify', ['demo', job, digest]),
                ('application-backup-export', 'export-stream', ['demo', job, digest, '123'])]:
            with self.subTest(action=action):
                def run(*values):
                    return subprocess.run(['bash', '-c', script, 'test', action, *values],
                        capture_output=True, text=True, env={'PROFILE_PYTHON': sys.executable})
                result = run(*args)
                self.assertEqual(0, result.returncode, result.stderr)
                argv = json.loads(result.stdout)
                self.assertEqual(['/usr/bin/python3', '-IB', '/usr/local/libexec/whaledeck-application-backup.py',
                                  verb, *args], argv[argv.index('/usr/bin/python3'):])
                for flag in ('--wait', '--pipe', '--quiet', '--collect', '--property=ProtectSystem=strict',
                             '--property=NoNewPrivileges=yes', '--property=RestrictAddressFamilies=AF_UNIX',
                             '--property=CapabilityBoundingSet=CAP_DAC_READ_SEARCH'):
                    self.assertIn(flag, argv)
                writes = [arg for arg in argv if arg.startswith('--property=ReadWritePaths=')]
                self.assertEqual(['--property=ReadWritePaths=/var/lib/whaledeck-application-backup']
                                 if verb == 'export-stream' else [], writes)
                invalid = run(*args, '--extra')
                self.assertEqual((2, ''), (invalid.returncode, invalid.stdout))

    def test_invalid_actions_parameters_and_argument_counts_do_not_read_registry_or_start_service(self):
        for arguments in [['../demo', 'a' * 32, 'live', 'b' * 64, '90'], ['demo', 'A' * 32, 'live', 'b' * 64, '90'],
                          ['demo', 'a' * 32, 'shell', 'b' * 64, '90'], ['demo', 'a' * 32, 'live', 'b' * 64, '100'],
                          ['demo', 'a' * 32, 'live', 'b' * 64, '90', 'extra']]:
            result = self.execute('application-backup-run', *arguments)
            self.assertEqual(2, result.returncode); self.assertFalse(self.marker.exists()); self.assertEqual('', result.stdout)

    def test_missing_duplicate_foreign_or_failed_reader_never_starts_service(self):
        for reply, code in [('', 0), ('FOREIGN\t/srv/unapproved\n', 0),
                            ('WHALEDECK_APPLICATION_BACKUP_ROOT\t/srv/one\nWHALEDECK_APPLICATION_BACKUP_ROOT\t/srv/two\n', 0),
                            ('WHALEDECK_APPLICATION_BACKUP_ROOT\t/srv/one\n', 2)]:
            result = self.execute('application-backup-run', 'demo', 'a' * 32, 'live', 'b' * 64, '90', reply=reply, code=code)
            self.assertEqual(2, result.returncode); self.assertEqual('', result.stdout)


if __name__ == '__main__': unittest.main()
