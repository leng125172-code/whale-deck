"""Exercise installed read-only file transport with the Agent's service sandbox.

Run as Root inside an owned KVM installation. This checks the helper and its
inherited systemd restrictions; real BFF/RPC and page workflows are separate.
No product policy, account, content, or Agent unit is changed.
"""
from pathlib import Path
import hashlib
import json
import os
import re
import stat
import subprocess
import sys
import uuid


def run(arguments, *, input=None):
    result = subprocess.run(arguments, input=input, capture_output=True, timeout=90)
    assert result.returncode == 0, 'INSTALLED_FILE_ROOTS_COMMAND_FAILED'
    assert len(result.stdout) <= 65536, 'INSTALLED_FILE_ROOTS_OUTPUT_TOO_LARGE'
    return result.stdout


def snapshot(paths):
    result = {}
    for path in paths:
        info = path.lstat()
        assert stat.S_ISREG(info.st_mode) and info.st_uid == 0 and not info.st_mode & 0o022
        assert not path.is_symlink()
        result[str(path)] = [info.st_dev, info.st_ino, info.st_mode, info.st_uid,
                             info.st_gid, info.st_size, info.st_mtime_ns,
                             hashlib.sha256(path.read_bytes()).hexdigest()]
    return result


def main():
    assert os.geteuid() == 0 and len(sys.argv) == 1
    assert run(['systemd-detect-virt', '--vm']).strip() == b'kvm'
    unit = 'whaledeck-agent.service'
    run(['systemctl', 'is-active', '--quiet', unit])
    names = ['User', 'Group', 'SupplementaryGroups', 'WorkingDirectory',
             'NoNewPrivileges', 'AmbientCapabilities', 'CapabilityBoundingSet',
             'RestrictSUIDSGID', 'ProtectSystem', 'ProtectHome', 'PrivateTmp',
             'PrivateDevices', 'ProtectKernelTunables', 'ProtectKernelModules',
             'ProtectControlGroups', 'LockPersonality', 'RestrictAddressFamilies',
             'SystemCallArchitectures', 'ReadWritePaths']
    properties = {}
    for name in names:
        properties[name] = run(['systemctl', 'show', unit, '-p', name, '--value']).decode().strip()
    assert properties['User'] == 'whaledeck-agent' and properties['Group'] == 'whaledeck'
    assert properties['RestrictSUIDSGID'] == 'yes' and properties['ProtectSystem'] == 'strict'
    assert properties['NoNewPrivileges'] == 'no' and properties['AmbientCapabilities'] == ''
    pid = int(run(['systemctl', 'show', unit, '-p', 'MainPID', '--value']).strip())
    status = Path('/proc', str(pid), 'status').read_text()
    assert re.search(r'^NoNewPrivs:\s+0$', status, re.M)
    paths = [Path('/etc/whaledeck') / name for name in
             ['managed-paths.json', 'file-roots.json', 'file-backups.json', 'resources.json']]
    paths += [Path('/etc/systemd/system') / unit, Path('/usr/local/libexec/whaledeck-privileged')]
    before = snapshot(paths)
    registry = json.loads(Path('/etc/whaledeck/file-roots.json').read_bytes())
    expected = {item['id']: {'id': item['id'], 'name': item['externalId'],
                            'actions': item['allowedActions']}
                for item in registry if item.get('type') == 'FileRoot'}
    assert expected and 'whaledeck.files.sites' in expected
    identifier = uuid.uuid4().hex
    command = ['systemd-run', '--quiet', '--wait', '--pipe', '--collect', '--service-type=exec',
               '--unit=whaledeck-qa-file-roots-' + identifier]
    command += ['--property=' + name + '=' + value for name, value in properties.items()]
    command += ['--property=RuntimeMaxSec=80', '--property=TimeoutStopSec=2',
                '--property=KillMode=control-group', '--property=LimitCORE=0',
                '--setenv=PATH=/usr/sbin:/usr/bin:/sbin:/bin', '--setenv=LANG=C.UTF-8',
                '/usr/bin/sudo', '-n', '/usr/local/libexec/whaledeck-privileged',
                'file-transport', 'roots', identifier]
    packets = [json.loads(line) for line in run(command, input=b'{}\n').splitlines()]
    assert len(packets) == 2 and packets[0].get('type') == 'driver'
    assert re.fullmatch(r'[a-f0-9]{32}', packets[0]['invocationId'])
    actual = packets[1]['roots']
    assert len(actual) == len(expected) and {item['id']: item for item in actual} == expected
    assert snapshot(paths) == before, 'INSTALLED_FILE_ROOTS_POLICY_CHANGED'
    print('QA_INSTALLED_FILE_ROOTS=' + json.dumps({
        'passed': True, 'rootCount': len(actual), 'actualAgentSandboxProperties': True,
        'agentRestrictSuidSgid': True, 'agentKernelNoNewPrivs': 0,
        'agentUnitHelperAndRootPoliciesUnchanged': True,
        'actualBffRpcOrWebsiteBusinessAccepted': False,
    }, separators=(',', ':')), flush=True)


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print('QA_INSTALLED_FILE_ROOTS_FAILED=' + json.dumps({'type': type(error).__name__}), flush=True)
        sys.exit(1)
