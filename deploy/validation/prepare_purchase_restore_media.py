"""Build a read-only fixture for a disposable KVM clone with Whale Deck installed."""
import argparse
import ast
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import uuid

ROOT = Path(__file__).resolve().parents[2]
SEED = """#cloud-config
ssh_deletekeys: false
package_update: false
package_upgrade: false
bootcmd:
  - [systemctl, mask, systemd-networkd-wait-online.service]
  - [systemctl, disable, --now, whaledeck-vm-postboot-proof.service]
runcmd:
  - [mkdir, -p, /mnt/wd-restore]
  - [mount, -o, "ro,nosuid,nodev,noexec", /dev/disk/by-label/WD_RESTORE, /mnt/wd-restore]
  - [python3, -IB, /mnt/wd-restore/installed_purchase_restore.py]
  - [systemctl, poweroff]
"""


def payloads():
    test = (ROOT / 'tests/test_purchase_restore_native.py').read_text()
    probe, = [ast.literal_eval(node.value) for node in ast.parse(test).body
              if isinstance(node, ast.Assign) and isinstance(node.targets[0], ast.Name)
              and node.targets[0].id == 'PROBE']
    files = {'probe.py': probe.encode(),
             'restore_isolated.py': (ROOT / 'deploy/applications/restore_isolated.py').read_bytes(),
             'installed_purchase_restore.py': Path(__file__).with_name('installed_purchase_restore.py').read_bytes()}
    for name, raw in files.items():
        compile(raw, name, 'exec')
    sources = dict(probe=files['probe.py'], restore=files['restore_isolated.py'],
                   driver=files['installed_purchase_restore.py'],
                   backup=(ROOT / 'deploy/host/whaledeck-application-backup.py').read_bytes(),
                   wrapper=(ROOT / 'deploy/host/whaledeck-privileged').read_bytes())
    digests = {key: hashlib.sha256(raw).hexdigest() for key, raw in sources.items()}
    return {**files, 'digests.json': json.dumps(digests).encode()}


def prepare(output, *, upgrade_helper=False):
    if os.geteuid() == 0:
        raise SystemExit('Build the test media as an ordinary user.')
    files = payloads()
    if upgrade_helper:
        files['wrapper-candidate'] = (ROOT / 'deploy/host/whaledeck-privileged').read_bytes()
        files['backup-candidate.py'] = (ROOT / 'deploy/host/whaledeck-application-backup.py').read_bytes()
        compile(files['backup-candidate.py'], 'backup-candidate.py', 'exec')
    output.mkdir(mode=0o700)
    with tempfile.TemporaryDirectory(dir=output) as work:
        for name, label in [('seed', 'cidata'), ('media', 'WD_RESTORE')]:
            folder = Path(work) / name
            folder.mkdir(mode=0o700)
            if name == 'seed':
                (folder / 'meta-data').write_text(f'instance-id: wd-restore-{uuid.uuid4().hex}\nlocal-hostname: wd-restore\n')
                (folder / 'user-data').write_text(SEED)
            else:
                for filename, body in files.items():
                    (folder / filename).write_bytes(body)
            subprocess.run(['xorriso', '-as', 'mkisofs', '-quiet', '-V', label, '-J', '-r',
                            '-o', output / (name + '.iso'), folder], check=True, timeout=60)
    (output / 'digests.json').write_bytes(files['digests.json'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path, help='New directory for seed.iso and media.iso')
    parser.add_argument('--upgrade-helper', action='store_true',
                        help='Test a component update on a disposable 577206f0 clone only')
    args = parser.parse_args()
    os.umask(0o077)
    prepare(args.output, upgrade_helper=args.upgrade_helper)
