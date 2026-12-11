"""Actual Bash expansion with replaced CLI/systemd boundaries, not kernel QA."""
import json
import os
from pathlib import Path
import shlex
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class DevelopmentArchivePathsTests(unittest.TestCase):
    def setUp(self):
        self.text = (ROOT / 'deploy/host/whaledeck-privileged').read_text()
        self.loader = self.text.split('load_development_archive_paths() {', 1)[1].split('\n}\n', 1)[0]
        temporary = tempfile.TemporaryDirectory(); self.addCleanup(temporary.cleanup)
        self.marker = Path(temporary.name) / 'called'

    def execute(self, action, arguments, reply, code=0):
        cli = 'import os,sys;from pathlib import Path;Path(os.environ["MARKER"]).touch();print(os.environ["REPLY"],end="");sys.exit(int(os.environ["CODE"]))'
        loader = self.loader.replace('/usr/bin/python3 -B -I /usr/local/libexec/whaledeck-development-archive-transport.py --environment',
            '"$PYTHON" -c ' + shlex.quote(cli))
        block = self.text.split('  '+action+')\n', 1)[1].split('\n    ;;', 1)[0]
        block = block.replace('exec /usr/bin/systemd-run', 'exec "$PYTHON" -c ' + shlex.quote('import json,sys;print(json.dumps(sys.argv[1:]))'))
        script = 'set -Eeuo pipefail\naction=$1\nload_development_archive_paths() {' + loader + '\n}\n' + block
        return subprocess.run(['bash', '-c', script, 'profile', action, *arguments], capture_output=True, text=True, timeout=5,
            env={**os.environ, 'PYTHON': sys.executable, 'MARKER':str(self.marker), 'REPLY':reply, 'CODE':str(code),
                 'approved_development_archive_root':'/unapproved/inherited'})

    def test_registered_and_legacy_scope_retain_original_worker_limits(self):
        for root in ['/data/DevSpace', '/srv/portable/persistent/whaledeck/development-mount']:
            for action in ['development-archive-run', 'development-retirement-run']:
                result = self.execute(action, ['a'*32], 'WHALEDECK_DEVELOPMENT_ARCHIVE_ROOT\t'+root+'\n')
                self.assertEqual(0, result.returncode, result.stderr); argv = json.loads(result.stdout)
                mode = 'ReadOnlyPaths=' if action == 'development-retirement-run' else 'ReadWritePaths='
                self.assertIn('--property='+mode+root, argv)
                self.assertIn('--property=ReadWritePaths=/var/lib/whaledeck-development', argv)
                for option in ['NoNewPrivileges=yes','ProtectSystem=strict','PrivateNetwork=yes','PrivateDevices=yes',
                               'RuntimeMaxSec=7200','TimeoutStopSec=5','MemoryMax=512M','TasksMax=4','CPUQuota=100%']:
                    self.assertIn('--property='+option, argv)
                self.assertNotIn('/unapproved/inherited', result.stdout)

    def test_missing_duplicate_foreign_or_failed_profile_does_not_start_worker(self):
        for reply, code in [('',0), ('FOREIGN\t/srv/wrong\n',0), ('WHALEDECK_DEVELOPMENT_ARCHIVE_ROOT\t/srv/one\nWHALEDECK_DEVELOPMENT_ARCHIVE_ROOT\t/srv/two\n',0),
                            ('WHALEDECK_DEVELOPMENT_ARCHIVE_ROOT\t/srv/one\n',2)]:
            for action in ['development-archive-run','development-retirement-run']:
                result = self.execute(action, ['a'*32], reply, code)
                self.assertEqual(2,result.returncode); self.assertEqual('',result.stdout)

    def test_bad_task_identity_or_extra_argument_rejects_before_profile(self):
        for arguments in [[],['../bad'],['A'*32],['0'*32],['a'*32,'extra']]:
            for action in ['development-archive-run','development-retirement-run']:
                result = self.execute(action, arguments, 'WHALEDECK_DEVELOPMENT_ARCHIVE_ROOT\t/srv/one\n')
                self.assertEqual(2,result.returncode); self.assertFalse(self.marker.exists())


if __name__ == '__main__': unittest.main()
