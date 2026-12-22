"""Provision and inspect a disposable, loopback-only registry in an installed QA guest."""
from hashlib import sha256
from http.client import HTTPConnection
import io
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import sys
import tarfile
import time

ROOT = Path('/var/lib/wd-image-push-qa')
REGISTRY_DEB = '7668b4f4c0858691b45992cac2eaf95d62584c151e225a035ee11b7f05b49706'
HOST = '127.0.0.1'
REPO = 'library/wd-guest-fixture'
TARGET = HOST + ':5000/' + REPO + ':verified'
CONTENT = b'Whale Deck installed push QA\n'
ACCEPT = 'application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json'


def require_guest():
    if (os.geteuid() != 0 or
            Path('/sys/class/dmi/id/product_serial').read_text().strip() != 'wd-push-image-qa' or
            subprocess.check_output(['systemd-detect-virt', '--vm'], text=True).strip() not in ('kvm', 'qemu')):
        raise RuntimeError('Requires the disposable image push guest')


def archive():
    data = io.BytesIO()
    with tarfile.open(fileobj=data, mode='w', format=tarfile.USTAR_FORMAT) as tar:
        entry = tarfile.TarInfo('proof.txt')
        entry.size = len(CONTENT)
        tar.addfile(entry, io.BytesIO(CONTENT))
    return data.getvalue()


def fetch(path):
    conn = HTTPConnection(HOST, 5000, timeout=8)
    try:
        conn.request('GET', '/v2/' + REPO + '/' + path, headers={'Accept': ACCEPT})
        response = conn.getresponse()
        data = response.read(1048577)
        if len(data) > 1048576:
            raise RuntimeError('Unexpected registry response size')
        if response.status == 404 and path == 'manifests/verified':
            if not any(e.get('code') in ('NAME_UNKNOWN', 'MANIFEST_UNKNOWN') for e in json.loads(data)['errors']):
                raise RuntimeError('Unrecognized missing manifest')
            return None
        if response.status != 200:
            raise RuntimeError('Registry read failed')
        return data
    finally:
        conn.close()


def verify_manifest(data):
    manifest = json.loads(data)
    if manifest.get('schemaVersion') != 2 or len(manifest['layers']) != 1:
        raise RuntimeError('Expected one layer')
    layer = manifest['layers'][0]
    digest = layer['digest']
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', digest):
        raise RuntimeError('Invalid layer digest')
    body = fetch('blobs/' + digest)
    if len(body) != layer['size'] or digest != 'sha256:' + sha256(body).hexdigest():
        raise RuntimeError('Layer mismatch')
    with tarfile.open(fileobj=io.BytesIO(body), mode='r:*') as tar:
        file = tar.next()
        if (not file or file.name != 'proof.txt' or not file.isfile() or file.size != len(CONTENT)
                or tar.extractfile(file).read() != CONTENT or tar.next() is not None):
            raise RuntimeError('Unexpected image content')
    return {'digest': 'sha256:' + sha256(data).hexdigest(), 'layerDigest': digest,
            'fileSha256': sha256(CONTENT).hexdigest()}


def local_image():
    result = subprocess.check_output(['/usr/bin/docker', 'image', 'inspect', '--format', '{{.Id}}', TARGET],
                                     timeout=10, text=True).strip()
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', result):
        raise RuntimeError('Invalid local image ID')
    return result


def install():
    require_guest()
    package = Path(__file__).with_name('registry.deb')
    if package.is_symlink() or sha256(package.read_bytes()).hexdigest() != REGISTRY_DEB:
        raise RuntimeError('Unexpected registry package')
    config = Path('/etc/systemd/system/whaledeck-agent.service.d/qa-image-push.conf')
    if config.parent.is_symlink() or config.exists() or config.is_symlink():
        raise RuntimeError('Unexpected Agent configuration')
    with socket.socket() as sock:
        sock.bind((HOST, 5000))
    if subprocess.check_output(['/usr/bin/docker', 'image', 'ls', '-q', '--filter', 'reference=' + TARGET],
                               timeout=15).strip():
        raise RuntimeError('QA image already exists')
    ROOT.mkdir(mode=0o700)
    subprocess.run(['dpkg-deb', '-x', package, ROOT], check=True, timeout=30)
    (ROOT / 'registry.yml').write_text(
        'version: 0.1\nstorage:\n  filesystem:\n    rootdirectory: /var/lib/wd-image-push-qa/data\n'
        'http:\n  addr: 127.0.0.1:5000\n')
    subprocess.run(['systemd-run', '--unit=wd-push-qa', '--property=NoNewPrivileges=true',
                    '--property=RuntimeMaxSec=1800', str(ROOT / 'usr/bin/docker-registry'), 'serve',
                    str(ROOT / 'registry.yml')], check=True, timeout=20)
    for _ in range(50):
        try:
            if fetch('manifests/verified') is not None:
                raise RuntimeError('QA repository not empty')
            break
        except ConnectionRefusedError:
            time.sleep(0.2)
    else:
        raise RuntimeError('QA registry did not start')
    subprocess.run(['/usr/bin/docker', 'image', 'import', '-', TARGET], input=archive(),
                   stdout=subprocess.DEVNULL, check=True, timeout=60)
    (ROOT / 'image-id').write_text(local_image())
    config.parent.mkdir(mode=0o755, exist_ok=True)
    with config.open('x') as output:
        output.write('[Service]\nEnvironment="Agent__ImagePush__0__Repository=' + HOST + ':5000/' + REPO + '"\n')
    subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=60)
    subprocess.run(['systemctl', 'restart', 'whaledeck-agent.service'], check=True, timeout=120)


def probe():
    require_guest()
    image = local_image()
    if image != (ROOT / 'image-id').read_text():
        raise RuntimeError('Local tag changed')
    data = fetch('manifests/verified')
    print(json.dumps({'target': TARGET, 'imageId': image, 'remote': verify_manifest(data) if data is not None else None}))


if __name__ == '__main__':
    if sys.argv[1:] == ['--install']:
        install()
    elif sys.argv[1:] == ['--probe']:
        probe()
    else:
        raise SystemExit('Use --install or --probe')
