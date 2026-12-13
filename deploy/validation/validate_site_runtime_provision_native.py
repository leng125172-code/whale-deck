#!/usr/bin/env python3
"""Validate owned site runtime creation and real loopback host ports, without sudo.

Uses only a supplied immutable local image and UUID-labelled containers/networks.
Includes real bind failure, post-network revocation, and a killed native helper.
This is component evidence, not an installed Agent/BFF/Vue or LAN acceptance.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import signal
import socket
import subprocess
import tempfile
import time
import uuid


def run(argv, timeout=60, check=True):
    result = subprocess.run(argv, capture_output=True, timeout=timeout, check=False)
    if len(result.stdout) + len(result.stderr) > 1024 * 1024:
        raise RuntimeError('Native control output budget exceeded.')
    if check and result.returncode:
        raise RuntimeError(f'Native control exited {result.returncode}: ' + result.stderr.decode(errors='replace')[:1600])
    return result


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def snapshot(root):
    return {str(path.relative_to(root)): sha(path) for path in root.rglob('*') if path.is_file()}


def child(argv, lab, name, env=None, timeout=300):
    with (lab / (name + '.log')).open('wb') as output:
        process = subprocess.Popen(argv, stdout=output, stderr=subprocess.STDOUT, env=env, start_new_session=True)
        start = time.monotonic()
        try:
            while process.poll() is None:
                if time.monotonic() - start > timeout or output.tell() > 8 * 1024 * 1024:
                    raise RuntimeError('Native child exceeded its original deadline or output budget.')
                time.sleep(.2)
            code = process.wait()
            (lab / (name + '-exit.json')).write_text(json.dumps({'pid': process.pid, 'actualWaitExitCode': code}) + '\n')
            if code:
                raise RuntimeError(f'Native {name} exited {code}; original log retained.')
            return code
        finally:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGKILL)
                process.wait(timeout=10)


def free_port_block():
    # Selection is only QA convenience. The actual product rechecks all ports and
    # Docker reserves them later. No collision is hidden by automatically retrying it.
    for _ in range(100):
        sockets = []
        try:
            first = socket.socket(); first.bind(('127.0.0.1', 0)); sockets.append(first)
            port = first.getsockname()[1]
            if port > 65530:
                continue
            for offset in range(4):
                for address in ['127.0.0.1', '127.0.0.2', '::1']:
                    if offset == 0 and address == '127.0.0.1':
                        continue
                    item = socket.socket(socket.AF_INET6 if ':' in address else socket.AF_INET)
                    sockets.append(item)
                    if ':' in address:
                        item.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
                    item.bind((address, port + offset))
            return port
        except OSError:
            pass
        finally:
            for item in sockets:
                item.close()
    raise RuntimeError('No private QA port block available.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True)
    parser.add_argument('--output-parent', required=True, type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', args.image) or not args.output_parent.is_dir() or os.geteuid() == 0:
        parser.error('Use a non-root owner, immutable existing image and existing private output parent.')
    assert shutil.disk_usage(args.output_parent).free > 20 * 1024**3
    assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', args.image]).stdout.decode().strip() == args.image
    repo = Path(__file__).resolve().parents[2]
    paths = ['src/WhaleDeck.Application/Sites/StaticSiteConfiguration.cs', 'src/WhaleDeck.Application/Sites/StaticSiteNginxConfiguration.cs',
        'src/WhaleDeck.Application/Sites/StaticSiteRuntimePlan.cs', 'src/WhaleDeck.Agent/WhaleDeck.Agent.csproj',
        'src/WhaleDeck.Agent/Services/ResourceRegistry.cs', 'src/WhaleDeck.Agent/Services/BoundedProcessRunner.cs',
        'src/WhaleDeck.Agent/Services/NativeImagePlatform.cs', 'deploy/sites/run-nginx.sh',
        'deploy/validation/SiteRuntimeProvisionProbe/Program.cs', 'deploy/validation/SiteRuntimeProvisionProbe/SiteRuntimeProvisionProbe.csproj',
        'tests/WhaleDeck.UnitTests/Agent/StaticSitePublicationTests.cs', 'tests/WhaleDeck.UnitTests/Agent/SiteRuntimeNetworkingTests.cs',
        'tests/WhaleDeck.UnitTests/Application/StaticSiteRuntimePlanTests.cs']
    paths += [str(path.relative_to(repo)) for path in sorted((repo / 'src/WhaleDeck.Agent/Sites').glob('*.cs'))]
    assert len(paths) == 21
    frozen = {name: sha(repo / name) for name in paths}; driver_sha = sha(Path(__file__).resolve())
    lab = Path(tempfile.mkdtemp(prefix='site-runtime-provision-native.', dir=args.output_parent.resolve()))
    (lab / 'driver.py').write_bytes(Path(__file__).read_bytes())
    for index, name in enumerate(paths):
        (lab / f'source-{index:02d}-{Path(name).name}').write_bytes((repo / name).read_bytes())
    (lab / 'source-manifest.json').write_text(json.dumps(frozen, indent=2) + '\n')
    token = uuid.uuid4().hex; operation = uuid.uuid4(); crash_operation = uuid.uuid4(); port = free_port_block()
    resources = []
    for key in ['main', 'guard', 'collision', 'revoked', 'crash']:
        root = lab / ('runtime, 静态 ' + key); root.mkdir(mode=0o700)
        resources.append({'Id': 'qa.site-' + key, 'Type': 'SiteHost', 'ExternalId': 'wd-qa-' + token[:16] + '-' + key,
            'ProtectionLevel': 'ControlPlane', 'Path': str(root), 'AllowedActions': ['site-runtime-create', 'site-publish']})
    (lab / 'resources.json').write_text(json.dumps(resources, ensure_ascii=False)); (lab / 'resources.json').chmod(0o600)
    print(json.dumps({'lab': str(lab), 'status': 'preparing', 'loopbackPort': port}), flush=True)
    evidence = {'scope': 'owned-runtime-and-real-loopback-host-publication-component-only', 'image': args.image,
        'sourceSha256': frozen, 'driverSha256': driver_sha, 'port': port, 'operation': str(operation), 'crashOperation': str(crash_operation),
        'installedAgentServiceAccepted': False, 'publicWebsiteCenterAccepted': False, 'wholeGoalComplete': False}
    project = repo / 'deploy/validation/SiteRuntimeProvisionProbe/SiteRuntimeProvisionProbe.csproj'
    probe = project.parent / 'bin/Release/net10.0/SiteRuntimeProvisionProbe.dll'
    def probe_args(mode, chosen_port, op):
        return ['dotnet', str(probe), mode, str(lab), args.image, f'{os.geteuid()}:{os.getegid()}', str(chosen_port), str(op)]
    try:
        evidence['buildExitCode'] = child(['dotnet', 'build', str(project), '-c', 'Release'], lab, 'build')
        evidence['exerciseExitCode'] = child(probe_args('exercise', port, operation), lab, 'exercise')
        scenarios = json.loads((lab / 'scenarios.json').read_text())
        assert len(scenarios['requests']) == 10 and len(scenarios['refusals']) == 7
        assert [r['Outcome'] for r in scenarios['receipts']] == ['Ready', 'Unknown', 'Unknown']
        # Kill the actual native helper after durable Ready, before it can reply to a caller.
        with (lab / 'hold.log').open('wb') as output:
            holder = subprocess.Popen(probe_args('hold', port + 3, crash_operation), stdout=output, stderr=subprocess.STDOUT, start_new_session=True)
            start = time.monotonic()
            try:
                while not (lab / 'hold-ready.json').exists():
                    assert holder.poll() is None, 'Original native helper ended before its durable readiness marker.'
                    assert time.monotonic() - start < 120, 'Original helper readiness deadline reached; no restart.'
                    time.sleep(.05)
                start_ticks = Path(f'/proc/{holder.pid}/stat').read_text().split()[21]
                assert holder.poll() is None
                os.killpg(holder.pid, signal.SIGKILL)
                killed = holder.wait(timeout=10); assert killed == -signal.SIGKILL
                evidence['actualKilledNativeHelper'] = {'pid': holder.pid, 'startTicks': start_ticks, 'actualWaitExitCode': killed}
            finally:
                if holder.poll() is None:
                    os.killpg(holder.pid, signal.SIGKILL); holder.wait(timeout=10)
        crash_root = Path(next(row['Path'] for row in resources if row['Id'] == 'qa.site-crash'))
        before = snapshot(crash_root)
        (lab / 'crash-root-before.json').write_text(json.dumps(before, indent=2) + '\n')
        evidence['recoverExitCode'] = child(probe_args('recover', port + 3, crash_operation), lab, 'recover')
        original = json.loads((lab / 'hold-ready.json').read_text()); recovered = json.loads((lab / 'recovered.json').read_text())
        after = snapshot(crash_root)
        (lab / 'crash-root-after.json').write_text(json.dumps(after, indent=2) + '\n')
        assert original == recovered and after == before
        evidence['actualProcessCrashReplaySameReceiptAndBytes'] = True
        all_logs = b''; access_count = 0; container_records = []
        for resource in resources:
            found = run(['docker', 'ps', '-aq', '--no-trunc', '--filter', 'label=io.whaledeck.site-host.resource=' + resource['Id'],
                '--filter', 'name=^/' + resource['ExternalId'] + '$']).stdout.decode().split()
            for cid in found:
                item = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
                assert item['Name'] == '/' + resource['ExternalId'] and item['Config']['Labels']['io.whaledeck.site-host.resource'] == resource['Id']
                assert item['Config']['Labels']['io.whaledeck.site-host.provision'] in [r['OperationId'].replace('-', '') for r in scenarios['receipts']] + [crash_operation.hex]
                logs = run(['docker', 'logs', cid]); (lab / (resource['Id'] + '.stdout.ndjson')).write_bytes(logs.stdout); (lab / (resource['Id'] + '.stderr.ndjson')).write_bytes(logs.stderr)
                for line in logs.stdout.splitlines():
                    row = json.loads(line); assert set(row) == {'site', 'status', 'bytes', 'seconds'}; access_count += 1
                for line in logs.stderr.splitlines():
                    row = json.loads(line); assert row == {'component': 'WhaleDeck.SiteHost', 'eventId': 1801, 'level': 'Error', 'category': 'nginx_diagnostic'}
                all_logs += logs.stdout + logs.stderr
                container_records.append({'id': cid, 'resource': resource['Id'], 'state': item['State']['Status'], 'networkMode': item['HostConfig']['NetworkMode']})
        for marker in [b'syntheticPrivate', b'query-marker', b'cookie-marker', b'synthetic-authorization-marker', b'synthetic-hidden-marker']:
            assert marker not in all_logs, marker
        assert access_count >= 10
        evidence.update(actualLoopbackIpv4Ipv6SamePortHttp=10, actualRefusals=7, accessRows=access_count,
            scenariosSha256=sha(lab / 'scenarios.json'), containers=container_records)
        assert {name: sha(repo / name) for name in paths} == frozen and sha(Path(__file__).resolve()) == driver_sha
        evidence['sourceUnchanged'] = True; evidence['status'] = 'passed'
    finally:
        removed_containers = []; removed_networks = []
        for resource in resources:
            found = run(['docker', 'ps', '-aq', '--no-trunc', '--filter', 'name=^/' + resource['ExternalId'] + '$']).stdout.decode().split()
            for cid in found:
                item = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
                if item['Config']['Labels'].get('io.whaledeck.site-host.resource') != resource['Id'] or item['Name'] != '/' + resource['ExternalId']:
                    raise RuntimeError('Refusing cleanup of non-owned QA container.')
                (lab / (resource['Id'] + '.cleanup-inspect.json')).write_text(json.dumps(item, indent=2) + '\n')
                logs = run(['docker', 'logs', cid], check=False)
                (lab / (resource['Id'] + '.cleanup-stdout.log')).write_bytes(logs.stdout)
                (lab / (resource['Id'] + '.cleanup-stderr.log')).write_bytes(logs.stderr)
                run(['docker', 'rm', '-f', cid]); removed_containers.append(cid)
            network = run(['docker', 'network', 'inspect', resource['ExternalId'] + '-network'], check=False)
            if network.returncode == 0:
                item = json.loads(network.stdout)[0]
                if item['Labels'].get('io.whaledeck.site-host.resource') != resource['Id'] or item['Name'] != resource['ExternalId'] + '-network':
                    raise RuntimeError('Refusing cleanup of non-owned QA network.')
                assert not item.get('Containers')
                run(['docker', 'network', 'rm', item['Id']]); removed_networks.append(item['Id'])
        evidence.update(removedExactContainers=removed_containers, removedExactNetworks=removed_networks)
        (lab / 'result.json').write_text(json.dumps(evidence, indent=2) + '\n')
    assert evidence.get('status') == 'passed'
    print(json.dumps({'lab': str(lab), 'status': 'passed', 'http': 10, 'refusals': 7,
        'actualHelperCrashReplayed': True, 'exactContainersRemoved': len(removed_containers), 'exactNetworksRemoved': len(removed_networks)}), flush=True)


if __name__ == '__main__':
    main()
