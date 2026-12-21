"""Destructive fixture restricted to a disposable, unnetworked KVM overlay."""
import hashlib
import json
import os
from pathlib import Path
import pwd
import shutil
import subprocess
import sys
import tempfile
import time
import uuid

MEDIA = Path('/mnt/wd-restore')
IMAGE = 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9'
TARGET = '/var/lib/purchase-list-generator'
HELPER = '/usr/local/libexec/whaledeck-privileged'
BACKUP = '/usr/local/libexec/whaledeck-application-backup.py'
phase = 'environment'


def run(*args):
    return subprocess.run(args, check=True, timeout=120, capture_output=True).stdout


def docker(*args):
    return run('/usr/bin/docker', *args).decode().strip()


def command(verb, *args):
    return run(HELPER, 'application-backup-' + verb, *args)


def sha(path):
    with Path(path).open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def main():
    global phase
    assert __debug__ and os.geteuid() == 0 and Path(__file__).resolve().parent == MEDIA
    assert run('systemd-detect-virt', '--vm').strip() == b'kvm'
    assert not any((p / 'device').exists() for p in Path('/sys/class/net').iterdir())
    assert not run('ip', 'route', 'show', 'default').strip()
    assert run('findmnt', '-no', 'FSTYPE', str(MEDIA)).strip() == b'iso9660'
    assert Path('/sys/class/dmi/id/product_name').read_text().strip() == 'WhaleDeck-restore-disposable'
    assert not subprocess.run(['systemctl', 'is-active', '--quiet', 'display-manager']).returncode == 0
    os.umask(0o077)
    hashes = json.loads((MEDIA / 'digests.json').read_bytes())
    assert sha(BACKUP) == hashes['backup'] and sha(HELPER) == hashes['wrapper']
    assert sha(MEDIA / 'restore_isolated.py') == hashes['restore']
    assert sha(MEDIA / 'probe.py') == hashes['probe']
    phase = 'docker'
    run('systemctl', 'start', 'docker.service')
    assert docker('image', 'inspect', '--format', '{{.Id}}', IMAGE) == IMAGE
    account = pwd.getpwnam('whaledeck-agent')
    assert account.pw_uid > 0
    slug = 'restore-' + uuid.uuid4().hex[:12]
    project = 'whaledeck-app-' + slug
    volume = project + '-orders'
    job = uuid.uuid4().hex
    apps, = [r for r in json.loads(Path('/etc/whaledeck/resources.json').read_bytes()) if r['id'] == 'whaledeck.apps']
    directory = Path(apps['path']) / slug
    assert directory.parent.resolve(strict=True) == directory.parent
    directory.mkdir(mode=0o700)
    (directory / 'manifest.json').write_text(json.dumps({'slug': slug}))
    (directory / 'compose.yml').write_text(f'name: {project}\nservices:\n  orders:\n    image: "{IMAGE}"\n')
    (directory / '.env').write_text('RESTORE_FIXTURE=1\n')
    probe = (MEDIA / 'probe.py').read_text()
    common = ['--pull', 'never', '--network', 'none', '--read-only', '--cap-drop', 'ALL',
              '--security-opt', 'no-new-privileges:true', '--memory', '384m', '--pids-limit', '64',
              '--tmpfs', '/tmp:size=16m,mode=1777,nosuid,nodev', '--entrypoint', 'python',
              '--env', 'PURCHASE_DB=' + TARGET + '/purchase.sqlite3', '--env', 'PURCHASE_REPORTS=' + TARGET + '/outputs']
    phase = 'volume'
    label = 'com.docker.compose.project=' + project
    assert docker('volume', 'create', '--label', label, volume) == volume
    container = docker('run', '-d', *common, '--label', label, '--label', 'com.docker.compose.service=orders',
                       '--mount', f'type=volume,src={volume},dst={TARGET}', IMAGE, '-B', '-c', 'import time;time.sleep(1200)')
    assert len(container) == 64
    phase = 'seed'
    first = json.loads(docker('exec', container, 'python', '-B', '-c', probe, 'create'))
    assert first['xlsx'] and first['integrity']
    original = Path(docker('volume', 'inspect', '--format', '{{.Mountpoint}}', volume)) / 'purchase.sqlite3'
    before = sha(original)
    phase = 'plan'
    plan = json.loads(command('plan', slug, 'quiesced', '90'))
    assert plan['namedVolumes'] == [volume] and plan['runningServices'] == 1
    phase = 'backup'
    command('run', slug, job, 'quiesced', plan['fingerprint'], '90')
    deadline = time.monotonic() + 240
    while True:
        status = json.loads(command('status', slug, job))
        if status['state'] == 'Succeeded':
            break
        assert status['state'] == 'Running' and time.monotonic() < deadline
        time.sleep(1)
    phase = 'verify'
    assert docker('inspect', '--format', '{{.State.Running}} {{.State.Paused}}', container) == 'true false'
    approved = json.loads(command('verify-plan', slug, job))
    metadata = json.loads(command('verify', slug, job, approved['fingerprint']))
    assert metadata == status['result'] and metadata['verified'] and metadata['namedVolumes'] == [volume]
    assert metadata['consistency'] == 'quiesced' and metadata['runtimeServices'][0]['imageId'] == IMAGE
    phase = 'copy'
    key, location = run('python3', '-IB', BACKUP, '--environment').decode().strip().split('\t')
    assert key == 'WHALEDECK_APPLICATION_BACKUP_ROOT'
    source = Path(location) / slug
    workspace = Path(tempfile.mkdtemp(prefix='restore-check-', dir='/var/tmp'))
    for suffix in ('.tar.gz', '.json'):
        item = source / (job + suffix)
        assert item.is_file() and item.resolve() == item and item.stat().st_uid == 0
        copy = workspace / item.name
        shutil.copyfile(item, copy)
        copy.chmod(0o600)
        os.chown(copy, account.pw_uid, account.pw_gid)
    os.chown(workspace, account.pw_uid, account.pw_gid)
    phase = 'restore'
    receipt = json.loads(run('runuser', '-u', 'whaledeck-agent', '--', 'python3', '-IB',
                             str(MEDIA / 'restore_isolated.py'), str(workspace), slug, job, metadata['checksum']))
    candidate = workspace / receipt['directory']
    assert candidate.parent == workspace and candidate.resolve() == candidate
    assert receipt == json.loads((candidate / 'verified.json').read_bytes())
    restored = candidate / 'volumes' / volume
    assert sha(restored / 'purchase.sqlite3') == before
    phase = 'xlsx'
    second = json.loads(docker('run', '--rm', *common, '--user', f'{account.pw_uid}:{account.pw_gid}',
                               '--mount', f'type=bind,src={restored},dst={TARGET}', IMAGE,
                               '-B', '-c', probe, 'read', str(first['identity'])))
    assert first == second and sha(original) == before
    phase = 'cleanup'
    assert docker('inspect', '--format', '{{.Id}}', container) == container
    assert docker('rm', '-f', container) == container
    assert docker('volume', 'rm', volume) == volume
    return dict(registeredStorage=True, systemdBackup=True, namedVolume=True, resumed=True,
                sameDatabase=True, originalUnchanged=True, sqliteIntegrity=True, identicalOrder=True,
                exportedTwice=True, nonRootRestore=True, noVirtualNic=True, files=receipt['files'],
                testedPanel=False, productionDataUsed=False)


if __name__ == '__main__':
    try:
        print('WD_RESTORE_SUCCESS=' + json.dumps(main(), separators=(',', ':')), flush=True)
    except Exception as error:
        print('WD_RESTORE_FAILURE=' + json.dumps(dict(phase=phase, kind=type(error).__name__,
              line=sys.exc_info()[2].tb_next.tb_lineno, exitCode=getattr(error, 'returncode', None))), flush=True)
        sys.exit(1)
