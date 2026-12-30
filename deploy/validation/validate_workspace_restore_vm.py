"""Run the restore guest against a pinned Ubuntu cloud image using a disposable overlay."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import signal
import tempfile
import time
import uuid


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def run(*args, **kwargs):
    subprocess.run(args, check=True, timeout=120, stdout=subprocess.DEVNULL, **kwargs)


def check(args, root):
    assert digest(args.base) == args.sha256
    uid = uuid.uuid4()
    seed = root / 'seed'
    seed.mkdir()
    (seed / 'meta-data').write_text('instance-id: restore-' + str(uid) + '\n')
    # The guest has no NIC. Do not wait for DHCP on a nonexistent interface.
    (seed / 'network-config').write_text('version: 2\nethernets: {}\n')
    (seed / 'user-data').write_text('''#!/bin/sh
# Keep the proof stream separate from the boot console and serial-getty.
exec >/dev/ttyS1 2>&1
trap 'echo WD_EXIT $?; sync; sleep 2; poweroff -f' EXIT
echo WD_STAGE mount
set -eu
mkdir /probe
mount -o ro,nodev,nosuid,noexec /dev/disk/by-label/WDRESTORE /probe
cd /probe
echo WD_STAGE hash
sha256sum --quiet -c checksums
echo WD_STAGE run
python3 -Bu workspace_restore_guest.py
''')
    probe = root / 'probe'
    probe.mkdir()
    (probe / 'run-id').write_text(str(uid))
    if args.power_cut:
        (probe / 'power-cut').touch()
        if args.partial_file:
            (probe / 'partial-file').touch()
        if args.cleanup_cut:
            (probe / 'cleanup-cut').touch()
    here = Path(__file__).resolve().parent
    for item in ['workspace_restore_guest.py', 'validate_development_archives_native.py']:
        shutil.copyfile(here / item, probe / item)
    for name in ['files', 'development-storage', 'development-project-quota', 'development-lifecycle',
                 'file-tree', 'tree-archive', 'development-archives']:
        item = 'whaledeck-' + name + '.py'
        shutil.copyfile(here.parent / 'host' / item, probe / item)
    if args.rpc_dir:
        assert not args.power_cut
        for folder, binary in [('agent', 'WhaleDeck.Agent'), ('client', 'DevelopmentRestoreRpcProbe')]:
            source = args.rpc_dir / folder / binary
            assert source.is_file() and not source.is_symlink() and source.stat().st_uid == os.getuid()
            shutil.copyfile(source, probe / binary)
    if not args.power_cut:
        shutil.copyfile(here / 'workspace_restore_rpc_guest.py', probe / 'workspace_restore_rpc_guest.py')
        shutil.copyfile(here / 'validate_development_archive_helper_native.py', probe / 'validate_development_archive_helper_native.py')
        shutil.copyfile(here / 'workspace_restore_scheduler_guest.py', probe / 'workspace_restore_scheduler_guest.py')
        for item in ('whaledeck-privileged', 'whaledeck-development-quota-guard.py', 'whaledeck-managed-paths.py'):
            shutil.copyfile(here.parent / 'host' / item, probe / item)
        for suffix in ('control', 'operations', 'transport', 'guard'):
            item = 'whaledeck-development-archive-' + suffix + '.py'
            shutil.copyfile(here.parent / 'host' / item, probe / item)
    for module in probe.glob('*.py'):
        compile(module.read_bytes(), module.name, 'exec')
    inputs = {file.name: digest(file) for file in sorted(probe.iterdir())}
    (probe / 'checksums').write_text(''.join(f'{sha}  {name}\n' for name, sha in inputs.items()))
    # Normalize ISO ownership and modes. With -R, umask 077 makes the probe
    # unreadable to the constrained guest worker (no DAC override).
    for folder, label in [(seed, 'cidata'), (probe, 'WDRESTORE')]:
        run('genisoimage', '-quiet', '-V', label, '-J', '-r', '-o', root / (folder.name + '.iso'), folder)
    for name, identifier in [('runtime', uid), ('backup', uuid.uuid5(uid, 'backup'))]:
        disk = root / name
        with disk.open('xb') as stream:
            stream.truncate(4 * 1024**3)
        run('mkfs.ext4', '-q', '-m', '0', '-U', str(identifier), '-O', 'project,quota', '-E',
            'quotatype=prjquota,nodiscard', disk)
    cut = None
    if args.power_cut:
        cut = boot(args, root, uid, 'cut')
        point = 'during cancellation' if args.cleanup_cut else 'before restore acknowledgement'
        print('Interrupted guest', point, cut['boot'], flush=True)
        script = seed / 'user-data'
        script.write_text(script.read_text().replace('guest.py', 'guest.py ' + cut['sha256']))
        (root / 'seed.iso').unlink()
        run('genisoimage', '-quiet', '-V', 'cidata', '-J', '-r', '-o', root / 'seed.iso', seed)
        (root / 'os.qcow2').unlink()
    record = boot(args, root, uid, 'recover' if cut else 'normal')
    assert record['cancelCleanupResumed'] is True
    if not cut:
        assert record['agentRpcPassed'] == bool(args.rpc_dir)
        assert record['transportRetainedPrefixBytes'] == 37
        assert record['restoreRemovalPassed'] is True
        assert record['schedulerPassed'] is True and record['restoreObserverPassed'] is True
    if cut:
        assert record['boot'] != cut['boot'] and record['journal'] == cut['sha256']
    if args.cleanup_cut:
        assert record['cleanupRestarted'] is True and record['unauthorizedCleanupDenied'] is True
    elif cut:
        assert record['managedRelease'] is True
        assert record['taskStates'] == ['Pending', 'Interrupted', 'Succeeded']
        assert record['replayUnchanged'] is True and record['sameInode'] is True
        if args.partial_file:
            assert record['interruptedBytes'] == 65536 + 137
            assert record['interruptedBytes'] + record['resumedBytes'] == 256 * 4097
        else:
            assert record['interruptedBytes'] == 256 * 4097 and record['resumedBytes'] == 0
    assert digest(args.base) == args.sha256
    return dict(baseSha256=args.sha256, inputs=inputs, guest=record, powerCut=cut)


def boot(args, root, uid, mode):
    serial = root / (mode + '.log')
    run(args.qemu_img, 'create', '-q', '-f', 'qcow2', '-F', 'qcow2', '-b', args.base.resolve(), root / 'os.qcow2', '8G')
    cmd = [args.qemu, '-accel', 'kvm', '-cpu', 'host', '-smp', '2', '-m', '3072',
           '-uuid', str(uid), '-display', 'none', '-vga', 'none', '-serial', 'null',
           '-serial', f'file:{serial.name}', '-monitor', 'none',
           '-nic', 'none', '-no-reboot', '-drive', 'file=os.qcow2,if=none,id=osdisk,format=qcow2',
           '-device', 'virtio-blk-pci,drive=osdisk,bootindex=1',
           '-drive', 'file=backup,if=virtio,format=raw', '-drive', 'file=runtime,if=none,id=rt,format=raw',
           '-device', 'nvme,drive=rt,serial=wdrestore', '-drive', 'file=seed.iso,media=cdrom,readonly=on,format=raw',
           '-drive', 'file=probe.iso,media=cdrom,readonly=on,format=raw']
    if args.firmware:
        cmd.extend(['-L', args.firmware / 'qemu', '-bios', args.firmware / 'seabios/bios-256k.bin'])
    print('Starting isolated guest', uid, flush=True)
    with subprocess.Popen(cmd, cwd=root, stdin=subprocess.DEVNULL) as vm:
        try:
            deadline = time.monotonic() + 420
            while vm.poll() is None:
                if time.monotonic() > deadline:
                    raise TimeoutError(mode)
                if mode == 'cut' and serial.exists():
                    for line in serial.read_text(errors='replace').splitlines():
                        if line.startswith('WD_CUT_READY ') and line.endswith(' END'):
                            _, run_id, boot_id, sha, _ = line.split()
                            assert run_id == str(uid) and str(uuid.UUID(boot_id)) == boot_id
                            assert len(sha) == 64 and bytes.fromhex(sha).hex() == sha
                            vm.kill()
                            assert vm.wait(timeout=30) == -signal.SIGKILL
                            return dict(boot=boot_id, sha256=sha)
                time.sleep(0.3)
        finally:
            if vm.poll() is None:
                vm.kill()
    lines = serial.read_text(errors='replace').splitlines()
    records = [json.loads(line.split('WD_RESTORE_OK ', 1)[1]) for line in lines if 'WD_RESTORE_OK {' in line]
    if not records or mode == 'cut' or vm.returncode != 0 or 'WD_EXIT 0' not in lines:
        for line in lines:
            if 'WD_STAGE' in line or 'WD_EXIT' in line or 'WD_ERROR' in line:
                print(line[line.index('WD_'):][:140])
            elif line.startswith(('sha256sum:', 'python3:', 'ValueError:', 'TypeError:', 'KeyError:', 'ImportError:', '  File "/probe/', 'AssertionError', 'RuntimeError', 'PermissionError', 'OSError',
                                'FileNotFoundError', 'QuotaError', 'Rejected', 'mount:', 'ModuleNotFoundError')):
                print(line[:180])
        raise RuntimeError('Guest did not confirm recovery')
    assert len(records) == 1 and records[0]['run'] == str(uid)
    for key in ['noNic', 'unmounted', 'sourceUnchanged', 'kernelQuotaDenied', 'retryVerified',
                'killedCopyCleaned', 'quotaReleased']:
        assert records[0][key] is True
    assert records[0]['entries'] == 5 and records[0]['totalBytes'] == 256 * 4097 + len(b'qa-only')
    return records[0]


if __name__ == '__main__':
    if not __debug__ or os.geteuid() == 0:
        raise SystemExit('Requires an unprivileged host account and assertions')
    parser = argparse.ArgumentParser()
    parser.add_argument('base', type=Path)
    parser.add_argument('sha256')
    parser.add_argument('--qemu', default='qemu-system-x86_64')
    parser.add_argument('--qemu-img', default='qemu-img')
    parser.add_argument('--firmware', type=Path)
    parser.add_argument('--rpc-dir', type=Path, help='Single-file linux-x64 publications in agent/ and client/')
    parser.add_argument('--power-cut', action='store_true')
    phase = parser.add_mutually_exclusive_group()
    phase.add_argument('--partial-file', action='store_true')
    phase.add_argument('--cleanup-cut', action='store_true', help='Power off after the first cancelled file is unlinked')
    options = parser.parse_args()
    if (options.partial_file or options.cleanup_cut) and not options.power_cut:
        parser.error('Interruption point requires --power-cut')
    with tempfile.TemporaryDirectory(prefix='wd-restore-') as name:
        proof = check(options, Path(name))
    assert not Path(name).exists()
    print(json.dumps(dict(proof, scratchRemoved=True)))
