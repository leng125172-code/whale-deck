"""Check a synthetic portable-host-proof panel download in a private QA directory."""
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import traceback

SLUG = 'portable-host-proof'
IMAGE = 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9'
TOOL = Path(__file__).resolve().parents[1] / 'applications/restore_isolated.py'

# Only the restored volume is mounted. Never load an exported .env or Compose file.
PROBE = r'''
import app, hashlib, http.client, io, json, sqlite3, sys, threading, zipfile
from contextlib import closing
from xml.etree import ElementTree
identity = int(sys.argv[1])
with closing(sqlite3.connect(app.DB.as_uri() + '?mode=ro', uri=True)) as db:
    assert db.execute('pragma integrity_check').fetchall() == [('ok',)]
    assert not db.execute('pragma foreign_key_check').fetchall()
with app.ThreadingHTTPServer(('127.0.0.1', 0), app.Handler) as server:
    threading.Thread(target=server.serve_forever, daemon=True).start()
    def read(suffix):
        with closing(http.client.HTTPConnection('127.0.0.1', server.server_port, timeout=15)) as client:
            client.request('GET', '/api/lists/' + str(identity) + suffix,
                         headers={'Origin': 'http://127.0.0.1:' + str(server.server_port)})
            res = client.getresponse()
            assert res.status == 200
            return res.read()
    record = json.loads(read(''))
    title = record['meta']['title']
    assert title and record['items'][0]['qty'] == 4
    raw = json.dumps(record, ensure_ascii=True, separators=(',', ':'), sort_keys=True).encode()
    with zipfile.ZipFile(io.BytesIO(read('/xlsx'))) as book:
        assert book.testzip() is None and 'xl/workbook.xml' in book.namelist()
        assert title in [node.text for name in book.namelist() if name.startswith('xl/') and name.endswith('.xml')
                         for node in ElementTree.fromstring(book.read(name)).iter() if node.tag.endswith('}t')]
    server.shutdown()
    print(hashlib.sha256(raw).hexdigest())
'''


def restored_counts(root):
    if root.is_symlink() or not root.is_dir():
        raise ValueError('Invalid restoration directory')
    files = size = 0
    for entry in root.rglob('*'):
        info = entry.lstat()
        if stat.S_ISDIR(info.st_mode):
            continue
        if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise ValueError('Unexpected restored file type')
        if entry != root / 'verified.json':
            files += 1
            size += info.st_size
    volumes = tuple((root / 'volumes').iterdir())
    if len(volumes) != 1 or not volumes[0].is_dir() or volumes[0].name != 'whaledeck-app-' + SLUG + '-data':
        raise ValueError('Unexpected purchase volume')
    return dict(files=files, bytes=size, namedVolumes=len(volumes))


def require_guest():
    if (os.uname().nodename != 'wd-restore-qa' or
            subprocess.run(['systemd-detect-virt', '--vm', '--quiet'], check=False).returncode):
        raise RuntimeError('Purchase validation requires the disposable QA guest')


def verify(bundle, job, checksum, identity, expected):
    require_guest()
    if (os.geteuid() == 0 or not re.fullmatch('[a-f0-9]{32}', job)
            or not all(re.fullmatch('[a-f0-9]{64}', value) for value in (checksum, expected))
            or not re.fullmatch('[1-9][0-9]{0,14}', identity) or bundle.name != job + '.tar'
            or not bundle.is_absolute() or ',' in str(bundle) or bundle.resolve(strict=True) != bundle
            or not stat.S_ISREG(bundle.lstat().st_mode) or not 0 < bundle.stat().st_size <= 128 * 1024**2):
        raise ValueError('Invalid purchase QA download')

    def restore(*args):
        result = subprocess.run([sys.executable, '-IB', TOOL, *args, SLUG, job, checksum],
                                capture_output=True, timeout=120, check=True)
        return json.loads(result.stdout)

    folder = bundle.parent
    before = set(folder.iterdir())
    plan = restore('--from-bundle', bundle, '--plan')
    if set(folder.iterdir()) != before:
        raise ValueError('Direct preflight wrote unexpected files')
    if not (plan['planOnly'] and plan['spaceAvailable'] and plan['entriesAvailable']
            and plan['sourceConsistency'] == 'quiesced' and plan['namedVolumes'] == 1):
        raise ValueError('Unexpected purchase backup plan')
    result = restore('--from-bundle', bundle)
    if set(folder.iterdir()) != before | {folder / result['directory']}:
        raise ValueError('Direct restore left unexpected files')
    if (any(result[k] != plan[k] for k in ('backupId', 'checksum', 'files', 'bytes', 'namedVolumes', 'sourceConsistency'))
            or result['liveDataReplaced'] or result['applicationStarted']):
        raise ValueError('Purchase restore did not match preflight')
    root = folder / result['directory']
    counts = restored_counts(root)
    if any(result[key] != value for key, value in counts.items()):
        raise ValueError('Restored files differ from the archive inventory')
    volume = root / 'volumes' / ('whaledeck-app-' + SLUG + '-data')
    if not (volume / 'purchase.sqlite3').is_file():
        raise ValueError('Purchase database missing')
    cmd = ['docker', 'run', '--rm', '--pull', 'never', '--network', 'none', '--read-only',
           '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true', '--pids-limit', '64',
           '--memory', '384m', '--cpus', '1', '--user', f'{os.getuid()}:{os.getgid()}',
           '--tmpfs', '/tmp:size=16m,mode=1777,nosuid,nodev',
           '--mount', f'type=bind,src={volume},dst=/qa',
           '--env', 'PURCHASE_DB=/qa/purchase.sqlite3', '--env', 'PURCHASE_REPORTS=/qa/outputs',
           '--entrypoint', 'python', IMAGE, '-B', '-c', PROBE, identity]
    observed = subprocess.run(cmd, capture_output=True, timeout=90, check=True).stdout.decode().strip()
    if observed != expected:
        raise ValueError('Restored purchase record differs')
    return dict(**counts, directBundle=True, sqliteIntegrity=True, orderMatched=True, workbookMatched=True)


if __name__ == '__main__':
    try:
        if 'WHALEDECK_QA_INSTALLED_DISK' in os.environ:
            import runpy
            verify = runpy.run_path(str(Path(__file__).with_name('purchase_restore_vm.py')))['verify_in_vm']
        print(json.dumps(verify(Path(sys.argv[1]), *sys.argv[2:])))
    except Exception as error:
        lines = [f.lineno for f in traceback.extract_tb(error.__traceback__) if f.filename == __file__]
        if isinstance(error, subprocess.CalledProcessError):
            print(error.returncode, re.findall(rb'File .<string>., line ([0-9]+)', error.stderr), file=sys.stderr)
        print(type(error).__name__, lines, file=sys.stderr)
        sys.exit('Purchase download verification failed')
