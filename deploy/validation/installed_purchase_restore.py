"""Destructive fixture restricted to a disposable, unnetworked KVM overlay."""
import hashlib
import json
import os
from pathlib import Path
import pwd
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


def stage(name):
    global phase
    phase = name
    print('WD_RESTORE_STAGE=' + name, flush=True)


def main():
    if not __debug__:
        raise SystemExit('Run this test with assertions enabled.')
    stage('environment')
    assert os.geteuid() == 0 and Path(__file__).resolve().parent == MEDIA
    assert run('systemd-detect-virt', '--vm').strip() == b'kvm'
    assert not any((p / 'device').exists() for p in Path('/sys/class/net').iterdir())
    assert not run('ip', 'route', 'show', 'default').strip()
    assert run('findmnt', '-no', 'FSTYPE', str(MEDIA)).strip() == b'iso9660'
    assert Path('/sys/class/dmi/id/product_name').read_text().strip() == 'WhaleDeck-restore-disposable'
    assert not subprocess.run(['systemctl', 'is-active', '--quiet', 'display-manager']).returncode == 0
    os.umask(0o077)
    hashes = json.loads((MEDIA / 'digests.json').read_bytes())
    candidate_helper = MEDIA / 'backup-candidate.py'
    upgraded = candidate_helper.exists()
    if upgraded:
        stage('upgrade-disposable-helper')
        # Only the known 577206f0 fixture can receive this test-only component update.
        assert sha(BACKUP) == '8ad7a9afc5c908d125ef984f083536b6f48e27a67d162fa823c615dc68ca5f8b'
        assert sha(HELPER) == '388401ffb5d1f21704ca69bef97494e01e657b852b1b203c4880cee6c84fd1f5'
        for target, candidate, expected in [(BACKUP, candidate_helper, hashes['backup']),
                                             (HELPER, MEDIA / 'wrapper-candidate', hashes['wrapper'])]:
            assert sha(candidate) == expected
            assert Path(target).resolve(strict=True) == Path(target)
            with tempfile.NamedTemporaryFile(dir=Path(target).parent, delete=False) as new:
                new.write(candidate.read_bytes())
                os.fchmod(new.fileno(), 0o750)
            os.replace(new.name, target)
    assert sha(HELPER) == hashes['wrapper']
    assert sha(BACKUP) == hashes['backup']
    assert sha(MEDIA / 'restore_isolated.py') == hashes['restore']
    assert sha(MEDIA / 'probe.py') == hashes['probe']
    stage('docker')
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
    stage('volume')
    label = 'com.docker.compose.project=' + project
    assert docker('volume', 'create', '--label', label, volume) == volume
    container = docker('run', '-d', *common, '--label', label, '--label', 'com.docker.compose.service=orders',
                       '--mount', f'type=volume,src={volume},dst={TARGET}', IMAGE, '-B', '-c', 'import time;time.sleep(1200)')
    assert len(container) == 64
    stage('seed')
    first = json.loads(docker('exec', container, 'python', '-B', '-c', probe, 'create'))
    assert first['xlsx'] and first['integrity']
    original = Path(docker('volume', 'inspect', '--format', '{{.Mountpoint}}', volume)) / 'purchase.sqlite3'
    before = sha(original)
    stage('plan')
    plan = json.loads(command('plan', slug, 'quiesced', '90'))
    assert plan['namedVolumes'] == [volume] and plan['runningServices'] == 1
    stage('backup')
    command('run', slug, job, 'quiesced', plan['fingerprint'], '90')
    deadline = time.monotonic() + 240
    while True:
        status = json.loads(command('status', slug, job))
        if status['state'] == 'Succeeded':
            break
        if status['state'] != 'Running':
            reason = status.get('errorCode')
            stage({'APPLICATION_BACKUP_NO_RECEIPT': 'backup-no-receipt',
                   'APPLICATION_BACKUP_CANCELED': 'backup-canceled',
                   'APPLICATION_BACKUP_FAILED': 'backup-failed'}.get(reason, 'backup-unexpected-state'))
            raise AssertionError
        if time.monotonic() >= deadline:
            stage('backup-timeout')
            raise TimeoutError
        time.sleep(1)
    stage('verify')
    assert docker('inspect', '--format', '{{.State.Running}} {{.State.Paused}}', container) == 'true false'
    approved = json.loads(command('verify-plan', slug, job))
    metadata = json.loads(command('verify', slug, job, approved['fingerprint']))
    assert metadata == status['result'] and metadata['verified'] and metadata['namedVolumes'] == [volume]
    assert metadata['consistency'] == 'quiesced' and metadata['runtimeServices'][0]['imageId'] == IMAGE
    stage('export')
    incoming = Path(tempfile.mkdtemp(prefix='restore-check-', dir='/var/tmp'))
    path = incoming / 'export.tar'
    with path.open('xb') as out:
        subprocess.run(['python3', '-IB', BACKUP, 'export', slug, job, metadata['checksum']],
                       stdout=out, stderr=subprocess.PIPE, timeout=120, check=True)
    stage('export-pipe')
    assert path.stat().st_size <= 16 * 1024**2
    export = ['runuser', '-u', 'whaledeck-agent', '--', '/usr/bin/sudo', '-n', HELPER,
              'application-backup-export', slug, job, metadata['checksum'], str(metadata['sizeBytes'])]
    if upgraded:
        # Old registration must not gain export authority from an updated executable alone.
        failed = subprocess.run(export, capture_output=True, timeout=120)
        assert failed.returncode != 0 and not failed.stdout
        registry = Path('/etc/whaledeck/resources.json')
        assert registry.resolve(strict=True) == registry and registry.stat().st_nlink == 1
        rows = json.loads(registry.read_bytes())
        app, = [r for r in rows if r['id'] == 'whaledeck.apps']
        assert app == apps and app['protectionLevel'] == 'Managed' and 'export-backup' not in app['allowedActions']
        app['allowedActions'].append('export-backup')
        info = registry.stat()
        with tempfile.NamedTemporaryFile(dir=registry.parent, delete=False) as new:
            new.write(json.dumps(rows).encode())
            os.fchown(new.fileno(), info.st_uid, info.st_gid)
            os.fchmod(new.fileno(), info.st_mode & 0o777)
        os.replace(new.name, registry)
    stage('export-authorized')
    framed = run(*export)
    assert int.from_bytes(framed[:8], 'big') == len(framed) - 8
    assert framed[8:] == path.read_bytes()
    os.chown(path, account.pw_uid, account.pw_gid)
    os.chown(incoming, account.pw_uid, account.pw_gid)
    stage('direct-plan')
    command_line = ['runuser', '-u', 'whaledeck-agent', '--', 'python3', '-IB', str(MEDIA / 'restore_isolated.py')]
    identity = [slug, job, metadata['checksum']]
    direct_tool = [*command_line, '--from-bundle', str(path), *identity]
    archive_digest = sha(path)
    direct_plan = json.loads(run(*direct_tool, '--plan'))
    assert direct_plan['planOnly'] and direct_plan['spaceAvailable'] and direct_plan['entriesAvailable']
    assert list(incoming.iterdir()) == [path]
    stage('direct-restore')
    direct = json.loads(run(*direct_tool))
    direct_root = incoming / direct['directory']
    assert direct_root.parent == incoming and direct_root.resolve(strict=True) == direct_root
    assert set(incoming.iterdir()) == {path, direct_root} and sha(path) == archive_digest
    assert direct_root.stat().st_uid == account.pw_uid and direct_root.stat().st_mode & 0o777 == 0o700
    assert direct == json.loads((direct_root / 'verified.json').read_bytes())
    assert not direct['applicationStarted'] and not direct['liveDataReplaced']
    direct_volume = direct_root / 'volumes' / volume
    assert sha(direct_volume / 'purchase.sqlite3') == before
    stage('direct-xlsx')
    observed = json.loads(docker('run', '--rm', *common, '--user', f'{account.pw_uid}:{account.pw_gid}',
                                 '--mount', f'type=bind,src={direct_volume},dst={TARGET}', IMAGE,
                                 '-B', '-c', probe, 'read', str(first['identity'])))
    assert first == observed and sha(original) == before
    stage('import')
    imported = json.loads(run(*command_line, '--import-bundle', str(path), *identity))
    workspace = incoming / imported['copyDirectory']
    assert workspace.parent == incoming and workspace.resolve(strict=True) == workspace
    assert sha(workspace / (job + '.tar.gz')) == metadata['checksum']
    stage('preflight')
    tool = [*command_line, str(workspace), *identity]
    files = {item.name: sha(item) for item in workspace.iterdir()}
    assert set(files) == {job + '.tar.gz', job + '.json'}
    report = json.loads(run(*tool, '--plan'))
    assert report['planOnly'] and report['spaceAvailable'] and report['entriesAvailable']
    assert report['backupId'] == job and report['checksum'] == metadata['checksum']
    assert files == {item.name: sha(item) for item in workspace.iterdir()}
    stage('restore')
    receipt = json.loads(run(*tool))
    for field in ('backupId', 'checksum', 'bytes', 'files', 'namedVolumes', 'requiredEntries', 'estimatedDiskBytes'):
        assert report[field] == receipt[field] == direct[field] == direct_plan[field]
    candidate = workspace / receipt['directory']
    assert candidate.parent == workspace and candidate.resolve() == candidate
    assert receipt == json.loads((candidate / 'verified.json').read_bytes())
    restored = candidate / 'volumes' / volume
    assert sha(restored / 'purchase.sqlite3') == before
    stage('xlsx')
    second = json.loads(docker('run', '--rm', *common, '--user', f'{account.pw_uid}:{account.pw_gid}',
                               '--mount', f'type=bind,src={restored},dst={TARGET}', IMAGE,
                               '-B', '-c', probe, 'read', str(first['identity'])))
    assert first == second and sha(original) == before
    stage('cleanup')
    assert docker('inspect', '--format', '{{.Id}}', container) == container
    assert docker('rm', '-f', container) == container
    assert docker('volume', 'rm', volume) == volume
    return dict(directBundle=True, directPlanReadOnly=True, directOrderMatched=True,
                registeredStorage=True, systemdBackup=True, namedVolume=True, resumed=True,
                sameDatabase=True, originalUnchanged=True, sqliteIntegrity=True, identicalOrder=True,
                exportedTwice=True, nonRootRestore=True, preflightMatched=True, noVirtualNic=True, files=receipt['files'],
                exportedPair=True, agentAccountPipe=True, unregisteredRejected=upgraded, nonRootImport=True, upgradedHelper=upgraded, testedPanel=False, productionDataUsed=False)


if __name__ == '__main__':
    try:
        print('WD_RESTORE_SUCCESS=' + json.dumps(main(), separators=(',', ':')), flush=True)
    except Exception as error:
        print('WD_RESTORE_FAILURE=' + json.dumps(dict(phase=phase, kind=type(error).__name__,
              line=sys.exc_info()[2].tb_next.tb_lineno, exitCode=getattr(error, 'returncode', None))), flush=True)
        sys.exit(1)
