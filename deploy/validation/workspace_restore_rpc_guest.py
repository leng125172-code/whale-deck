"""Guest-only production Agent and Gateway smoke test. No network or host mounts."""
import contextlib
import json
import os
from pathlib import Path
import pwd
import re
import shutil
import subprocess
import time

HOME = Path('/run/wd-restore-rpc')
BIN = Path('/opt/wd-restore-rpc')
PROBE = Path('/probe')
UNIT = 'wd-restore-agent.service'
USER = 'wd-restore-agent'


def call(*args):
    subprocess.run(args, check=True, timeout=30, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def invoke(action, value):
    result = subprocess.run([str(BIN / 'DevelopmentRestoreRpcProbe'), action], input=json.dumps(value),
                            text=True, capture_output=True, timeout=110)
    if result.returncode and not (action == 'observe' and result.returncode == 3):
        print('WD_ERROR rpc', action, result.returncode, flush=True)
        for line in result.stderr.splitlines():
            if re.fullmatch(r'WD_RPC [a-zA-Z]{1,64}', line):
                print('WD_ERROR', line, flush=True)
    return result


@contextlib.contextmanager
def agent(run):
    from workspace_restore_scheduler_guest import guard
    guard(run)
    if not (PROBE / 'WhaleDeck.Agent').exists():
        yield None
        return
    HOME.mkdir(mode=0o750)
    call('useradd', '--system', '--user-group', '--no-create-home', '--shell', '/usr/sbin/nologin', USER)
    account = pwd.getpwnam(USER)
    assert account.pw_uid != 0 and account.pw_gid != 0
    os.chown(HOME, 0, account.pw_gid)
    HOME.chmod(0o750)  # The guest starts with umask 077.
    BIN.mkdir(mode=0o755)
    os.chown(BIN, 0, account.pw_gid)
    BIN.chmod(0o750)
    for binary in ('WhaleDeck.Agent', 'DevelopmentRestoreRpcProbe'):
        shutil.copyfile(PROBE / binary, BIN / binary)
        (BIN / binary).chmod(0o755)
    state = HOME / 'state'
    state.mkdir(mode=0o700)
    os.chown(state, account.pw_uid, account.pw_gid)
    bundle = Path('/var/lib/wd-restore-bundle')
    bundle.mkdir(mode=0o700)
    os.chown(bundle, account.pw_uid, account.pw_gid)
    key = HOME / 'key'
    policy = Path('/etc/sudoers.d/wd-restore-qa')
    with policy.open('x') as stream:
        for action in ('submit', 'run', 'recover', 'observe', 'cleanup', 'cancel', 'release'):
            stream.write(f'{USER} ALL=(root) NOPASSWD: /usr/local/libexec/whaledeck-privileged development-restore-{action} *\n')
    policy.chmod(0o440)
    try:
        with key.open('xb') as stream:
            os.fchmod(stream.fileno(), 0o640)
            os.fchown(stream.fileno(), 0, account.pw_gid)
            stream.write(os.urandom(32))
        call('runuser', '-u', USER, '--', 'test', '-x', str(BIN / 'WhaleDeck.Agent'))
        call('runuser', '-u', USER, '--', 'test', '-r', str(key))
        sock = state / 'agent.sock'
        call('systemd-run', '--quiet', '--unit=' + UNIT, '--property=User=' + USER, '--property=Group=' + USER,
             '--property=WorkingDirectory=' + str(state), '--setenv=HOME=' + str(state),
             '--setenv=DOTNET_BUNDLE_EXTRACT_BASE_DIR=' + str(bundle),
             '--setenv=Agent__SocketPath=' + str(sock), '--setenv=Agent__CapabilityKeyFile=' + str(key),
             '--setenv=Agent__MaintenanceStatusPath=' + str(state / 'maintenance/status.json'),
             '--setenv=Agent__OperationDirectory=' + str(state / 'operations'),
             '--setenv=Agent__PlanDirectory=' + str(state / 'plans'), str(BIN / 'WhaleDeck.Agent'))
        for _ in range(300):
            if sock.is_socket() and sock.stat().st_uid == account.pw_uid:
                break
            time.sleep(0.1)
        else:
            log = subprocess.run(['journalctl', '-u', UNIT, '-n', '60', '-o', 'cat'], timeout=8,
                                 capture_output=True, text=True)
            properties = subprocess.run(['systemctl', 'show', UNIT, '-p', 'Result', '-p', 'ExecMainStatus',
                                         '-p', 'ActiveState'], capture_output=True, text=True, timeout=8)
            for row in properties.stdout.splitlines():
                if re.fullmatch('[A-Za-z]+=[A-Za-z0-9_-]+', row):
                    print('WD_ERROR Agent', row, flush=True)
            for marker in ('Permission denied', 'Failed to load', 'No such file', 'ICU', 'Failed to create',
                           'Failed to map', 'libcoreclr', 'libhostpolicy', 'bundle', 'aborted', 'status=203/EXEC'):
                if marker.lower() in log.stdout.lower():
                    print('WD_ERROR Agent', marker, flush=True)
            for item in sorted(set(re.findall(r'\b[A-Za-z0-9.]{1,90}Exception\b', log.stdout)))[:8]:
                print('WD_ERROR Agent', item, flush=True)
            raise RuntimeError('Guest Agent socket unavailable')
        yield invoke
    finally:
        policy.unlink()
        key.unlink(missing_ok=True)
        call('systemctl', 'stop', UNIT)
