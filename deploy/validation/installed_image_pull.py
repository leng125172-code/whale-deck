"""Verify a pull from the installed push fixture inside its disposable KVM guest."""
import json
from pathlib import Path
import runpy
import subprocess
import sys
import time

fixture = runpy.run_path(str(Path(__file__).with_name('installed_image_push.py')))
TARGET = 'wd-guest-fixture:verified'
MIRROR = 'http://127.0.0.1:5000'


def docker(*args):
    return subprocess.check_output(['/usr/bin/docker', *args], text=True, timeout=20).strip()


def mirrors():
    return [url.rstrip('/') for url in json.loads(docker('info', '--format', '{{json .RegistryConfig.Mirrors}}')) or []]


def prepare():
    fixture['require_guest']()
    config = Path('/etc/docker/daemon.json')
    if config.is_symlink() or config.parent.is_symlink() or mirrors():
        raise RuntimeError('Unexpected Docker configuration')
    original = json.loads(config.read_bytes()) if config.exists() else {}
    if 'registry-mirrors' in original or not isinstance(original, dict):
        raise RuntimeError('Expected a guest without registry mirrors')
    root = fixture['ROOT']
    root.joinpath('pull-prepared').touch(exist_ok=False)
    config.parent.mkdir(exist_ok=True)
    temp = config.with_name('wd-pull-qa.json')
    with temp.open('x') as stream:
        json.dump({**original, 'registry-mirrors': [MIRROR]}, stream)
    subprocess.run(['/usr/bin/dockerd', '--validate', '--config-file', temp], check=True,
                   stdout=subprocess.DEVNULL, timeout=20)
    temp.replace(config)
    subprocess.run(['systemctl', 'reload', 'docker.service'], check=True, timeout=30)
    for _ in range(60):
        if mirrors() == [MIRROR]:
            return
        time.sleep(0.5)
    raise RuntimeError('Docker did not load the guest registry mirror')


def probe():
    fixture['require_guest']()
    if mirrors() != [MIRROR]:
        raise RuntimeError('Missing loopback mirror')
    image = (fixture['ROOT'] / 'image-id').read_text()
    if fixture['local_image']() != image:
        raise RuntimeError('Changed source image')
    remote = fixture['verify_manifest'](fixture['fetch']('manifests/verified'))
    rows = docker('image', 'ls', '--no-trunc', '--format', '{{.ID}}', '--filter', 'reference=' + TARGET)
    if rows and (rows != image or docker('image', 'inspect', '--format', '{{.Id}}', TARGET) != image):
        raise RuntimeError('Unexpected pulled image')
    return dict(target=TARGET, sourceId=image, imageId=rows or None, remote=remote)


if __name__ == '__main__':
    if sys.argv[1:] == ['--prepare']:
        prepare()
    elif sys.argv[1:] == ['--probe']:
        print(json.dumps(probe()))
    else:
        raise SystemExit('Use --prepare or --probe')
