"""Provision a single known build context inside the disposable installed VM."""
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import re
import subprocess
import sys
import tarfile


def archive():
    program = '/usr/bin/sleep'
    libraries = subprocess.check_output(['/usr/bin/ldd', program], text=True, timeout=10)
    paths = {word for word in libraries.split() if word.startswith('/')}
    if 'not found' in libraries or not paths:
        raise RuntimeError('Incomplete sleep runtime')
    data = io.BytesIO()
    with tarfile.open(fileobj=data, mode='w', format=tarfile.USTAR_FORMAT) as tar:
        def add(name, body, mode):
            entry = tarfile.TarInfo(name)
            entry.size = len(body)
            entry.mode = mode
            tar.addfile(entry, io.BytesIO(body))
        add('Dockerfile', b'FROM scratch\nCOPY rootfs /\nRUN ["/usr/bin/sleep", "91"]\n', 0o644)
        for name in [program, *sorted(paths)]:
            path = Path(name)
            if name != program and (not re.fullmatch(r'/(usr/)?lib(64)?/[a-zA-Z0-9_./+-]+', name)
                                    or '..' in path.parts or
                                    not any(path.resolve().is_relative_to(base) for base in ('/usr/lib', '/usr/lib64'))):
                raise RuntimeError('Unexpected sleep dependency')
            add('rootfs' + name, path.read_bytes(), 0o755)
    return data.getvalue()


def require_guest():
    if (os.geteuid() != 0 or
            Path('/sys/class/dmi/id/product_serial').read_text().strip() != 'wd-cancel-image-qa' or
            subprocess.check_output(['systemd-detect-virt', '--vm'], text=True).strip() not in ('kvm', 'qemu')):
        raise RuntimeError('Only the disposable image QA guest is allowed')


def install():
    require_guest()
    folder = Path('/etc/whaledeck/image-builds')
    config = Path('/etc/systemd/system/whaledeck-agent.service.d/qa-image-build.conf')
    if folder.exists() or config.exists() or config.parent.is_symlink() or folder.parent.is_symlink():
        raise RuntimeError('Unexpected existing build configuration')
    data = archive()
    digest = hashlib.sha256(data).hexdigest()
    folder.mkdir(mode=0o750)
    target = folder / 'cancelqa.tar'
    with target.open('xb') as output:
        output.write(data)
    for path, mode in [(folder, 0o750), (target, 0o640)]:
        shutil.chown(path, user='root', group='whaledeck')
        path.chmod(mode)
    config.parent.mkdir(mode=0o755, exist_ok=True)
    with config.open('x') as output:
        output.write('[Service]\nEnvironment="Agent__ImageBuilds__cancelqa=' + digest + '"\n')
    subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=60)
    subprocess.run(['systemctl', 'restart', 'whaledeck-agent.service'], check=True, timeout=120)
    print(json.dumps({'contextSha256': digest}))


def probe():
    require_guest()

    def present(*args):
        result = subprocess.run(['/usr/bin/pgrep', *args], stdout=subprocess.DEVNULL, timeout=5)
        if result.returncode not in (0, 1):
            result.check_returncode()
        return result.returncode == 0

    def output(*args):
        return subprocess.check_output(args, timeout=10, text=True).strip()

    pid = int(output('systemctl', 'show', '-p', 'MainPID', '--value', 'whaledeck-agent.service'))
    if pid <= 1:
        raise RuntimeError('Agent is down')
    temporary = Path(f'/proc/{pid}/root/tmp')
    folders = sum(item.name.startswith('wd-build-') for item in temporary.iterdir())
    digest = hashlib.sha256(Path('/etc/whaledeck/image-builds/cancelqa.tar').read_bytes()).hexdigest()
    print(json.dumps(dict(contextSha256=digest, agent=pid, folders=folders,
                          running=present('-f', '^/usr/bin/sleep 91$'),
                          buildx=present('-x', 'docker-buildx'),
                          tagged=bool(output('docker', 'image', 'ls', '-q', 'cancelqa:proof')))))


if __name__ == '__main__':
    if sys.argv[1:] == ['--install']:
        install()
    elif sys.argv[1:] == ['--probe']:
        probe()
    else:
        raise SystemExit('Use --install or --probe')
