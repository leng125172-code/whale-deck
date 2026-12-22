"""Seed and inspect isolated images. Only the panel may request deletion."""
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tarfile


STATE = Path('/run/wd-cleanup-proof.json')


def docker(*args, data=None):
    return subprocess.check_output(['/usr/bin/docker', *args], input=data,
                                   timeout=45, env={'PATH': '/usr/bin:/bin'}).decode().strip()


def inventory():
    return set(docker('image', 'ls', '-aq', '--no-trunc').splitlines())


def fingerprint(values):
    return hashlib.sha256(json.dumps(sorted(values)).encode()).hexdigest()


def seed():
    if os.path.lexists(STATE):
        raise RuntimeError('Already prepared')
    before = inventory()
    ids = {}
    for name in ('candidate', 'marked', 'referenced'):
        stream = io.BytesIO()
        with tarfile.open(mode='w', fileobj=stream) as archive:
            content = os.urandom(32)
            member = tarfile.TarInfo('cleanup-proof-' + name)
            member.size = len(content)
            archive.addfile(member, io.BytesIO(content))
        args = ['--change', 'LABEL io.whaledeck.retain=true'] if name == 'marked' else []
        image = docker('image', 'import', *args, '-', data=stream.getvalue())
        if not re.fullmatch('sha256:[0-9a-f]{64}', image) or image in before or image in ids.values():
            raise RuntimeError('Expected distinct synthetic images')
        ids[name] = image
    docker('create', '--pull=never', '--network=none', '--name', 'wd-cleanup-proof',
           ids['referenced'], '/never-run')
    with STATE.open('x') as output:
        json.dump(dict(ids=ids, baseline=fingerprint(before)), output)


def probe():
    state = json.loads(STATE.read_text())
    ids = state['ids']
    current = inventory()
    if fingerprint(current.difference(ids.values())) != state['baseline']:
        raise RuntimeError('Unrelated image inventory changed')
    if docker('inspect', '--type=container', '--format', '{{.Image}} {{.State.Running}}',
              'wd-cleanup-proof') != ids['referenced'] + ' false':
        raise RuntimeError('Inactive container reference changed')
    if not {ids['referenced'], ids['marked']} <= current:
        raise RuntimeError('Protected fixture missing')
    print(json.dumps(dict(**ids, present=ids['candidate'] in current, baseline=state['baseline'])))


def main(args):
    if (os.geteuid() != 0 or
            Path('/sys/class/dmi/id/product_serial').read_text().strip() != 'wd-cleanup-image-qa' or
            subprocess.check_output(['systemd-detect-virt', '--vm'], text=True).strip() not in ('kvm', 'qemu')):
        raise RuntimeError('Only the disposable cleanup QA guest is allowed')
    if args == ['--install']:
        seed()
    elif args != ['--probe']:
        raise SystemExit('Use --install or --probe')
    probe()


if __name__ == '__main__':
    main(sys.argv[1:])
