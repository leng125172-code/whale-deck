#!/usr/bin/env python3
"""Fixed initial-deployment and synthetic persistence proof in a disposable VM."""
import argparse
from contextlib import closing
import hashlib
import http.client
import io
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import time
import zipfile
import xml.etree.ElementTree as ET

SLUG = 'portable-host-proof'
PROJECT = 'whaledeck-app-' + SLUG
IMAGE = 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9'
SOURCE = '5adad042de967aba9a7135749671092cf563a98b'
MARKER = Path('/var/lib/whaledeck-qa-portable-ui.json')
WRITE_MARKER = Path('/var/lib/whaledeck-qa-portable-ui-write-attempted.json')
BUSINESS_MARKER = Path('/var/lib/whaledeck-qa-portable-ui-business.json')
VOLUME = PROJECT + '-data'
FAILED_ENTRYPOINT = ['/whaledeck-qa-missing-entrypoint']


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


def private_json(path):
    descriptor = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(descriptor, 'rb') as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1
                or stat.S_IMODE(info.st_mode) != 0o600 or not 0 < info.st_size <= 4096):
            raise ValueError('The disposable QA context is missing or unsafe')
        return json.loads(stream.read(4097))


def context():
    value = private_json(MARKER)
    if (not isinstance(value, dict) or set(value) != {'source', 'slug', 'nonce'}
            or value.get('source') != SOURCE or value.get('slug') != SLUG
            or not isinstance(value.get('nonce'), str) or not re.fullmatch(r'[a-f0-9]{12}', value['nonce'])):
        raise ValueError('The disposable QA context differs')
    if run('/usr/bin/git', '-C', '/data/GitRepos/whale-deck', 'rev-parse', 'HEAD') != SOURCE:
        raise ValueError('The disposable installed product differs')
    return value


def setup():
    if run('/usr/bin/git', '-C', '/data/GitRepos/whale-deck', 'rev-parse', 'HEAD') != SOURCE:
        raise ValueError('The disposable installed product differs')
    nonce = json.loads(Path('/mnt/wd-tavern-proof/accounts.json').read_text())['nonce']
    if (not re.fullmatch(r'[a-f0-9]{12}', nonce) or directory().exists()
            or any(os.path.lexists(p) for p in [MARKER, WRITE_MARKER, BUSINESS_MARKER])):
        raise ValueError('Initial UI proof requires a fresh private context and application directory')
    if run('/usr/bin/docker', 'ps', '--all', '--filter', 'label=com.docker.compose.project=' + PROJECT, '--quiet'):
        raise ValueError('The fixed project already exists')
    if VOLUME in run('/usr/bin/docker', 'volume', 'ls', '--format', '{{.Name}}').splitlines():
        raise ValueError('The fixed persistent QA volume already exists')
    descriptor = os.open(MARKER, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(descriptor, 'w') as stream:
        json.dump({'source': SOURCE, 'slug': SLUG, 'nonce': nonce}, stream)
        stream.flush(); os.fsync(stream.fileno())
    return {'qaContextPrepared': True, 'applicationCreated': False}


def inspect():
    path = directory()
    value = json.loads(run('/usr/bin/docker', 'inspect', PROJECT))[0]
    if (value['Image'] != IMAGE or value['Config']['Labels'].get('com.docker.compose.project') != PROJECT
            or value['Config']['User'] != '1000:1000'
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
            'initialDeploymentOnly': True, 'persistentDataMountProven': False,
            'bootId': boot_id()}


def boot_id():
    value = Path('/proc/sys/kernel/random/boot_id').read_text().strip()
    if not re.fullmatch(r'[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}', value):
        raise ValueError('The disposable guest boot identity differs')
    return value


def canonical(value):
    return json.dumps(value, ensure_ascii=True, separators=(',', ':'), sort_keys=True).encode()


def request(path, payload=None, expected=200):
    with closing(http.client.HTTPConnection('127.0.0.1', 18766, timeout=15)) as connection:
        connection.request('POST' if payload is not None else 'GET', path,
                           canonical(payload) if payload is not None else None,
                           {'Content-Type': 'application/json', 'Origin': 'http://127.0.0.1:18766'})
        response = connection.getresponse()
        raw = response.read(8 * 1024 * 1024 + 1)
        if response.status != expected or len(raw) > 8 * 1024 * 1024:
            raise ValueError('The fixed synthetic business request failed')
        return raw


def persistent():
    actual = inspect()
    value = json.loads(run('/usr/bin/docker', 'inspect', PROJECT))[0]
    mounts = value['Mounts']
    if (value['Id'] != actual['containerId'] or len(mounts) != 1
            or mounts[0]['Type'] != 'volume' or mounts[0]['Name'] != VOLUME
            or mounts[0]['Destination'] != '/var/lib/purchase-list-generator' or not mounts[0]['RW']):
        raise ValueError('The fixed persistent QA mount differs')
    volume = json.loads(run('/usr/bin/docker', 'volume', 'inspect', VOLUME))[0]
    if (volume['Driver'] != 'local' or volume.get('Options')
            or (volume.get('Labels') or {}).get('com.docker.compose.project') != PROJECT):
        raise ValueError('The fixed persistent QA volume differs')
    return {**actual, 'initialDeploymentOnly': False, 'persistentDataMountProven': True, 'volume': VOLUME}


def write_private(path, value):
    descriptor = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(descriptor, 'w') as stream:
        json.dump(value, stream)
        stream.flush(); os.fsync(stream.fileno())


def write():
    persistent()
    value = context()
    if os.path.lexists(BUSINESS_MARKER):
        raise ValueError('The synthetic write must not be repeated')
    # Reserve before the POST. A lost response never causes a duplicate business write.
    write_private(WRITE_MARKER, {'nonce': value['nonce'], 'writeAttempted': True})
    overview = json.loads(request('/api/overview'))
    version = next(row['versionId'] for row in overview['templates'] if row['count'] > 0)
    title = 'WhaleDeck新主机QA-' + value['nonce']
    saved = json.loads(request('/api/lists', {'versionId': version, 'meta': {'title': title},
                         'selections': {'0': {'qty': 4}}, 'special': []}, expected=201))
    if (type(saved.get('id')) is not int or saved['id'] <= 0
            or type(saved.get('revision')) is not int or saved['revision'] <= 0):
        raise ValueError('The synthetic list identity differs')
    record = json.loads(request('/api/lists/' + str(saved['id'])))
    if record['meta']['title'] != title or record['items'][0]['qty'] != 4:
        raise ValueError('The synthetic list was not persisted')
    result = {'nonce': value['nonce'], 'listId': saved['id'], 'revision': saved['revision'],
              'title': title, 'listPayloadSha256': hashlib.sha256(canonical(record)).hexdigest()}
    write_private(BUSINESS_MARKER, result)
    return {'listCreated': True, 'listId': result['listId'], 'listPayloadSha256': result['listPayloadSha256']}


def business_state():
    state = private_json(BUSINESS_MARKER)
    value = context()
    if (not isinstance(state, dict) or set(state) != {'nonce', 'listId', 'revision', 'title', 'listPayloadSha256'}
            or state['nonce'] != value['nonce'] or type(state['listId']) is not int or state['listId'] <= 0
            or type(state['revision']) is not int or state['revision'] <= 0
            or state['title'] != 'WhaleDeck新主机QA-' + value['nonce']
            or not isinstance(state['listPayloadSha256'], str)
            or not re.fullmatch(r'[a-f0-9]{64}', state['listPayloadSha256'])):
        raise ValueError('The synthetic business context differs')
    return state


def business():
    actual = persistent()
    state = business_state()
    record = json.loads(request('/api/lists/' + str(state['listId'])))
    if (hashlib.sha256(canonical(record)).hexdigest() != state['listPayloadSha256']
            or record['meta']['title'] != state['title'] or record['revision'] != state['revision']):
        raise ValueError('The synthetic list changed across container recreation')
    raw = request('/api/lists/' + str(state['listId']) + '/xlsx')
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        if (len(archive.infolist()) > 128 or sum(item.file_size for item in archive.infolist()) > 16 * 1024 * 1024
                or 'xl/workbook.xml' not in archive.namelist() or archive.testzip() is not None):
            raise ValueError('The synthetic XLSX is invalid')
        texts = [node.text for name in archive.namelist() if name.startswith('xl/') and name.endswith('.xml')
                 for node in ET.fromstring(archive.read(name)).iter() if node.tag.endswith('}t')]
    if state['title'] not in texts:
        raise ValueError('The synthetic XLSX omitted the saved title')
    return {**actual, 'listId': state['listId'], 'listPayloadSha256': state['listPayloadSha256'],
            'xlsxContainsSavedTitle': True, 'productionDataRead': False}


def retained_sqlite_probe(root='/qa-data'):
    # The Root CLI always uses the fixed mount. Tests supply a private temporary
    # directory to exercise the actual SQLite/WAL protocol without Docker.
    return f'''import sqlite3,json,pathlib,os,stat,hashlib,sys
from contextlib import closing
root=pathlib.Path({root!r});database=root/'purchase.sqlite3';wal=root/'purchase.sqlite3-wal';journal=root/'purchase.sqlite3-journal'
if os.path.lexists(wal):
 raise ValueError('The stopped synthetic database still has a WAL; immutable inspection was refused')
if os.path.lexists(journal):
 raise ValueError('The stopped synthetic database has a rollback journal; immutable inspection was refused')
before=database.lstat()
if not stat.S_ISREG(before.st_mode) or before.st_nlink!=1 or not 0<before.st_size<=32*1024*1024:
 raise ValueError('The stopped synthetic database file is unavailable or unsafe')
def digest():
 with database.open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
original=digest()
# A checkpointed database can retain its WAL header after the sidecars vanish.
# immutable avoids creating coordination files; the WAL absence guard above is
# required, since immutable would otherwise ignore uncheckpointed transactions.
with closing(sqlite3.connect(database.as_uri()+'?mode=ro&immutable=1',uri=True)) as db:
 result={{'integrity':db.execute('PRAGMA integrity_check').fetchall(),
          'foreignKeys':db.execute('PRAGMA foreign_key_check').fetchall(),
          'list':db.execute('SELECT title,revision FROM lists WHERE id=?',(int(sys.argv[1]),)).fetchone()}}
after=database.lstat()
if ((before.st_dev,before.st_ino,before.st_size,before.st_mtime_ns)!=(after.st_dev,after.st_ino,after.st_size,after.st_mtime_ns)
    or original!=digest() or os.path.lexists(wal) or os.path.lexists(journal)):
 raise ValueError('The stopped synthetic database changed during inspection')
result['originalDataFileUnchanged']=True
print(json.dumps(result))
'''


def retained_data():
    state = business_state()
    volume = json.loads(run('/usr/bin/docker', 'volume', 'inspect', VOLUME))[0]
    if (volume['Driver'] != 'local' or volume.get('Options')
            or (volume.get('Labels') or {}).get('com.docker.compose.project') != PROJECT):
        raise ValueError('The retained synthetic volume differs')
    result = json.loads(run('/usr/bin/docker', 'run', '--rm', '--pull', 'never', '--network', 'none',
        '--read-only', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true',
        '--memory', '128m', '--pids-limit', '32', '--user', '1000:1000',
        '--mount', 'type=volume,source=' + VOLUME + ',target=/qa-data,readonly',
        '--entrypoint', 'python', IMAGE, '-c', retained_sqlite_probe(), str(state['listId'])))
    if result != {'integrity': [['ok']], 'foreignKeys': [], 'list': [state['title'], state['revision']],
                  'originalDataFileUnchanged': True}:
        raise ValueError('The retained synthetic SQLite data differs')
    return True


def failure():
    path = directory()
    for attempt in range(10):
        value = json.loads(run('/usr/bin/docker', 'inspect', PROJECT))[0]
        if (value['Image'] != IMAGE or value['Config']['User'] != '1000:1000'
                or value['Config']['Labels'].get('com.docker.compose.project') != PROJECT
                or value['Config']['Labels'].get('com.docker.compose.service') != 'app'
                or value['Config']['Entrypoint'] != FAILED_ENTRYPOINT):
            raise ValueError('The actual failed synthetic application differs')
        if failed_state(value): break
        if attempt == 9:
            raise ValueError('The actual synthetic application did not reach its expected failed state')
        time.sleep(0.5)
    mounts = value['Mounts']
    if (len(mounts) != 1 or mounts[0]['Type'] != 'volume' or mounts[0]['Name'] != VOLUME
            or mounts[0]['Destination'] != '/var/lib/purchase-list-generator' or not mounts[0]['RW']):
        raise ValueError('The failed synthetic application volume differs')
    return {'actualMissingEntrypointFailure': True, 'containerId': value['Id'],
            'configurationRetained': path.is_dir(), 'persistentSyntheticDataRetained': retained_data(),
            'productionDataRead': False, 'bootId': boot_id(),
            'actualFailedStatus': value['State']['Status'], 'actualExitCode': value['State']['ExitCode']}


def failed_state(value):
    state = value['State']
    if state.get('ExitCode') != 127 or type(state.get('Pid')) is not int or state['Pid'] != 0:
        return False
    # Docker can retain Running=true while waiting to restart a failed command.
    # Require the actual restarting flag, exit status and no live process.
    if state.get('Status') == 'restarting':
        return state.get('Restarting') is True and value.get('RestartCount', 0) > 0
    return (not state.get('Running') and (state.get('Status') == 'exited'
            or (state.get('Status') == 'created' and bool(state.get('Error')))))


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
    retained = False
    if os.path.lexists(BUSINESS_MARKER):
        retained = retained_data()
    return {'privateProjectRemoved': True, 'configurationRetained': path.is_dir(),
            'persistentSyntheticDataRetained': retained, 'productionDataRead': False}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('setup', 'inspect', 'write', 'business', 'failure', 'cleanup'))
    args = parser.parse_args()
    if os.geteuid() != 0 or subprocess.run(['systemd-detect-virt', '--vm'], capture_output=True).returncode:
        raise SystemExit('This fixed fixture is restricted to root inside a disposable QA VM.')
    os.umask(0o077)
    if args.action == 'setup': result = setup()
    else:
        context()
        result = {'inspect': inspect, 'write': write, 'business': business,
                  'failure': failure, 'cleanup': cleanup}[args.action]()
    print(json.dumps(result, separators=(',', ':')))


if __name__ == '__main__':
    try:
        main()
    except ValueError:
        raise SystemExit('The fixed portable application QA operation was refused.') from None
