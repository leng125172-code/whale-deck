#!/usr/bin/env python3
"""Read-only initial-deployment proof and fixed cleanup inside a disposable VM."""
import argparse
from contextlib import closing
import http.client
import json
import os
from pathlib import Path
import re
import stat
import subprocess

SLUG = 'portable-host-proof'
PROJECT = 'whaledeck-app-' + SLUG
IMAGE = 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9'
SOURCE = 'f08384a05f74602e7f839630ab99282f07699cec'
MARKER = Path('/var/lib/whaledeck-qa-portable-ui.json')


def run(*arguments):
    result = subprocess.run(arguments, capture_output=True, text=True, timeout=90,
                            env={**os.environ, 'GIT_OPTIONAL_LOCKS': '0'})
    if result.returncode:
        raise ValueError('The fixed portable application QA command failed')
    return result.stdout.strip()


def directory():
    value = run('/usr/bin/python3', '-B', '-I', '/usr/local/libexec/whaledeck-managed-paths.py', 'environment')
    match = re.fullmatch(r'WHALEDECK_MANAGED_DATA_ROOT\t(/(?:[A-Za-z0-9._-]+/)+[A-Za-z0-9._-]+)', value)
    if match is None or any(part in ('.', '..') for part in match[1].split('/')):
        raise ValueError('The fixed managed directory reader refused the QA root')
    path = Path(match[1]) / 'apps' / SLUG
    if path.resolve(strict=False) != path:
        raise ValueError('The QA application directory is aliased')
    return path


def context():
    descriptor = os.open(MARKER, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(descriptor, 'rb') as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1
                or stat.S_IMODE(info.st_mode) != 0o600 or not 0 < info.st_size <= 4096):
            raise ValueError('The disposable QA context is missing or unsafe')
        value = json.loads(stream.read(4097))
    if (not isinstance(value, dict) or set(value) != {'source', 'slug', 'nonce'}
            or value.get('source') != SOURCE or value.get('slug') != SLUG
            or not isinstance(value.get('nonce'), str) or not re.fullmatch(r'[a-f0-9]{12}', value['nonce'])):
        raise ValueError('The disposable QA context differs')
    if run('/usr/bin/git', '-C', '/data/GitRepos/whale-deck', 'rev-parse', 'HEAD') != SOURCE:
        raise ValueError('The disposable installed product differs')


def setup():
    if run('/usr/bin/git', '-C', '/data/GitRepos/whale-deck', 'rev-parse', 'HEAD') != SOURCE:
        raise ValueError('The disposable installed product differs')
    nonce = json.loads(Path('/mnt/wd-tavern-proof/accounts.json').read_text())['nonce']
    if not re.fullmatch(r'[a-f0-9]{12}', nonce) or directory().exists() or MARKER.exists():
        raise ValueError('Initial UI proof requires a fresh private context and application directory')
    if run('/usr/bin/docker', 'ps', '--all', '--filter', 'label=com.docker.compose.project=' + PROJECT, '--quiet'):
        raise ValueError('The fixed project already exists')
    descriptor = os.open(MARKER, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(descriptor, 'w') as stream:
        json.dump({'source': SOURCE, 'slug': SLUG, 'nonce': nonce}, stream)
        stream.flush(); os.fsync(stream.fileno())
    return {'qaContextPrepared': True, 'applicationCreated': False}


def inspect():
    path = directory()
    value = json.loads(run('/usr/bin/docker', 'inspect', PROJECT))[0]
    if (value['Image'] != IMAGE or value['Config']['Labels'].get('com.docker.compose.project') != PROJECT
            or value['Config']['Labels'].get('com.docker.compose.service') != 'app'
            or value['HostConfig']['PortBindings'] != {'18766/tcp': [{'HostIp': '127.0.0.1', 'HostPort': '18766'}]}
            or value['HostConfig']['CapDrop'] != ['ALL']
            or 'no-new-privileges:true' not in value['HostConfig']['SecurityOpt']):
        raise ValueError('The actual UI-created application differs from its approved identity')
    if not value['State']['Running']:
        raise ValueError('The UI-created application is not running')
    with closing(http.client.HTTPConnection('127.0.0.1', 18766, timeout=10)) as connection:
        connection.request('GET', '/healthz')
        response = connection.getresponse()
        if response.status != 200 or json.loads(response.read()) != {'status': 'ok'}:
            raise ValueError('The UI-created application did not serve its real health endpoint')
    return {'containerId': value['Id'], 'imageId': value['Image'], 'workingDirectory': str(path),
            'project': PROJECT, 'service': 'app', 'running': True, 'actualHttpHealthPassed': True,
            'initialDeploymentOnly': True, 'persistentDataMountProven': False}


def cleanup():
    path = directory()
    members = run('/usr/bin/docker', 'ps', '--all', '--filter', 'label=com.docker.compose.project=' + PROJECT, '--quiet')
    if members:
        # Only the fixed project installed by this QA. No unrelated application,
        # core service, volume, directory or image is selected by the caller.
        run('/usr/bin/docker', 'compose', '--project-name', PROJECT, '--project-directory', str(path),
            '--file', str(path / 'compose.yml'), '--env-file', str(path / '.env'), 'down')
    if run('/usr/bin/docker', 'ps', '--all', '--filter', 'label=com.docker.compose.project=' + PROJECT, '--quiet'):
        raise ValueError('The isolated UI deployment remained after cleanup')
    return {'privateProjectRemoved': True, 'configurationRetained': path.is_dir(), 'productionDataRead': False}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('setup', 'inspect', 'cleanup'))
    args = parser.parse_args()
    if os.geteuid() != 0 or subprocess.run(['systemd-detect-virt', '--vm'], capture_output=True).returncode:
        raise SystemExit('This fixed fixture is restricted to root inside a disposable QA VM.')
    os.umask(0o077)
    if args.action == 'setup': result = setup()
    else:
        context()
        result = inspect() if args.action == 'inspect' else cleanup()
    print(json.dumps(result, separators=(',', ':')))


if __name__ == '__main__':
    try:
        main()
    except ValueError:
        raise SystemExit('The fixed portable application QA operation was refused.') from None
