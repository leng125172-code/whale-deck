"""Provision a single known build context inside the disposable installed VM."""
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile


def archive():
    data = io.BytesIO()
    with tarfile.open(fileobj=data, mode='w', format=tarfile.USTAR_FORMAT) as tar:
        for name, body in [('Dockerfile', b'FROM scratch\nCOPY payload /payload\n'),
                           ('payload', b'WhaleDeck installed image test\n')]:
            entry = tarfile.TarInfo(name)
            entry.size = len(body)
            tar.addfile(entry, io.BytesIO(body))
    return data.getvalue()


def install():
    if (os.geteuid() != 0 or
            Path('/sys/class/dmi/id/product_serial').read_text().strip() != 'wd-installed-image-qa' or
            subprocess.check_output(['systemd-detect-virt', '--vm'], text=True).strip() not in ('kvm', 'qemu')):
        raise RuntimeError('Only the disposable image QA guest is allowed')
    folder = Path('/etc/whaledeck/image-builds')
    config = Path('/etc/systemd/system/whaledeck-agent.service.d/qa-image-build.conf')
    if folder.exists() or config.exists() or config.parent.is_symlink() or folder.parent.is_symlink():
        raise RuntimeError('Unexpected existing build configuration')
    data = archive()
    digest = hashlib.sha256(data).hexdigest()
    folder.mkdir(mode=0o750)
    target = folder / 'installedqa.tar'
    with target.open('xb') as output:
        output.write(data)
    for path, mode in [(folder, 0o750), (target, 0o640)]:
        shutil.chown(path, user='root', group='whaledeck')
        path.chmod(mode)
    config.parent.mkdir(mode=0o755, exist_ok=True)
    with config.open('x') as output:
        output.write('[Service]\nEnvironment="Agent__ImageBuilds__installedqa=' + digest + '"\n')
    subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=60)
    subprocess.run(['systemctl', 'restart', 'whaledeck-agent.service'], check=True, timeout=120)
    print(json.dumps({'contextSha256': digest}))


if __name__ == '__main__':
    if sys.argv[1:] == ['--digest']:
        print(hashlib.sha256(archive()).hexdigest())
    elif sys.argv[1:] == ['--install']:
        install()
    else:
        raise SystemExit('Use --digest or --install')
