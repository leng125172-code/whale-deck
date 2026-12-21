"""Opt-in local Docker check. Real purchase app, synthetic backup discovery and private test data."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile
import unittest

import test_application_backup_helper as fixtures

ROOT = Path(__file__).resolve().parents[1]
IMAGE = 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9'
PROBE = r'''
import app, hashlib, http.client, io, json, sqlite3, sys, threading, zipfile
from contextlib import closing
from xml.etree import ElementTree
write = sys.argv[1] == 'create'
if write:
    app.setup()
with closing(sqlite3.connect(app.DB.as_uri() + '?mode=ro', uri=True)) as db:
    assert db.execute('pragma integrity_check').fetchall() == [('ok',)]
    assert not db.execute('pragma foreign_key_check').fetchall()
with app.ThreadingHTTPServer(('127.0.0.1', 0), app.Handler) as server:
    threading.Thread(target=server.serve_forever, daemon=True).start()
    def request(path, body=None):
        with closing(http.client.HTTPConnection('127.0.0.1', server.server_port, timeout=10)) as client:
            client.request('POST' if body else 'GET', path, json.dumps(body) if body else None,
                           {'Content-Type':'application/json','Origin':'http://127.0.0.1:'+str(server.server_port)})
            response = client.getresponse()
            assert response.status == (201 if body else 200), response.status
            return response.read()
    title = '隔离恢复验收采购单'
    if write:
        overview = json.loads(request('/api/overview'))
        version = next(row['versionId'] for row in overview['templates'] if row['count'] > 0)
        saved = json.loads(request('/api/lists', dict(versionId=version, meta=dict(title=title),
                           selections={'0':dict(qty=4)}, special=[])))
        identity = saved['id']
    else:
        identity = int(sys.argv[2])
    record = json.loads(request('/api/lists/' + str(identity)))
    assert record['meta']['title'] == title and record['items'][0]['qty'] == 4
    raw = request('/api/lists/' + str(identity) + '/xlsx')
    with zipfile.ZipFile(io.BytesIO(raw)) as book:
        assert book.testzip() is None
        assert title in [node.text for name in book.namelist() if name.startswith('xl/') and name.endswith('.xml')
                         for node in ElementTree.fromstring(book.read(name)).iter() if node.tag.endswith('}t')]
    server.shutdown()
    print(json.dumps(dict(identity=identity, integrity=True, xlsx=True,
                     record=hashlib.sha256(json.dumps(record,sort_keys=True).encode()).hexdigest())))
'''


def purchase(folder, action, identity=0):
    cmd = ['docker', 'run', '--rm', '--pull', 'never', '--network', 'none', '--read-only',
           '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true', '--pids-limit', '64',
           '--memory', '384m', '--cpus', '1', '--user', f'{os.getuid()}:{os.getgid()}',
           '--tmpfs', '/tmp:size=16m,mode=1777,nosuid,nodev',
           '--mount', f'type=bind,src={folder},dst=/qa',
           '--env', 'PURCHASE_DB=/qa/purchase.sqlite3', '--env', 'PURCHASE_REPORTS=/qa/outputs',
           '--entrypoint', 'python', IMAGE, '-B', '-c', PROBE, action, str(identity)]
    result = subprocess.run(cmd, capture_output=True, timeout=90)
    if result.returncode:
        raise RuntimeError('Isolated purchase probe failed: ' + result.stderr.decode(errors='replace')[-420:])
    return json.loads(result.stdout)


@unittest.skipUnless(os.environ.get('WHALEDECK_RUN_PURCHASE_RESTORE') == '1' and os.getuid() != 0,
                     'requires local pinned purchase image and ordinary user')
class NativePurchaseRestore(unittest.TestCase):
    def test_restore_order_from_volume(self):
        contract = ROOT / 'src/WhaleDeck.Contracts/Applications/purchase-list-generator.json'
        self.assertEqual(json.loads(contract.read_bytes())['image'], IMAGE)
        fixture = fixtures.BackupHelperTests()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        original = purchase(fixture.volume_path, 'create')
        job = 'a' * 32
        backup = fixtures.backup
        result = backup.run('demo', job, 'live', backup.plan('demo', 'live')['fingerprint'])
        with tempfile.TemporaryDirectory() as work:
            folder = Path(work)
            with tempfile.TemporaryFile() as bundle:
                backup.export_pair('demo', job, result['checksum'], bundle)
                bundle.seek(0)
                with tarfile.open(fileobj=bundle, mode='r:') as pair:
                    self.assertEqual(pair.getnames(), [job + '.tar.gz', job + '.json'])
                    for item in pair:
                        self.assertTrue(item.isfile())
                        with (folder / item.name).open('xb') as target:
                            os.fchmod(target.fileno(), 0o600)
                            shutil.copyfileobj(pair.extractfile(item), target)
            args = [sys.executable, '-IB', str(ROOT/'deploy/applications/restore_isolated.py'),
                    work, 'demo', job, result['checksum']]
            plan = json.loads(subprocess.check_output([*args, '--plan'], timeout=30))
            self.assertTrue(plan['planOnly'] and plan['spaceAvailable'] and plan['entriesAvailable'])
            self.assertFalse(list(folder.glob('isolated-*')))
            receipt = json.loads(subprocess.check_output(args, timeout=30))
            for field in ('checksum', 'files', 'bytes', 'namedVolumes', 'estimatedDiskBytes', 'requiredEntries'):
                self.assertEqual(receipt[field], plan[field])
            candidate = folder / receipt['directory'] / 'volumes' / fixture.volume_name
            path = fixture.volume_path / 'purchase.sqlite3'
            before = hashlib.sha256(path.read_bytes()).digest()
            self.assertEqual(purchase(candidate, 'read', original['identity']), original)
            self.assertEqual(hashlib.sha256(path.read_bytes()).digest(), before)
