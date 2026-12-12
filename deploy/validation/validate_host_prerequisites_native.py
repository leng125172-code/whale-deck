#!/usr/bin/env python3
"""Component acceptance on a disposable, clean, no-NIC Ubuntu 26.04 KVM guest.

This runs the actual installer guard and resource reader, not a full deployment.
The caller supplies a read-only snapshot of committed installer sources.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile


def run(args):
    return subprocess.run(args, capture_output=True, text=True, timeout=30)


def snapshot(paths):
    result = {}
    for path in paths:
        if path.exists():
            info = path.stat()
            result[str(path)] = [hashlib.sha256(path.read_bytes()).hexdigest(), info.st_ino, info.st_mtime_ns]
        else:
            result[str(path)] = None
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--processors', type=int, choices=(2, 8), required=True)
    args = parser.parse_args()
    assert os.geteuid() == 0 and os.cpu_count() == args.processors
    assert run(['systemd-detect-virt', '--vm']).stdout.strip() == 'kvm'
    assert {p.name for p in Path('/sys/class/net').iterdir()} == {'lo'}
    assert not run(['ip', 'route', 'show', 'default']).stdout.strip()
    assert 'ID=ubuntu\n' in Path('/etc/os-release').read_text()
    assert 'VERSION_ID="26.04"' in Path('/etc/os-release').read_text()
    assert shutil.which('docker') is None
    source = args.source.resolve(strict=True)
    helper = source / 'deploy/install/validate-host.py'
    import importlib.util
    spec = importlib.util.spec_from_file_location('native_host_prerequisites', helper)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
    protected = [Path('/etc/docker/daemon.json'), Path('/etc/whaledeck/managed-paths.json'),
                 Path('/etc/database-platform/storage-layout.json'),
                 Path('/etc/systemd/system/docker.service'), Path('/etc/systemd/system/whaledeck-agent.service')]
    before = snapshot(protected)
    with tempfile.TemporaryDirectory(prefix='whaledeck-host-prereq-qa.') as directory:
        work = Path(directory)
        absent = work / 'must-remain-absent'
        command = ['python3', '-B', '-I', str(helper), '--database-repository']
        default = run([*command, str(absent)])
        if args.processors == 2:
            assert default.returncode == 1 and default.stderr.strip() == 'HOST_CONTAINER_CPU_LIMIT_EXCEEDS_HOST'
            assert default.stdout == ''
        else:
            assert default.returncode == 0, default.stderr
            value = json.loads(default.stdout)
            assert value['logicalProcessors'] == 8 and value['largestConfiguredCpuLimit'] == '8'
            assert value['databaseLimitSource'] == value['identityLimitSource'] == 'bundled-defaults'
        assert not absent.exists()
        custom = work / 'custom'; (custom / 'authentik').mkdir(parents=True)
        for path, defaults in [(custom, module.DATABASE), (custom / 'authentik', module.IDENTITY)]:
            target = path / '.env'
            target.write_text('SYNTHETIC_PRIVATE=must-never-appear-in-the-report\n' + ''.join(
                f'{name}_CPU_LIMIT=2\n{name}_MEMORY_LIMIT=1g\n' for name in defaults))
            target.chmod(0o600)
        settings = [custom / '.env', custom / 'authentik/.env']
        original = snapshot(settings)
        selected = run([*command, str(custom)])
        assert selected.returncode == 0, selected.stderr
        value = json.loads(selected.stdout)
        assert 'must-never-appear-in-the-report' not in selected.stdout + selected.stderr
        assert value['largestConfiguredCpuLimit'] == '2'
        assert value['databaseLimitSource'] == value['identityLimitSource'] == 'existing-private-settings'
        assert value['memoryCeilingsAreReservations'] is False and value['minimumMemoryEstablished'] is False
        assert value['dockerLogicalProcessors'] is None
        assert snapshot(settings) == original
        # Source the actual shell function. The sentinel represents the next
        # package/credential mutation boundary and must remain absent on refusal.
        shell = work / 'guard.sh'
        shell.write_text('''set -Eeuo pipefail
source "$1/deploy/install/release-install.sh"
installer_root=$1; database_dir=$2; prepare_only=false; dependencies_only=false
log() { :; }
fail() { printf '%s\\n' "$1" >&2; exit 1; }
validate_host_requirements
printf admitted > "$3"
''')
        marker = work / 'mutation-intent'
        guarded = run(['bash', str(shell), str(source), str(absent), str(marker)])
        if args.processors == 2:
            assert guarded.returncode == 1 and not marker.exists()
            assert 'HOST_CONTAINER_CPU_LIMIT_EXCEEDS_HOST' in guarded.stderr
        else:
            assert guarded.returncode == 0 and marker.read_text() == 'admitted'
            marker.unlink()
        custom_guard = run(['bash', str(shell), str(source), str(custom), str(marker)])
        assert custom_guard.returncode == 0 and marker.read_text() == 'admitted'
        assert snapshot(settings) == original and not absent.exists()
    assert snapshot(protected) == before
    print(json.dumps(dict(schemaVersion=1, component='host-prerequisites', logicalProcessors=args.processors,
        defaultLimitsAccepted=args.processors == 8, customTwoCpuLimitsAccepted=True,
        actualInstallerGuardTested=True, defaultRefusalBeforeMutation=args.processors == 2,
        privateBytesInodesAndMtimesPreserved=True, protectedConfigurationUnchanged=True,
        noVirtualNetworkInterface=True, noDockerInstalledOrStarted=True,
        memoryTotalBytes=value['memoryTotalBytes'], configuredMemoryCeilingsBytes=value['configuredMemoryCeilingsBytes'],
        memoryMinimumEstablished=False, fullStackInstallationProven=False), separators=(',', ':')))


if __name__ == '__main__':
    main()
