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


def prepare_change():
    # Retain the short local tag as a baseline, change only the loopback registry's copy.
    original = probe()
    if original['imageId'] is None:
        raise RuntimeError('Pull the original tag first')
    root = fixture['ROOT']
    (root / 'digest-change').touch(exist_ok=False)
    alias = fixture['TARGET']
    subprocess.run(['/usr/bin/docker', 'image', 'import', '--change', 'LABEL wd.qa.version=second', '-', alias],
                   input=fixture['archive'](), stdout=subprocess.DEVNULL, check=True, timeout=60)
    updated = fixture['local_image']()
    if updated == original['sourceId']:
        raise RuntimeError('Updated image has the original ID')
    docker('push', alias)
    remote = fixture['verify_manifest'](fixture['fetch']('manifests/verified'))
    if remote['digest'] == original['remote']['digest']:
        raise RuntimeError('Remote manifest did not change')
    docker('image', 'rm', alias)
    (root / 'updated-id').write_text(updated)
    state = digest_probe()
    if state['imageId'] is not None or state['remote'] != remote:
        raise RuntimeError('New image must be absent before pulling')
    return state


def digest_probe():
    fixture['require_guest']()
    if mirrors() != [MIRROR]:
        raise RuntimeError('Missing loopback mirror')
    root = fixture['ROOT']
    original = (root / 'image-id').read_text()
    updated = (root / 'updated-id').read_text()
    if docker('image', 'inspect', '--format', '{{.Id}}', TARGET) != original:
        raise RuntimeError('Original tag changed')
    remote = fixture['verify_manifest'](fixture['fetch']('manifests/verified'))
    pinned = TARGET.split(':')[0] + '@' + remote['digest']
    present = updated in docker('image', 'ls', '--all', '--no-trunc', '--quiet').splitlines()
    if present and docker('image', 'inspect', '--format', '{{.Id}}', pinned) != updated:
        raise RuntimeError('Pulled digest does not match the new image')
    return dict(target=pinned, sourceId=updated, originalId=original, imageId=updated if present else None, remote=remote)


if __name__ == '__main__':
    if sys.argv[1:] == ['--prepare']:
        prepare()
    elif sys.argv[1:] == ['--probe']:
        print(json.dumps(probe()))
    elif sys.argv[1:] == ['--prepare-change']:
        print(json.dumps(prepare_change()))
    elif sys.argv[1:] == ['--digest-probe']:
        print(json.dumps(digest_probe()))
    else:
        raise SystemExit('Use --prepare, --probe, --prepare-change or --digest-probe')
