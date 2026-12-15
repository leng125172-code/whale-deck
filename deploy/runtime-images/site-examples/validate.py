#!/usr/bin/env python3
"""Exercise three locked linux/amd64 site images on a local Docker Engine with the containerd image store."""
import argparse
from contextlib import ExitStack
from http.client import HTTPConnection
import json
from pathlib import Path
import shutil
import socket
import subprocess
from tempfile import TemporaryDirectory
import time

from build import FILES, ROOT, TEMPLATES, inspect_image, verify

LABELS = {'node': 'Node / Vue', 'python': 'Python', 'dotnet': '.NET / C#'}
PORT = TEMPLATES['port']


def check(ok, description):
    if not ok:
        raise RuntimeError(description)


def docker(*args):
    return subprocess.check_output(['docker', *args], text=True, timeout=90).strip()


def create(stack, name, capacity=None, port=''):
    options = ['--pull=never', '--read-only', '--cap-drop=ALL', '--security-opt=no-new-privileges',
               '--tmpfs=/tmp:rw,nosuid,nodev,noexec,size=16m', '--log-driver=local', '--log-opt=max-size=1m',
               '--log-opt=max-file=2', '--pids-limit', str(TEMPLATES['pids']), '--cpus', str(TEMPLATES['cpu']),
               '--memory', str(TEMPLATES['memoryMiB']) + 'm', '-p', f'127.0.0.1:{port}:{PORT}']
    if capacity is not None:
        options += ['-e', f'BOX_CAPACITY={capacity}']
    container = docker('create', *options, TEMPLATES['images'][name]['manifest'])
    stack.callback(docker, 'rm', '-f', container)
    return container


def start_group(stack, capacity=None):
    # The panel binds a chosen port. An empty Docker host port is reassigned on restart.
    assigned = {}
    with ExitStack() as reservations:
        for name in FILES:
            listener = reservations.enter_context(socket.socket())
            listener.bind(('127.0.0.1', 0))
            assigned[name] = listener.getsockname()[1]
        instances = {name: create(stack, name, capacity, port) for name, port in assigned.items()}
    for name, instance in instances.items():
        docker('start', instance)
        check(ready(instance, name) == assigned[name], name + ' published port')
    return instances, assigned


def ready(container, name):
    for _ in range(120):
        info, = json.loads(docker('container', 'inspect', container))
        state = info['State']
        check(state['Running'], f"{name} stopped with exit code {state['ExitCode']}")
        if state['Health']['Status'] == 'healthy':
            break
        time.sleep(0.5)
    else:
        raise TimeoutError(name)
    limits = info['HostConfig']
    check(info['Image'] == TEMPLATES['images'][name]['manifest'] and info['Config']['User'] == '1000:1000'
          and limits['ReadonlyRootfs'] and limits['PidsLimit'] == TEMPLATES['pids']
          and limits['Memory'] == TEMPLATES['memoryMiB'] * 1024**2
          and limits['NanoCpus'] == TEMPLATES['cpu'] * 10**9, name + ' limits')
    binding, = info['NetworkSettings']['Ports'][f'{PORT}/tcp']
    check(binding['HostIp'] == '127.0.0.1', name + ' binding')
    return int(binding['HostPort'])


def request(port, path, status=200, method='GET'):
    client = HTTPConnection('127.0.0.1', port, timeout=5)
    try:
        client.request(method, path)
        reply = client.getresponse()
        check(reply.status == status, f'{path} returned {reply.status}, expected {status}')
        return reply.read()
    finally:
        client.close()


def cases(port, name, capacity):
    check(request(port, '/healthz') == b'ok', 'health')
    path = '/api/packing?pieces='
    for pieces in [1, capacity, 125, 999999]:
        full, partial = divmod(pieces, capacity)
        check(json.loads(request(port, path + str(pieces))) == {
            'runtime': LABELS[name], 'pieces': pieces, 'capacity': capacity,
            'boxes': full + bool(partial), 'lastBox': partial or capacity,
        }, name + ' calculation')
    for value in ['', '0', '-0', '-1', '01', '1.2', '1000000', '1&pieces=5']:
        check(json.loads(request(port, path + value, 400)) == {'error': 'invalid_quantity'}, name + ' validation')
    request(port, '/missing', 404)
    request(port, path + '1', 501 if name == 'python' else 405, 'POST')


def validate(directory, screenshots):
    with TemporaryDirectory(dir=directory) as temp:
        for name in FILES:
            archive = Path(temp) / (name + '.oci.tar')
            shutil.copyfile(directory / archive.name, archive)
            verify(name, archive)
        for name in FILES:
            docker('load', '-i', str(Path(temp) / (name + '.oci.tar')))
            digest = TEMPLATES['images'][name]['manifest']
            check(inspect_image(digest)['Id'] == digest, name + ' image identity')

    with ExitStack() as stack:
        instances, ports = start_group(stack)
        for name in FILES:
            cases(ports[name], name, 12)
            print(name, 'healthy, limits and HTTP PASS', flush=True)
        check(len(set(ports.values())) == len(FILES), 'ports')
        subprocess.run(['node', str(ROOT / 'browser.mjs'), json.dumps(ports), str(screenshots)],
                       check=True, timeout=100)
        conflict = create(stack, 'python', 20, ports['dotnet'])
        rejected = subprocess.run(['docker', 'start', conflict], capture_output=True, text=True, timeout=20)
        check(rejected.returncode != 0 and ('already allocated' in rejected.stderr
              or 'address already in use' in rejected.stderr), 'port conflict')
        cases(ports['dotnet'], 'dotnet', 12)
        for name in FILES:
            invalid = create(stack, name, 0)
            docker('start', invalid)
            check(docker('wait', invalid) == '2', name + ' invalid capacity')
        configured, overrides = start_group(stack, 25)
        check(len(set(ports.values()) | set(overrides.values())) == 2 * len(FILES), 'isolated loopback ports')
        for name in FILES:
            cases(overrides[name], name, 25)
            cases(ports[name], name, 12)
        print('port conflict, invalid configuration and independent settings PASS', flush=True)
        docker('restart', *instances.values(), *configured.values())
        for group, assigned, capacity in [(instances, ports, 12), (configured, overrides, 25)]:
            for name, instance in group.items():
                check(ready(instance, name) == assigned[name], name + ' restarted port')
                cases(assigned[name], name, capacity)
        print('three defaults and three overrides retained after restart PASS', flush=True)
        after = screenshots / 'capacity-25-after-restart'
        after.mkdir(mode=0o700)
        subprocess.run(['node', str(ROOT / 'browser.mjs'), json.dumps(overrides), str(after), '25'],
                       check=True, timeout=120)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('screenshots', type=Path)
    args = parser.parse_args()
    args.screenshots.mkdir(mode=0o700, parents=True, exist_ok=False)
    validate(args.directory, args.screenshots)
