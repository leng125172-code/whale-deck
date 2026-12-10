#!/usr/bin/env python3
"""Verify managed-parent DAC using an unrelated UID in an isolated container."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import subprocess


ROOT = Path(__file__).resolve().parents[2]


def verify(image, output):
    if os.getuid() == 0 or os.getgid() == 0 or not re.fullmatch(r'sha256:[a-f0-9]{64}', image):
        raise ValueError('Use an unprivileged owner and a complete existing local image ID')
    output.mkdir(mode=0o700)
    data = output / 'data'
    data.mkdir()
    data.chmod(0o755)
    parent = data / 'WhaleDeck'
    apps = parent / 'apps'
    apps.mkdir(parents=True)
    parent.chmod(0o700)
    apps.chmod(0o750)
    private = apps / 'private-sentinel'
    private.write_bytes(b'private data remains private')
    private.chmod(0o600)
    before = private.stat()
    script = ROOT / 'deploy/host/prepare-managed-applications.py'
    module = runpy.run_path(str(script))
    probe_uid = 65534 if os.getuid() != 65534 else 65533
    code = r'''
import json,os
parent='/qa/WhaleDeck'
try:os.listdir(parent);listed=True
except PermissionError:listed=False
print(json.dumps({'uid':os.getuid(),'search':os.access(parent,os.X_OK),
 'read':os.access(parent,os.R_OK),'write':os.access(parent,os.W_OK),'listable':listed,
 'privateFileReadable':os.access(parent+'/apps/private-sentinel',os.R_OK)}))
'''

    def probe():
        result = subprocess.run(['docker', 'run', '--rm', '--pull', 'never', '--network', 'none',
            '--read-only', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true',
            '--memory', '64m', '--pids-limit', '16', '--user', f'{probe_uid}:{os.getgid()}',
            '--mount', f'type=bind,src={data},dst=/qa', '--entrypoint', 'python', image, '-c', code],
            capture_output=True, check=True, text=True, timeout=60)
        return json.loads(result.stdout)

    first = probe()
    if first != {'uid': probe_uid, 'search': False, 'read': False, 'write': False,
                 'listable': False, 'privateFileReadable': False}:
        raise RuntimeError('The legacy private-parent failure was not reproduced')
    fd = os.open(data, module['DIRECTORY'])
    try:
        prepared = module['prepare'](fd, os.getuid(), os.getgid(), expected_owner=os.getuid())
    finally:
        os.close(fd)
    second = probe()
    if second != {**first, 'search': True}:
        raise RuntimeError('The repaired parent granted more or less than group search')
    after = private.stat()
    if private.read_bytes() != b'private data remains private' or (
            before.st_ino, before.st_mtime_ns, before.st_mode, before.st_uid, before.st_gid) != (
            after.st_ino, after.st_mtime_ns, after.st_mode, after.st_uid, after.st_gid):
        raise RuntimeError('The parent repair changed retained private data')
    proof = {'passed': True, 'before': first, 'after': second, 'preparation': prepared,
             'nonOwnerServiceGroupMemberActuallyTested': True, 'parentSearchOnlyGranted': True,
             'parentReadWriteAndListingStillDenied': True, 'privateDataUnchangedAndUnreadable': True,
             'privilegedHostOperationsUsed': False, 'productionDataRead': False,
             'installedWorkstationPassed': False,
             'sourceSha256': {str(path.relative_to(ROOT)): hashlib.sha256(path.read_bytes()).hexdigest()
                              for path in [script, Path(__file__)]}}
    (output / 'receipt.json').write_text(json.dumps(proof, indent=2) + '\n')
    return proof


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    result = verify(args.image, args.output.absolute())
    print(json.dumps({'passed': result['passed'], 'receipt': str(args.output / 'receipt.json')}))


if __name__ == '__main__':
    main()
