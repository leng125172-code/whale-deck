"""Run the downloaded purchase check on a disposable, disconnected installation clone."""
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import subprocess
import tempfile


def verify_in_vm(bundle, job, checksum, identity, expected):
    if (os.geteuid() == 0 or not re.fullmatch('[a-f0-9]{32}', job)
            or not all(re.fullmatch('[a-f0-9]{64}', x) for x in (checksum, expected))
            or not re.fullmatch('[1-9][0-9]{0,14}', identity)
            or bundle.name != job + '.tar' or not bundle.is_absolute()
            or bundle.resolve(strict=True) != bundle or not bundle.is_file()
            or not 0 < bundle.stat().st_size <= 128 * 1024**2):
        raise ValueError('Invalid purchase QA download')
    base = Path(os.environ['WHALEDECK_QA_INSTALLED_DISK']).resolve(strict=True)
    if not base.is_file() or base.suffix != '.qcow2' or ',' in str(base):
        raise ValueError('Expected a stopped QA installation disk')
    qemu = Path(os.environ.get('WHALEDECK_QA_QEMU_PREFIX', '/usr')).resolve(strict=True)
    env = dict(os.environ, LD_LIBRARY_PATH=str(qemu / 'lib/x86_64-linux-gnu'))
    before = base.stat()
    with tempfile.TemporaryDirectory(prefix='restore-', dir=bundle.parent) as path:
        work = Path(path)
        media = work / 'seed'
        media.mkdir()
        nonce = secrets.token_hex(16)
        (media / 'meta-data').write_text(f'instance-id: restore-{nonce}\nlocal-hostname: wd-restore-qa\n')
        (media / 'network-config').write_text('version: 2\nethernets: {}\n')
        (media / 'user-data').write_text("""#cloud-config
ssh_deletekeys: false
package_update: false
package_upgrade: false
bootcmd:
  - [systemctl, mask, systemd-networkd-wait-online.service]
  - [systemctl, disable, --now, whaledeck-vm-postboot-proof.service]
runcmd:
  - [bash, -ec, 'mkdir -p /mnt/check; mount -o ro /dev/disk/by-label/cidata /mnt/check; bash /mnt/check/run.sh']
power_state:
  mode: poweroff
  delay: now
  timeout: 60
""")
        deploy = Path(__file__).resolve().parents[1]
        for name in ('validation/verify_downloaded_purchase.py', 'applications/restore_isolated.py'):
            target = media / name
            target.parent.mkdir()
            shutil.copyfile(deploy / name, target)
        shutil.copyfile(bundle, media / bundle.name)
        (media / 'run.sh').write_text(f"""set -eu
cd /mnt/check
test "$(hostname)" = wd-restore-qa
systemctl start docker
install -d -m 700 -o ubuntu -g ubuntu /tmp/qa-{nonce}
install -m 600 -o ubuntu -g ubuntu {job}.tar /tmp/qa-{nonce}/
result=$(setpriv --reuid=ubuntu --regid=ubuntu --groups=docker --no-new-privs \
  python3 -IB validation/verify_downloaded_purchase.py /tmp/qa-{nonce}/{job}.tar {job} {checksum} {identity} {expected})
printf 'RESTORED_{nonce}=%s\\n' "$result" >/dev/ttyS0
""")

        def run(args, timeout):
            subprocess.run(args, cwd=work, env=env, stdin=subprocess.DEVNULL,
                           stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=timeout, check=True)

        run(['xorriso', '-as', 'mkisofs', '-quiet', '-V', 'cidata', '-J', '-r', '-o', 'seed.iso', 'seed'], 45)
        run([qemu / 'bin/qemu-img', 'create', '-q', '-f', 'qcow2', '-F', 'qcow2', '-b', base, 'root.qcow2'], 15)
        run([qemu / 'bin/qemu-system-x86_64', '-accel', 'kvm', '-cpu', 'host', '-smp', '8', '-m', '16384',
             '-L', qemu / 'share/qemu', '-bios', qemu / 'share/seabios/bios-256k.bin',
             '-net', 'none', '-display', 'none', '-vga', 'none', '-monitor', 'none', '-no-reboot',
             '-serial', 'file:serial.log', '-drive', 'if=virtio,file=root.qcow2,format=qcow2',
             '-drive', 'if=virtio,file=seed.iso,format=raw,readonly=on'], 480)
        after = base.stat()
        if (before.st_ino, before.st_size, before.st_mtime_ns) != (after.st_ino, after.st_size, after.st_mtime_ns):
            raise RuntimeError('QA installation disk changed')
        log = (work / 'serial.log').read_bytes()
        results = re.findall(rb'RESTORED_' + nonce.encode() + rb'=(\{[^\r\n]+\})', log)
        if len(results) != 1 or b'reboot: Power down' not in log:
            raise RuntimeError('No unique purchase receipt and clean VM poweroff')
        return json.loads(results[0])
