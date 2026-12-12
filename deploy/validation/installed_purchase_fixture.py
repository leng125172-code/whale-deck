#!/usr/bin/env python3
"""Fixed procurement fixture for a disposable, installed Whale Deck VM only."""
import argparse
from contextlib import closing
import hashlib
import http.client
import io
import json
import os
from pathlib import Path
import pwd
import re
import runpy
import shutil
import sqlite3
import subprocess
import time
import traceback
import zipfile
import xml.etree.ElementTree as ET


CHECKOUT = Path('/data/GitRepos/whale-deck')
BASE = Path('/var/lib/whaledeck-qa-purchase')
INSTALL = None  # Selected from the fixed installed registration after the VM guard.
PROJECT = 'whaledeck-app-purchase-list-generator'
STATE = BASE / 'qa-state.json'
PORT = 18766


class FixtureCommandFailure(Exception):
    def __init__(self, kind, elapsed_ms, exit_code=None, stderr=b'', timeout=False):
        text = stderr.decode(errors='replace')
        self.details = {'commandKind': kind, 'elapsedMs': elapsed_ms, 'exitCode': exit_code,
                        'timeout': timeout, 'permissionDenied': 'Permission denied' in text or 'permission denied' in text,
                        'imageInspectionTimeout': 'TimeoutExpired' in text and 'could not be inspected' in text,
                        'sourceInputsMissing': 'source database and both downloadable workbooks must exist' in text,
                        'imageIdentityMismatch': 'image identity no longer matches' in text,
                        'stderrClasses': [name for name in ['TimeoutExpired', 'PermissionError', 'OperationalError',
                            'ModuleNotFoundError', 'FileNotFoundError', 'ValueError'] if name in text]}
        super().__init__('A fixed QA command failed')


def run(*args, timeout=90):
    kind = ('docker-' + args[1] if args[0] == 'docker' and args[1] in
            ['image', 'ps', 'network', 'create', 'start', 'rm', 'compose'] else
            'unprivileged-prepare' if args[0] == 'runuser' else 'checkout-version' if args[0] == 'git' else 'fixed-command')
    started = time.monotonic()
    try:
        result = subprocess.run(args, capture_output=True, timeout=timeout)
    except subprocess.TimeoutExpired as error:
        raise FixtureCommandFailure(kind, round((time.monotonic() - started) * 1000),
                                    stderr=error.stderr or b'', timeout=True) from None
    if result.returncode:
        raise FixtureCommandFailure(kind, round((time.monotonic() - started) * 1000),
                                    result.returncode, result.stderr) from None
    return result.stdout.decode().strip()


def docker(*args, timeout=90):
    return run('docker', *args, timeout=timeout)


def registered_install():
    # Called only after main's disposable-VM/root guard, never at import time.
    # The fixed installed reader validates Root metadata and registry agreement;
    # neither caller arguments nor an environment variable select a host path.
    response = run('python3', '-B', '-I', '/usr/local/libexec/whaledeck-managed-paths.py', 'environment')
    match = re.fullmatch(r'WHALEDECK_MANAGED_DATA_ROOT\t(/(?:[A-Za-z0-9._-]+/)+[A-Za-z0-9._-]+)', response)
    if match is None or any(part in ('.', '..') for part in match[1].split('/')):
        raise ValueError('The installed managed data registration is invalid')
    return Path(match[1]) / 'apps/purchase-list-generator'


def compose(*args):
    return docker('compose', '--project-name', PROJECT, '--project-directory', str(INSTALL), *args, timeout=120)


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def canonical(value):
    return json.dumps(value, ensure_ascii=True, separators=(',', ':'), sort_keys=True).encode()


def source_hashes():
    root = BASE / 'source'
    return {str(p.relative_to(root)): sha(p) for p in root.rglob('*')
            if p.is_file() and p.name not in ('purchase.sqlite3-wal', 'purchase.sqlite3-shm')}


def save(state):
    STATE.write_bytes(canonical(state) + b'\n')
    STATE.chmod(0o600)


def request(path, payload=None):
    headers = {'Content-Type': 'application/json', 'Origin': f'http://127.0.0.1:{PORT}'}
    with closing(http.client.HTTPConnection('127.0.0.1', PORT, timeout=15)) as connection:
        connection.request('POST' if payload is not None else 'GET', path,
                           canonical(payload) if payload is not None else None, headers)
        response = connection.getresponse()
        return response.status, response.read()


def get(path):
    status, raw = request(path)
    if status != 200:
        raise RuntimeError('The isolated purchase read failed')
    return json.loads(raw)


def setup(args):
    if not re.fullmatch(r'[a-f0-9]{40}', args.source or '') or not re.fullmatch(r'[a-f0-9]{12}', args.nonce or ''):
        raise ValueError('Use the exact product revision and a disposable fixture nonce')
    if run('git', '-C', str(CHECKOUT), 'rev-parse', 'HEAD') != args.source:
        raise ValueError('The installed product differs from the QA revision')
    if BASE.exists() or INSTALL.exists() or INSTALL.is_symlink():
        raise ValueError('The private fixture and application must not already exist')
    if docker('ps', '--all', '--filter', 'label=com.docker.compose.project=' + PROJECT, '--quiet'):
        raise ValueError('The procurement project already exists')
    if docker('network', 'ls', '--filter', 'label=com.docker.compose.project=' + PROJECT, '--quiet'):
        raise ValueError('The procurement network already exists')
    contract = runpy.run_path(str(CHECKOUT / 'deploy/install/verify-release.py'))
    checksums = json.loads(args.checksums.read_bytes())
    if set(checksums) != contract['PURCHASE_FILES']:
        raise ValueError('The frozen purchase payload is incomplete')
    for name, expected in checksums.items():
        path = args.payload / name
        if path.is_symlink() or not re.fullmatch(r'[a-f0-9]{64}', expected) or sha(path) != expected:
            raise ValueError('The frozen purchase payload checksum differs')
    recipe = args.payload / 'applications/purchase-list-generator'
    metadata = json.loads((recipe / 'metadata.json').read_bytes())
    contract['check_purchase_metadata']((recipe / 'metadata.json').read_bytes(),
        contract['check_purchase_source']((recipe / 'source.tar').read_bytes()),
        {name: {'sha256': value} for name, value in checksums.items()})
    image = metadata['imageId']
    if docker('image', 'inspect', '--platform', 'linux/amd64', '--format', '{{.Id}} {{.Os}}/{{.Architecture}}', image) != image + ' linux/amd64':
        raise ValueError('The installer did not load the exact purchase image')
    account = pwd.getpwnam('whaledeck-agent')
    uid, gid = account.pw_uid, account.pw_gid
    if not uid or not gid or INSTALL.parent.stat().st_uid != uid:
        raise ValueError('The managed application root has an unexpected owner')
    BASE.mkdir(mode=0o700)
    os.chown(BASE, uid, gid)
    source = BASE / 'source'
    source.mkdir(mode=0o700)
    os.chown(source, uid, gid)
    selected = BASE / 'recipe'
    selected.mkdir(mode=0o700)
    os.chown(selected, uid, gid)
    for name in ['prepare.py', 'compose.yml']:
        path = selected / name
        shutil.copyfile(recipe / name, path)
        path.chmod(0o600)
        os.chown(path, uid, gid)
    seed = r'''
import app,pathlib
from openpyxl import Workbook
app.setup()
root=pathlib.Path('/qa/source/outputs')
for name in ['note-cleanup/备注精简对照.xlsx','bom-reclassified/常用元器件清单-按功能重新分类.xlsx']:
 p=root/name;p.parent.mkdir(parents=True,exist_ok=True)
 book=Workbook();book.active['A1']='installed-private-QA';book.save(p);book.close()
'''
    container = docker('create', '--pull', 'never', '--network', 'none', '--read-only', '--cap-drop', 'ALL',
        '--security-opt', 'no-new-privileges:true', '--memory', '192m', '--pids-limit', '32',
        '--tmpfs', '/tmp:size=16m,mode=1777,nosuid,nodev', '--user', f'{uid}:{gid}',
        '--env', 'PURCHASE_DB=/qa/source/data/purchase.sqlite3', '--env', 'PURCHASE_REPORTS=/qa/source/outputs',
        '--mount', f'type=bind,src={source},dst=/qa/source', '--entrypoint', 'python', image, '-c', seed)
    try:
        docker('start', '--attach', container)
    finally:
        docker('rm', '--force', container)
    inputs = source_hashes()
    run('runuser', '--user', 'whaledeck-agent', '--', 'python3', str(selected / 'prepare.py'),
        str(source), str(INSTALL), '--image', image, '--port', str(PORT))
    state = {'source': args.source, 'imageId': image, 'nonce': args.nonce,
             'uid': uid, 'gid': gid, 'inputSha256': inputs, 'productionDataRead': False}
    save(state)
    compose('up', '--detach', '--wait', '--wait-timeout', '75')
    if get('/healthz') != {'status': 'ok'}:
        raise RuntimeError('The prepared application is not healthy')
    return {'prepared': True, 'source': args.source, 'imageId': image, 'agentOwnedDirectory': True,
            'productionDataRead': False, 'businessInputsSynthetic': True}


def write():
    state = json.loads(STATE.read_bytes())
    if state.get('writeAttempted'):
        raise ValueError('The isolated list write must not be replayed')
    overview = get('/api/overview')
    version = next(row['versionId'] for row in overview['templates'] if row['count'] > 0)
    title = 'WhaleDeck采购托管QA-' + state['nonce']
    state['writeAttempted'] = True
    save(state)
    status, raw = request('/api/lists', {'versionId': version, 'meta': {'title': title},
                                    'selections': {'0': {'qty': 4}}, 'special': []})
    if status != 201:
        raise RuntimeError('The isolated purchase write failed')
    saved = json.loads(raw)
    record = get(f"/api/lists/{saved['id']}")
    if record['meta']['title'] != title or record['items'][0]['qty'] != 4:
        raise RuntimeError('The isolated purchase list was not persisted')
    state.update(listId=saved['id'], revision=saved['revision'], title=title,
                 listPayloadSha256=hashlib.sha256(canonical(record)).hexdigest())
    save(state)
    return {'listCreated': True, 'listId': saved['id'], 'revision': saved['revision'],
            'listPayloadSha256': state['listPayloadSha256']}


def inspect():
    state = json.loads(STATE.read_bytes())
    container = compose('ps', '--all', '--quiet', 'purchase-list-generator')
    value = json.loads(docker('inspect', container))[0]
    if value['Image'] != state['imageId'] or value['Config']['User'] != f"{state['uid']}:{state['gid']}":
        raise RuntimeError('The installed purchase identity or owner changed')
    if not value['HostConfig']['ReadonlyRootfs'] or value['HostConfig']['CapDrop'] != ['ALL']:
        raise RuntimeError('The installed purchase isolation changed')
    if 'no-new-privileges:true' not in value['HostConfig']['SecurityOpt']:
        raise RuntimeError('The installed purchase privilege restriction changed')
    if source_hashes() != state['inputSha256']:
        raise RuntimeError('The original private input files changed')
    bindings = value['HostConfig']['PortBindings']
    if bindings != {f'{PORT}/tcp': [{'HostIp': '127.0.0.1', 'HostPort': str(PORT)}]}:
        raise RuntimeError('The installed purchase port binding changed')
    result = {'containerId': value['Id'], 'imageId': value['Image'], 'running': value['State']['Running'],
              'workingDirectory': str(INSTALL),
              'startedAt': value['State']['StartedAt'], 'inputFilesUnchanged': True,
              'managedDataRetained': (INSTALL / 'data/purchase.sqlite3').is_file()}
    if value['State']['Running']:
        result['healthy'] = get('/healthz') == {'status': 'ok'}
        if 'listId' in state:
            record = get(f"/api/lists/{state['listId']}")
            result['listPayloadSha256'] = hashlib.sha256(canonical(record)).hexdigest()
            status, raw = request(f"/api/lists/{state['listId']}/xlsx")
            with zipfile.ZipFile(io.BytesIO(raw)) as archive:
                texts = [node.text for name in archive.namelist() if name.startswith('xl/') and name.endswith('.xml')
                         for node in ET.fromstring(archive.read(name)).iter() if node.tag.endswith('}t')]
                result['xlsxContainsSavedTitle'] = status == 200 and state['title'] in texts and archive.testzip() is None
            if result['listPayloadSha256'] != state['listPayloadSha256'] or not result['xlsxContainsSavedTitle']:
                raise RuntimeError('The managed purchase list or workbook changed')
    return result


def cleanup():
    state = json.loads(STATE.read_bytes())
    compose('down', '--remove-orphans')
    for command in [('ps', '--all'), ('network', 'ls')]:
        if docker(*command, '--filter', 'label=com.docker.compose.project=' + PROJECT, '--quiet'):
            raise RuntimeError('The isolated purchase resources remain after cleanup')
    with closing(sqlite3.connect((INSTALL / 'data/purchase.sqlite3').as_uri() + '?mode=ro', uri=True)) as db:
        if db.execute('PRAGMA integrity_check').fetchall() != [('ok',)] or db.execute('PRAGMA foreign_key_check').fetchall():
            raise RuntimeError('The retained managed SQLite database is not intact')
        if 'listId' in state and db.execute('SELECT title,revision FROM lists WHERE id=?', (state['listId'],)).fetchone() != (state['title'], state['revision']):
            raise RuntimeError('The managed data was not retained after stopping')
    return {'privateContainersAndNetworksRemoved': True, 'managedDataRetained': True,
            'sqliteIntegrityPassed': True, 'productionDataRead': False}


def main():
    global INSTALL
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['setup', 'write', 'inspect', 'cleanup'])
    parser.add_argument('--source')
    parser.add_argument('--nonce')
    parser.add_argument('--payload', type=Path)
    parser.add_argument('--checksums', type=Path)
    args = parser.parse_args()
    if os.geteuid() != 0 or subprocess.run(['systemd-detect-virt', '--vm'], capture_output=True).returncode:
        raise SystemExit('This fixed fixture is restricted to root inside a disposable QA VM.')
    INSTALL = registered_install()
    os.umask(0o077)
    result = setup(args) if args.action == 'setup' else {'write': write, 'inspect': inspect, 'cleanup': cleanup}[args.action]()
    print(json.dumps(result, separators=(',', ':')))


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        if isinstance(error, FixtureCommandFailure):
            raise SystemExit('Installed purchase fixture command failed ' + json.dumps(error.details, separators=(',', ':'))) from None
        frame = traceback.extract_tb(error.__traceback__)[-1]
        raise SystemExit('Installed purchase fixture failed (' + type(error).__name__ + ', '
                         + Path(frame.filename).name + ':' + str(frame.lineno) + ').') from None
