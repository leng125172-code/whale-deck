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


def verify_root_owned_registration(lab, probe, image):
    fixture = lab / 'root-owned-fixture'; fixture.mkdir(mode=0o755)
    for name in ['metadata', 'data/sites', 'alias-data', 'writable-data/sites']:
        (fixture / name).mkdir(parents=True, exist_ok=True, mode=0o755)
    (fixture / 'alias-data/sites').symlink_to('/fixture/data/sites', target_is_directory=True)
    def policy(data):
        return [{'id': 'whaledeck.files.sites', 'type': 'FileRoot', 'externalId': '网站文件', 'protectionLevel': 'Managed',
            'path': data + '/sites', 'ownerUid': 0, 'ownerGid': os.getegid(), 'allowedActions': ['files-stat', 'files-download', 'files-upload']}]
    for roots_name, profile_name, data in [('file-roots.json', 'managed-paths.json', '/fixture/data'),
            ('alias-roots.json', 'alias-managed.json', '/fixture/alias-data'), ('writable-roots.json', 'writable-managed.json', '/fixture/writable-data')]:
        (fixture / 'metadata' / roots_name).write_text(json.dumps(policy(data), ensure_ascii=False))
        (fixture / 'metadata' / profile_name).write_text(json.dumps({'schemaVersion': 1, 'dataRoot': data}))
    (fixture / 'metadata/wrong-owner.json').write_bytes((fixture / 'metadata/file-roots.json').read_bytes())
    installed = dict(schemaVersion=1, enabled=True, resourceId='whaledeck.sites', imageId='sha256:' + 'a' * 64,
        runtimeUser=f'{os.geteuid()}:{os.getegid()}', operationId=uuid.uuid4().hex,
        allocation=[dict(address='127.0.0.1', port=18981)], protectedListeners=[dict(address='::', port=18982)])
    (fixture / 'metadata/site-runtime.json').write_text(json.dumps(installed))
    (fixture / 'metadata/site-disabled.json').write_text(json.dumps(dict(schemaVersion=1, enabled=False)))
    variants = dict(schema=dict(schemaVersion=2), enabled=dict(enabled='true'), extra=dict(untrusted='x'),
        image=dict(imageId='nginx:latest'), operation=dict(operationId=str(uuid.uuid4())), user=dict(runtimeUser='0:0'),
        listener=dict(allocation=[dict(address='localhost', port=18981)]), protected=dict(protectedListeners=[dict(address='::', port=18981)]),
        empty=dict(allocation=[]), budget=dict(allocation=[dict(address='127.0.0.1', port=20000 + n) for n in range(129)]))
    for name, updates in variants.items():
        (fixture / f'metadata/site-{name}.json').write_text(json.dumps(installed | updates))
    (fixture / 'metadata/site-missing.json').write_text(json.dumps({k: v for k, v in installed.items() if k != 'allocation'}))
    (fixture / 'metadata/site-duplicate.json').write_text(json.dumps(installed)[:-1] + ',"enabled":true}')
    (fixture / 'metadata/site-invalid-json.json').write_text('{')
    for name in ['wrong-owner', 'writable']:
        (fixture / f'metadata/site-{name}.json').write_text(json.dumps(installed))
    (fixture / 'metadata/site-alias.json').symlink_to('/fixture/metadata/site-runtime.json')
    resource = dict(id='whaledeck.sites', type='SiteHost', externalId='whaledeck-sites', protectionLevel='ControlPlane',
        path='/fixture/state', allowedActions=['site-runtime-create', 'site-publish'])
    for name, values in [('site-resources', [resource]), ('site-null-resources', [None]),
            ('site-duplicate-resources', [resource, resource]), ('site-wrong-state-resources', [resource | dict(path='/fixture/data/sites')]),
            ('site-no-publish-resources', [resource | dict(allowedActions=['site-runtime-create'])])]:
        (fixture / ('metadata/' + name + '.json')).write_text(json.dumps(values))
    (fixture / 'data/sites/root-owned.txt').write_text('synthetic-root-owned-content\n')
    before = snapshot(fixture); token = uuid.uuid4().hex; records = []
    def container(role, user, arguments, *, writable=False, capabilities=False):
        command = ['docker', 'create', '--name', 'wd-site-content-' + token[:16] + '-' + role,
            '--label', 'whaledeck.qa.site-content-owner=' + token, '--network', 'none', '--read-only', '--user', user,
            '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges', '--pids-limit', '64', '--memory', '128m', '--cpus', '0.5',
            '--log-driver', 'local', '--log-opt', 'max-size=1m', '--log-opt', 'max-file=1', '--log-opt', 'compress=false',
            '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777', '--env', 'DOTNET_EnableDiagnostics=0',
            '--mount', 'type=bind,src=' + str(fixture) + ',dst=/fixture' + ('' if writable else ',readonly')]
        if capabilities:
            command += ['--cap-add', 'CHOWN', '--cap-add', 'DAC_OVERRIDE', '--cap-add', 'FOWNER']
        if role == 'reader':
            command += ['--mount', 'type=bind,src=' + str(probe.parent) + ',dst=/probe,readonly']
        command += ['--entrypoint', arguments[0], image, *arguments[1:]]
        cid = run(command).stdout.decode().strip(); assert re.fullmatch('[a-f0-9]{64}', cid)
        record = {'role': role, 'containerId': cid, 'user': user}; records.append(record)
        try:
            actual = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            assert actual['Config']['Labels']['whaledeck.qa.site-content-owner'] == token
            assert actual['HostConfig']['NetworkMode'] == 'none' and not actual['HostConfig']['PortBindings']
            completed = run(['docker', 'start', '-a', cid], timeout=30, check=False)
            (lab / ('owned-' + role + '.stdout')).write_bytes(completed.stdout)
            (lab / ('owned-' + role + '.stderr')).write_bytes(completed.stderr)
            actual = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            record['dockerClientExitCode'] = completed.returncode; record['actualContainerExitCode'] = actual['State']['ExitCode']
            assert completed.returncode == actual['State']['ExitCode'] == 0, 'Original root-owned metadata role failed: ' + role
            return completed.stdout
        finally:
            actual = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            assert actual['Config']['Labels']['whaledeck.qa.site-content-owner'] == token
            run(['docker', 'rm', '-f', cid]); record['exactContainerRemoved'] = True
    try:
        script = ('set -eu; chown -hR 0:0 /fixture; '
            'chmod 0755 /fixture /fixture/metadata /fixture/data /fixture/data/sites /fixture/alias-data /fixture/writable-data /fixture/writable-data/sites; '
            'chmod 0644 /fixture/metadata/*.json /fixture/data/sites/root-owned.txt; '
            'chown "0:$2" /fixture /fixture/metadata /fixture/metadata/*.json; chmod 0750 /fixture /fixture/metadata; chmod 0640 /fixture/metadata/*.json; '
            'chown "$1:$2" /fixture/metadata/wrong-owner.json /fixture/metadata/site-wrong-owner.json; '
            'chmod 0660 /fixture/metadata/site-writable.json; '
            'chown "0:$2" /fixture/data/sites /fixture/writable-data/sites; chmod 2770 /fixture/data/sites; chmod 2777 /fixture/writable-data/sites')
        container('prepare', f'0:{os.getegid()}', ['/bin/sh', '-c', script, '--', str(os.geteuid()), str(os.getegid())], writable=True, capabilities=True)
        raw = container('reader', f'{os.geteuid()}:{os.getegid()}', ['dotnet', '/probe/SiteRuntimeProvisionProbe.dll', 'owned-content', '/fixture', 'unused', f'{os.geteuid()}:{os.getegid()}'])
        proof = json.loads(raw); assert proof['metadataOwner'] == 0 and proof['defaultRootOwnerPassed'] and proof['denied'] == 3 and proof['writeDenied'] and proof['metadataMode'] == '640' and proof['sourceSetgid']
        assert proof['installedRegistrationDenials'] == 20 and proof['installedRegistrationReadOnlyReplay']
        assert before == snapshot(fixture), 'Root-owned metadata/data changed during the nonroot read-only scenario.'
        return {'image': image, 'roles': records, 'proof': proof, 'sourceAndMetadataBytesKept': True}
    finally:
        try:
            container('restore-owner', f'0:{os.getegid()}', ['/bin/chown', '-hR', f'{os.geteuid()}:{os.getegid()}', '/fixture'], writable=True, capabilities=True)
        finally:
            (lab / 'owned-metadata-roles.json').write_text(json.dumps(records, indent=2) + '\n')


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
    parser.add_argument('--dotnet-image', required=True)
    parser.add_argument('--output-parent', required=True, type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', args.image) or not re.fullmatch(r'sha256:[a-f0-9]{64}', args.dotnet_image) or not args.output_parent.is_dir() or os.geteuid() == 0:
        parser.error('Use a non-root owner, immutable existing image and existing private output parent.')
    assert shutil.disk_usage(args.output_parent).free > 20 * 1024**3
    assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', args.image]).stdout.decode().strip() == args.image
    assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', args.dotnet_image]).stdout.decode().strip() == args.dotnet_image
    repo = Path(__file__).resolve().parents[2]
    paths = ['src/WhaleDeck.Application/Sites/StaticSiteConfiguration.cs', 'src/WhaleDeck.Application/Sites/WebsiteHttpsRedirect.cs', 'src/WhaleDeck.Application/Sites/StaticSiteNginxConfiguration.cs',
        'src/WhaleDeck.Application/Sites/StaticSiteRuntimePlan.cs', 'src/WhaleDeck.Application/Sites/StaticSiteTlsConfiguration.cs',
        'src/WhaleDeck.Application/Sites/WebsiteCertificateMaterial.cs', 'src/WhaleDeck.Application/Sites/WebsiteDraftTls.cs',
        'src/WhaleDeck.Application/Sites/SiteTlsReferenceBinding.cs', 'src/WhaleDeck.Agent/WhaleDeck.Agent.csproj',
        'src/WhaleDeck.Agent/Services/ResourceRegistry.cs', 'src/WhaleDeck.Agent/Services/BoundedProcessRunner.cs',
        'src/WhaleDeck.Agent/Services/NativeImagePlatform.cs', 'deploy/sites/run-nginx.sh',
        'deploy/validation/SiteRuntimeProvisionProbe/Program.cs', 'deploy/validation/SiteRuntimeProvisionProbe/SiteRuntimeProvisionProbe.csproj',
        'tests/WhaleDeck.UnitTests/Agent/StaticSitePublicationTests.cs', 'tests/WhaleDeck.UnitTests/Agent/SiteRuntimeNetworkingTests.cs',
        'tests/WhaleDeck.UnitTests/Application/StaticSiteRuntimePlanTests.cs', 'tests/WhaleDeck.UnitTests/Agent/RegisteredSiteContentTests.cs']
    site_paths = [str(path.relative_to(repo)) for path in sorted((repo / 'src/WhaleDeck.Agent/Sites').glob('*.cs'))]
    assert {'src/WhaleDeck.Agent/Sites/SiteRuntimeProvisioning.cs',
        'src/WhaleDeck.Agent/Sites/SiteRuntimeProvisioning.Resume.cs',
        'src/WhaleDeck.Agent/Sites/WebsiteRuntimeMaintenance.cs'} <= set(site_paths)
    paths += site_paths
    paths += ['src/WhaleDeck.Application/Sites/WebsitePublicationExecution.cs',
        'src/WhaleDeck.Application/Sites/WebsitePublicationModels.cs', 'src/WhaleDeck.Application/Sites/WebsiteDraftModels.cs',
        'src/WhaleDeck.Application/Sites/WebsitePublicationPlanning.cs', 'src/WhaleDeck.Domain/Entities/WebsitePublications.cs']
    paths += ['deploy/validation/SiteRuntimeProvisionProbe/RegisteredWebsiteRpcProbe.cs',
        'src/WhaleDeck.Agent/Services/WebsitePublicationGrpcService.cs', 'src/WhaleDeck.Agent/Services/CapabilitySecurity.cs',
        'src/WhaleDeck.Agent/Services/AgentGrpcService.cs', 'src/WhaleDeck.Agent/Services/PeerCredentialGuard.cs',
        'src/WhaleDeck.Contracts/Protos/website_publication.proto', 'src/WhaleDeck.Contracts/WebsitePublicationBinding.cs',
        'src/WhaleDeck.Contracts/WhaleDeck.Contracts.csproj', 'src/WhaleDeck.Infrastructure/Agent/AgentGateway.WebsitePublication.cs',
        'src/WhaleDeck.Infrastructure/Agent/AgentGateway.cs', 'tests/WhaleDeck.UnitTests/Agent/WebsitePublicationRpcBindingTests.cs']
    paths += ['deploy/validation/SiteRuntimeProvisionProbe/InstalledWebsiteRegistrationProbe.cs',
        'deploy/validation/SiteRuntimeProvisionProbe/InstalledWebsiteAgentProbe.cs', 'src/WhaleDeck.Agent/Program.cs']
    assert len(paths) == len(set(paths)) and all((repo / name).is_file() for name in paths)
    frozen = {name: sha(repo / name) for name in paths}; driver_sha = sha(Path(__file__).resolve())
    lab = Path(tempfile.mkdtemp(prefix='site-runtime-provision-native.', dir=args.output_parent.resolve()))
    (lab / 'driver.py').write_bytes(Path(__file__).read_bytes())
    for index, name in enumerate(paths):
        (lab / f'source-{index:02d}-{Path(name).name}').write_bytes((repo / name).read_bytes())
    (lab / 'source-manifest.json').write_text(json.dumps(frozen, indent=2) + '\n')
    token = uuid.uuid4().hex; operation = uuid.uuid4(); crash_operation = uuid.uuid4(); port = free_port_block()
    resources = []
    for key in ['main', 'guard', 'collision', 'revoked', 'crash', 'wrong-content']:
        root = lab / ('runtime, 静态 ' + key); root.mkdir(mode=0o700)
        resources.append({'Id': 'qa.site-' + key, 'Type': 'SiteHost', 'ExternalId': 'wd-qa-' + token[:16] + '-' + key,
            'ProtectionLevel': 'ControlPlane', 'Path': str(root), 'AllowedActions': ['site-runtime-create', 'site-publish']})
    data_root = lab / 'registered, 网站 data'; data_root.mkdir(mode=0o700)
    sites_root = data_root / 'sites'; sites_root.mkdir(mode=0o700); sites_root.chmod(0o2770)
    (lab / 'managed-paths.json').write_text(json.dumps({'schemaVersion': 1, 'dataRoot': str(data_root)}))
    (lab / 'file-roots.json').write_text(json.dumps([{'id': 'whaledeck.files.sites', 'type': 'FileRoot', 'externalId': '网站文件',
        'protectionLevel': 'Managed', 'path': str(sites_root), 'ownerUid': os.geteuid(), 'ownerGid': os.getegid(),
        'allowedActions': ['files-stat', 'files-download', 'files-upload']}], ensure_ascii=False))
    (lab / 'managed-paths.json').chmod(0o600); (lab / 'file-roots.json').chmod(0o600)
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
        evidence['buildExitCode'] = child(['dotnet', 'build', str(project), '-c', 'Release', '--disable-build-servers', '-m:1'], lab, 'build')
        evidence['rootOwnedRegistration'] = verify_root_owned_registration(lab, probe, args.dotnet_image)
        evidence['exerciseExitCode'] = child(probe_args('exercise', port, operation), lab, 'exercise')
        scenarios = json.loads((lab / 'scenarios.json').read_text())
        assert len(scenarios['requests']) == 10 and len(scenarios['refusals']) == 7
        assert [r['Outcome'] for r in scenarios['receipts']] == ['Ready', 'Unknown', 'Unknown']
        assert scenarios['registeredExternalContentUsed'] and scenarios['actualMountedDirectorySwapRefused']
        assert len(scenarios['contentRefusals']) == 7
        assert set(scenarios['dispatchRefusals']) == {'private-content-fallback', 'different-runtime', 'late-current-authority', 'stopped-runtime-inspection'}
        assert scenarios['registeredDispatchAppliedAndReadOnlyReceiptInspected'] and scenarios['unregisteredDispatchRemainsInconclusive']
        assert scenarios['actualPrivateUdsAndKernelPeerPolicy'] and len(scenarios['rpcRefusals']) == 11
        assert len(set(scenarios['rpcRefusals'])) == 11
        content_before_crash = snapshot(sites_root)
        metadata_before_crash = {name: sha(lab / name) for name in ['managed-paths.json', 'file-roots.json']}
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
        common = {'receipt', 'observed', 'publication', 'bodySha256'}
        assert set(original) == common | {'actualRpcReplyWithheldAfterPermanentReceipt'}
        assert set(recovered) == common | {'actualFreshRpcReceiptAfterServerKill'}
        assert all(original[key] == recovered[key] for key in common) and after == before
        assert original['actualRpcReplyWithheldAfterPermanentReceipt'] and recovered['actualFreshRpcReceiptAfterServerKill']
        assert original['publication']['Outcome'] == 'Applied'
        evidence['actualRpcResponseWithheldThenServerKilledAndFreshReadOnlyReceipt'] = True
        assert snapshot(sites_root) == content_before_crash
        assert metadata_before_crash == {name: sha(lab / name) for name in metadata_before_crash}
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
            scenariosSha256=sha(lab / 'scenarios.json'), containers=container_records,
            registeredExternalContentUsed=True, actualMountedDirectorySwapRefused=True, actualContentRefusals=7,
            contentAndMetadataKeptAcrossActualHelperKill=True)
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
