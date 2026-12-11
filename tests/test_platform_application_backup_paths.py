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
        self.loader = text.split('load_application_backup_paths() {', 1)[1].split('\n}\n', 1)[0]
        self.block = text.split('  application-backup-run|application-backup-cleanup-run)\n', 1)[1].split('\n    ;;', 1)[0]
        self.temporary = tempfile.TemporaryDirectory(prefix='wd-app-profile-'); self.addCleanup(self.temporary.cleanup)
        self.marker = Path(self.temporary.name) / 'reader-called'

    def execute(self, action, *arguments, root='/srv/native/persistent/whaledeck/application-backups', reply=None, code=0):
        cli = ('import os,sys; from pathlib import Path; Path(os.environ["PROFILE_MARKER"]).touch(); '
               'print(os.environ["PROFILE_REPLY"],end=""); sys.exit(int(os.environ["PROFILE_CODE"]))')
        loader = self.loader.replace('/usr/bin/python3 -B -I /usr/local/libexec/whaledeck-application-backup.py --environment',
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
