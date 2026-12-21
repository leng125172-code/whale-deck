"""Read-only website runtime acceptance in an owned headless KVM installation.

The only writes are this QA probe's private baseline and receipts. No registry,
publication, service, container, network, account or credential is changed.
"""
from pathlib import Path
import hashlib
import json
import os
import pwd
import grp
import re
import socket as sockets
import stat
import subprocess
import sys
import time

phase = 'entry'
observed_refusal_code = None


def startup_failure():
    """Attach only known Agent fields from this service invocation."""
    try:
        invocation = subprocess.run(
            ['systemctl', 'show', 'whaledeck-agent.service', '-p', 'InvocationID', '--value'],
            capture_output=True, check=True, timeout=3).stdout.strip()
        if not re.fullmatch(b'[0-9a-f]{32}', invocation):
            return None
        raw = subprocess.run([
            'journalctl', '--no-pager', '-b', '-u', 'whaledeck-agent.service',
            '_SYSTEMD_INVOCATION_ID=' + invocation.decode('ascii'),
            '--grep=WEBSITE_RUNTIME_REGISTRATION_DEFERRED', '-n', '1', '-o', 'cat'],
            capture_output=True, check=True, timeout=5).stdout
        if len(raw) > 16384 or b'WEBSITE_RUNTIME_REGISTRATION_DEFERRED' not in raw:
            return None
        props = json.loads(raw)['Properties']
        if (props['Stage'] not in ('registered-policy', 'private-state', 'runtime-creation', 'private-rpc')
                or props['Step'] not in ('registration', 'initialize', 'create-network', 'record-network',
                    'authorize-create', 'create-container', 'record-container', 'authorize-start',
                    'start-container', 'verify-container', 'record-ready')
                or props['Kind'] not in ('Cancelled', 'Timeout', 'Denied', 'IO', 'InvalidData',
                                         'Process', 'InvalidInput', 'Rejected')
                or type(props['ElapsedMilliseconds']) is not int
                or not 0 <= props['ElapsedMilliseconds'] <= 86400000):
            return None
        return {key: props[key] for key in ('Stage', 'Step', 'Kind', 'ElapsedMilliseconds')}
    except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError, RecursionError):
        return None


def run(arguments, *, expected=0):
    result = subprocess.run(arguments, capture_output=True, timeout=50)
    assert result.returncode == expected, 'WEBSITE_INSTALLED_COMMAND_REFUSED'
    return result.stdout


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def private_snapshot(root, uid, gid):
    result = {}
    for path in [root, *sorted(root.rglob('*'))]:
        info = path.lstat()
        assert not path.is_symlink() and info.st_uid == uid and info.st_gid == gid
        if path.is_dir():
            assert stat.S_IMODE(info.st_mode) == 0o700
        else:
            assert stat.S_ISREG(info.st_mode) and stat.S_IMODE(info.st_mode) == 0o600 and info.st_nlink == 1
            result[str(path.relative_to(root))] = digest(path)
    return result


def wait_agent_listener(root):
    # Type=simple is active before Kestrel binds. A persisted runtime receipt can
    # also precede this boot's Agent listener and the initial publication binding.
    deadline = time.monotonic() + 60
    while True:
        try:
            if (root / 'binding.json').exists():
                with sockets.socket(sockets.AF_UNIX, sockets.SOCK_STREAM) as client:
                    client.settimeout(.5)
                    client.connect('/run/whaledeck/agent.sock')
                return
        except OSError:
            pass
        assert time.monotonic() < deadline, 'WEBSITE_AGENT_LISTENER_NOT_READY'
        time.sleep(.1)


def main():
    global phase, observed_refusal_code
    assert os.geteuid() == 0 and len(sys.argv) == 3
    mode, stage = sys.argv[1:]
    assert mode in ('online', 'offline') and stage in ('first', 'rerun', 'reboot')
    assert run(['systemd-detect-virt', '--vm']).strip() == b'kvm'
    assert subprocess.run(['systemctl', 'is-active', '--quiet', 'display-manager']).returncode != 0
    if mode == 'offline':
        assert not run(['ip', 'route', 'show', 'default']).strip()
        assert not any((path / 'device').exists() for path in Path('/sys/class/net').iterdir())
    root = Path('/var/lib/whaledeck-agent/sites')
    phase = 'runtime-receipt'
    receipt_file = root / 'runtime-receipt.json'
    deadline = time.monotonic() + 60
    while not receipt_file.exists():
        assert time.monotonic() < deadline, 'WEBSITE_INSTALLED_RECEIPT_MISSING'
        time.sleep(.2)
    account = pwd.getpwnam('whaledeck-agent')
    gid = grp.getgrnam('whaledeck').gr_gid
    assert account.pw_uid > 0 and account.pw_gid == gid > 0
    profile = Path('/etc/whaledeck/site-runtime.json')
    phase = 'root-policy-and-nss'
    info = profile.lstat()
    assert stat.S_ISREG(info.st_mode) and info.st_uid == 0 and info.st_gid == gid and info.st_nlink == 1 and stat.S_IMODE(info.st_mode) == 0o640
    policy = json.loads(profile.read_bytes())
    assert policy['schemaVersion'] == 1 and policy['enabled'] is True
    assert policy['runtimeUser'] == f'{account.pw_uid}:{gid}'
    assert policy['allocation'] == [{'address': '127.0.0.1', 'port': 19087}]
    receipt = json.loads(receipt_file.read_bytes())
    assert receipt['Outcome'] == 'Ready' and receipt['ResourceId'] == policy['resourceId'] == 'whaledeck.sites'
    assert receipt['OperationId'].replace('-', '') == policy['operationId']
    container = json.loads(run(['docker', 'inspect', receipt['ContainerId']]))[0]
    phase = 'native-container'
    assert container['Id'] == receipt['ContainerId'] and container['Image'] == policy['imageId']
    assert container['State']['Running'] and not container['State']['Restarting'] and not container['State']['OOMKilled'] and container['State']['Pid'] > 0
    config, host = container['Config'], container['HostConfig']
    assert config['User'] == policy['runtimeUser'] and config['Labels']['io.whaledeck.protected'] == 'true'
    assert config['Labels']['io.whaledeck.site-host.resource'] == policy['resourceId']
    assert config['Labels']['io.whaledeck.site-host.provision'] == policy['operationId']
    assert len(config['Labels']['io.whaledeck.site-host.content']) == 64
    assert config['Entrypoint'] == ['/bin/sh'] and config['Cmd'] == ['/runtime/run-nginx.sh', '--managed-runtime']
    assert host['ReadonlyRootfs'] and not host['Privileged'] and host['CapDrop'] == ['ALL'] and not host['CapAdd'] and not host['Devices']
    assert any(value in ('no-new-privileges', 'no-new-privileges=true') for value in host['SecurityOpt'])
    assert (host['Memory'], host['NanoCpus'], host['PidsLimit']) == (128*1024**2, 500000000, 64)
    assert host['RestartPolicy']['Name'] == 'unless-stopped'
    assert host['PortBindings'] == {'20000/tcp': [{'HostIp': '127.0.0.1', 'HostPort': '19087'}]}
    network = json.loads(run(['docker', 'network', 'inspect', receipt['NetworkId']]))[0]
    phase = 'native-network'
    assert network['Id'] == receipt['NetworkId'] and network['Driver'] == 'bridge'
    assert set(network['Containers']) == {container['Id']}
    assert network['Labels']['io.whaledeck.site-host.provision'] == policy['operationId']
    assert network['Options']['com.docker.network.bridge.enable_icc'] == 'false'
    managed = json.loads(Path('/etc/whaledeck/managed-paths.json').read_bytes())['dataRoot']
    phase = 'native-mounted-source'
    content = Path(managed) / 'sites'
    mounts = {item['Destination']: item for item in container['Mounts']}
    assert set(mounts) == {'/runtime', '/srv/whaledeck/sites'}
    assert host['Tmpfs'] == {'/tmp': 'rw,noexec,nosuid,size=16m,mode=1777'}
    assert mounts['/runtime']['Source'] == str(root) and not mounts['/runtime']['RW']
    assert mounts['/srv/whaledeck/sites']['Source'] == str(content) and not mounts['/srv/whaledeck/sites']['RW']
    current = content.stat()
    mounted = run(['docker', 'exec', container['Id'], '/bin/busybox', 'stat', '-c', '%d:%i:%u:%g:%a', '/srv/whaledeck/sites']).decode().strip()
    assert mounted == f'{current.st_dev}:{current.st_ino}:{current.st_uid}:{current.st_gid}:{stat.S_IMODE(current.st_mode):o}'
    run(['docker', 'exec', container['Id'], '/usr/sbin/nginx', '-t', '-c', '/runtime/current.conf'])
    metadata = json.loads((Path('/var/lib/docker/containers') / container['Id'] / 'config.v2.json').read_bytes())
    assert metadata['HasBeenManuallyStopped'] is False
    for name in ('whaledeck-api', 'whaledeck-worker'):
        component = json.loads(run(['docker', 'inspect', name]))[0]
        values = dict(item.split('=', 1) for item in component['Config']['Env'] if '=' in item)
        assert values['Websites__Enabled'] == 'true'
    command = Path('/usr/local/libexec/whaledeck-site-runtime.py')
    phase = 'installed-operator'
    info = command.lstat()
    assert stat.S_ISREG(info.st_mode) and info.st_uid == info.st_gid == 0 and info.st_nlink == 1 and stat.S_IMODE(info.st_mode) == 0o750
    checkout = Path('/data/GitRepos/whale-deck')
    revision = run(['git', '--no-optional-locks', '-C', str(checkout), 'rev-parse', 'HEAD']).decode().strip()
    assert json.loads(run(['/opt/whaledeck-agent/WhaleDeck.Agent', '--build-info']))['sourceRevision'] == revision
    assert command.read_bytes() == run(['git', '--no-optional-locks', '-C', str(checkout), 'show', revision+':deploy/host/whaledeck-site-runtime.py'])
    phase = 'agent-listener'
    wait_agent_listener(root)
    before = private_snapshot(root, account.pw_uid, gid)
    socket = Path('/run/whaledeck/agent.sock').stat()
    deadline = time.monotonic() + 60
    busy_responses = 0
    while True:
        phase = 'running-plan-response'
        refusal = json.loads(run(['python3', '-I', str(command), 'plan'], expected=1))
        code = refusal.get('Code')
        observed_refusal_code = code if isinstance(code, str) and re.fullmatch('[A-Z_]{1,100}', code) else None
        assert code in ('SITE_RUNTIME_IDENTITY_UNSAFE', 'SITE_PUBLICATION_BUSY'), 'WEBSITE_OPERATOR_RESPONSE_CODE_UNEXPECTED'
        phase = 'running-plan-socket'
        after = Path('/run/whaledeck/agent.sock').stat()
        assert (socket.st_dev, socket.st_ino) == (after.st_dev, after.st_ino), 'WEBSITE_OPERATOR_SOCKET_CHANGED'
        phase = 'running-plan-private-files'
        assert private_snapshot(root, account.pw_uid, gid) == before, 'WEBSITE_OPERATOR_PRIVATE_FILES_CHANGED'
        if code == 'SITE_RUNTIME_IDENTITY_UNSAFE':
            break
        # Startup verification holds the publication lock. Busy alone never
        # passes: every attempt must remain read-only and the final code must
        # prove the registered container is already running, within the budget.
        busy_responses += 1
        assert time.monotonic() < deadline, 'WEBSITE_OPERATOR_STARTUP_BUSY_TIMEOUT'
        time.sleep(.1)
    protected = {str(path): digest(path) for path in [profile, Path('/etc/whaledeck/resources.json'),
        Path('/etc/whaledeck/file-roots.json'), Path('/etc/whaledeck/managed-paths.json')]}
    invariant = {'mode': mode, 'source': revision, 'containerId': container['Id'], 'networkId': network['Id'],
                 'imageId': container['Image'], 'runtimeUser': policy['runtimeUser'], 'protectedFiles': protected,
                 'privateFiles': before, 'operatorSha256': digest(command)}
    proof_root = Path('/var/lib/whaledeck-qa-website-runtime')
    phase = 'persistent-baseline'
    baseline = proof_root / 'first.json'
    if stage == 'first':
        assert not proof_root.exists()
        proof_root.mkdir(mode=0o700)
        baseline.write_text(json.dumps(invariant, sort_keys=True)+'\n')
        baseline.chmod(0o600)
    else:
        assert json.loads(baseline.read_bytes()) == invariant
    result = {'stage': stage, **invariant, 'nonrootActualNss': True, 'readonlyNativeMountedDirectory': True,
              'nativeNginxTest': True, 'runningPlanRefusedWithoutMutation': True, 'cliKeptExistingSocket': True,
              'configuredMemoryBytes': host['Memory'], 'configuredNanoCpus': host['NanoCpus'],
              'unchangedRuntimeAndRegistration': True, 'manualStopFlagFalse': True,
              'agentListenerConnected': True,
              'operatorBusyResponses': busy_responses,
              'wholeWebsiteBusinessAccepted': False}
    (proof_root / (stage+'-receipt.json')).write_text(json.dumps(result, sort_keys=True)+'\n')
    print('WHALEDECK_INSTALLED_WEBSITE_RUNTIME='+json.dumps(result, separators=(',', ':')), flush=True)


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        result = {'phase': phase, 'type': type(error).__name__, 'operatorCode': observed_refusal_code}
        if isinstance(error, AssertionError) and re.fullmatch('[A-Z_]{1,100}', str(error)):
            result['check'] = str(error)
        if phase == 'runtime-receipt' and (failure := startup_failure()):
            result['agentFailure'] = failure
        print('WHALEDECK_INSTALLED_WEBSITE_RUNTIME_FAILED='+json.dumps(result), flush=True)
        sys.exit(1)
