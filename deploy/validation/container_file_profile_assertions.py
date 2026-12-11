"""Inspect real Bash argument expansion without invoking privileged services.

Only the registry loader and systemd-run boundary are replaced with fixtures.
The selected dispatch block (argument checks, loader call and properties) runs.
"""
import json
import os
import shlex
import subprocess
import sys
from itertools import product


def assert_managed_write_paths(case, block, state, *, backup=True):
    case.assertIn('    load_managed_paths\n', block)
    if backup: case.assertIn('    load_file_backup_paths\n', block)
    for root, backup_root in product(['/data/WhaleDeck', '/srv/wd-native/data'],
                                     ['/data/DockerData/whaledeck/file-backups', '/srv/wd-native/persistent/whaledeck/file-backups']):
        script = ("set -Eeuo pipefail\n"
                  "load_managed_paths() { approved_data_root=$PROFILE_ROOT; readonly approved_data_root; }\n"
                  "load_file_backup_paths() { approved_file_backup_root=$PROFILE_BACKUP_ROOT; readonly approved_file_backup_root; }\n"
                  + block.replace('exec /usr/bin/systemd-run',
                                  'exec "$PROFILE_PYTHON" -c ' + shlex.quote('import json,sys; print(json.dumps(sys.argv[1:]))'))
                  + '\n')
        result = subprocess.run(['bash', '-c', script, 'profile', 'ignored', 'apply', 'a' * 32],
                                env={**os.environ, 'PROFILE_ROOT': root, 'PROFILE_BACKUP_ROOT': backup_root, 'PROFILE_PYTHON': sys.executable},
                                capture_output=True, text=True, timeout=5)
        case.assertEqual(0, result.returncode, result.stderr)
        argv = json.loads(result.stdout)
        values = [arg.removeprefix('--property=ReadWritePaths=') for arg in argv
                  if arg.startswith('--property=ReadWritePaths=')]
        case.assertEqual(1, len(values))
        expected = [state, root + '/apps']
        if backup: expected.append(backup_root)
        case.assertEqual(expected, values[0].split())
        case.assertIn('--property=ProtectSystem=strict', argv)
        case.assertNotIn('/data/WhaleDeck/apps', values[0].split() if root != '/data/WhaleDeck' else [])
