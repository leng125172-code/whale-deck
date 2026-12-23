#!/usr/bin/env python3
"""Run the production Agent entry point separately from a real private-RPC client.

Uses owned Docker fixtures, root-owned installed policy and the supplied native
images. The Agent role alone has a Docker socket and host networking, matching
its host service. This is not systemd, installer, Authentik or public UI evidence.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import tempfile
import time
import uuid


REPO = Path(__file__).resolve().parents[2]
CONTROL = runpy.run_path(str(REPO / 'deploy/validation/validate_site_runtime_provision_native.py'))
run, child, sha, snapshot = (CONTROL[key] for key in ('run', 'child', 'sha', 'snapshot'))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True)
    parser.add_argument('--dotnet-image', required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    parser.add_argument('--delay-first-health', action='store_true')
    parser.add_argument('--delay-recorded-inspection', action='store_true')
    args = parser.parse_args()
    assert os.geteuid() != 0 and args.output_parent.is_dir()
    assert shutil.disk_usage(args.output_parent).free > 20 * 1024**3
    for image in (args.image, args.dotnet_image):
        assert re.fullmatch(r'sha256:[a-f0-9]{64}', image)
        assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', image]).stdout.decode().strip() == image
    paths = [path for root in ('src', 'deploy/validation/SiteRuntimeProvisionProbe') for path in (REPO / root).rglob('*')
        if path.is_file() and not {'bin', 'obj'} & set(path.relative_to(REPO).parts) and path.suffix in ('.cs', '.proto', '.csproj', '.json')]
    paths += [Path(__file__).resolve(), REPO / 'Directory.Build.props', REPO / 'global.json', REPO / 'deploy/sites/run-nginx.sh',
        REPO / 'deploy/validation/validate_site_runtime_provision_native.py']
    delay = REPO / 'deploy/validation/website_first_probe_delay.sh'
    if args.delay_first_health or args.delay_recorded_inspection:
        assert os.access(delay, os.X_OK)
        paths.append(delay)
    frozen = {str(path.relative_to(REPO)): sha(path) for path in sorted(set(paths))}
    lab = Path(tempfile.mkdtemp(prefix='website-agent-startup.', dir=args.output_parent.resolve()))
    socket_root = Path(tempfile.mkdtemp(prefix='wd-sites-', dir='/var/tmp'))
    token = uuid.uuid4().hex; operation = uuid.uuid4().hex; uid = os.geteuid(); gid = os.getegid()
    name = 'wd-site-agent-' + token[:16]; runtime_name = name + '-nginx'
    metadata = lab / 'metadata'; metadata.mkdir(mode=0o750)
    for directory in ['data/sites', 'state/sites', 'agent-state']:
        (lab / directory).mkdir(mode=0o700, parents=True)
    source = lab / 'data/sites'; state = lab / 'state/sites'
    content = source / '11111111111141118111111111111111/public'; content.mkdir(parents=True)
    (content / 'index.html').write_text('actual-production-agent-site\n')
    # Parents traversed by Nginx must also be readable with this declared identity.
    (lab / 'data').chmod(0o755); source.chmod(0o755); (lab / 'state').chmod(0o700)
    resource = dict(id='whaledeck.sites', type='SiteHost', externalId=runtime_name, protectionLevel='ControlPlane',
        path=str(state), allowedActions=['site-runtime-create', 'site-publish'])
    (metadata / 'resources.json').write_text(json.dumps([resource]))
    (metadata / 'managed-paths.json').write_text(json.dumps(dict(schemaVersion=1, dataRoot=str(lab / 'data'))))
    (metadata / 'file-roots.json').write_text(json.dumps([dict(id='whaledeck.files.sites', type='FileRoot', externalId='网站文件',
        protectionLevel='Managed', path=str(source), ownerUid=uid, ownerGid=gid, allowedActions=['files-stat', 'files-download', 'files-upload'])]))
    key_file = metadata / 'agent-capability.key'; key_file.write_bytes(os.urandom(32)); key_file.chmod(0o600)
    port = CONTROL['free_port_block']()
    profile = dict(schemaVersion=1, enabled=True, resourceId='whaledeck.sites', imageId=args.image, runtimeUser=f'{uid}:{gid}',
        operationId=operation, allocation=[dict(address='127.0.0.1', port=port)], protectedListeners=[dict(address='::', port=port + 1)])
    original = (json.dumps(profile) + '\n').encode()
    (metadata / 'site-runtime.json').write_bytes(original)
    (lab / 'changed-profile.json').write_text(json.dumps(profile | dict(protectedListeners=[dict(address='::', port=port + 2)])))
    (lab / 'invalid-profile.json').write_text('{"schemaVersion":1,"enabled":true}\n')
    (lab / 'different-image-profile.json').write_text(json.dumps(profile | dict(imageId='sha256:' + 'b' * 64)))
    (lab / 'original-profile.json').write_bytes(original)
    (lab / 'source-manifest.json').write_text(json.dumps(frozen, indent=2) + '\n')
    for index, relative in enumerate(frozen):
        (lab / f'source-{index:04d}-{Path(relative).name}').write_bytes((REPO / relative).read_bytes())
    roles = []; agents = []; running = None
    result = dict(scope='production-agent-entrypoint-and-separate-private-rpc-client-only', status='preparing',
        lab=str(lab), sourceCount=len(frozen), installedSystemdAccepted=False, realAuthentikAccepted=False,
        wholeGoalComplete=False, socketRoot=str(socket_root))
    (lab / 'control.json').write_text(json.dumps(dict(token=token, operationId=operation, runtimeName=runtime_name,
        port=port, socketRoot=str(socket_root))) + '\n')
    print(json.dumps(dict(lab=str(lab), status='preparing')), flush=True)

    def inspect(cid):
        value = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        assert value['Config']['Labels'].get('whaledeck.qa.website-agent-owner') == token
        return value

    def root_role(role, script, *, prepare=False, source_file=None):
        command = ['docker', 'create', '--name', name + '-' + role, '--label', 'whaledeck.qa.website-agent-owner=' + token,
            '--network', 'none', '--read-only', '--user', '0:' + str(gid), '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges',
            '--pids-limit', '32', '--memory', '64m', '--cpus', '0.5', '--log-driver', 'local', '--log-opt', 'max-size=1m', '--log-opt', 'max-file=1', '--log-opt', 'compress=false',
            '--mount', 'type=bind,src=' + str(metadata) + ',dst=/metadata']
        if prepare:
            command += ['--cap-add', 'CHOWN', '--cap-add', 'FOWNER', '--cap-add', 'DAC_OVERRIDE']
        if source_file:
            command += ['--mount', 'type=bind,src=' + str(source_file) + ',dst=/input,readonly']
        command += ['--entrypoint', '/bin/sh', args.image, '-c', 'set -eu; ' + script]
        cid = run(command).stdout.decode().strip(); roles.append(dict(role=role, containerId=cid))
        try:
            inspect(cid); completed = run(['docker', 'start', '-a', cid], check=False)
            (lab / (role + '.stdout')).write_bytes(completed.stdout); (lab / (role + '.stderr')).write_bytes(completed.stderr)
            actual = inspect(cid); roles[-1].update(actualContainerExitCode=actual['State']['ExitCode'], dockerClientExitCode=completed.returncode)
            assert completed.returncode == actual['State']['ExitCode'] == 0, 'Original root fixture role failed: ' + role
        finally:
            inspect(cid); run(['docker', 'rm', '-f', cid]); roles[-1]['exactContainerRemoved'] = True
            (lab / 'root-fixture-roles.json').write_text(json.dumps(roles, indent=2) + '\n')

    def start_agent(suffix):
        nonlocal running
        agent = REPO / 'src/WhaleDeck.Agent/bin/Release/net10.0'
        sock_gid = Path('/var/run/docker.sock').stat().st_gid
        cli = ['--mount', 'type=bind,src=/usr/bin/docker,dst=/usr/bin/docker,readonly']
        replay = suffix == 'after-sigkill' and args.delay_recorded_inspection
        if (suffix == 'first' and args.delay_first_health) or replay:
            cli = ['--mount', 'type=bind,src=/usr/bin/docker,dst=/usr/local/bin/qa-docker,readonly',
                   '--mount', f'type=bind,src={delay},dst=/usr/bin/docker,readonly']
        if replay:
            cli += ['--env', 'QA_REPLAY_TIMEOUT=1']
        command = ['docker', 'create', '--name', name + '-' + suffix, '--label', 'whaledeck.qa.website-agent-owner=' + token,
            '--network', 'host', '--read-only', '--workdir', '/agent', '--user', f'{uid}:{gid}', '--group-add', str(sock_gid), '--cap-drop', 'ALL',
            '--security-opt', 'no-new-privileges', '--pids-limit', '256', '--memory', '512m', '--cpus', '1',
            '--log-driver', 'local', '--log-opt', 'max-size=1m', '--log-opt', 'max-file=1', '--log-opt', 'compress=false',
            '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777', '--env', 'DOTNET_EnableDiagnostics=0',
            '--tmpfs', f'/run/whaledeck:rw,noexec,nosuid,size=16m,uid={uid},gid={gid},mode=0770',
            '--mount', 'type=bind,src=' + str(agent) + ',dst=/agent,readonly',
            '--mount', 'type=bind,src=' + str(metadata) + ',dst=/etc/whaledeck,readonly',
            '--mount', 'type=bind,src=' + str(lab / 'data') + ',dst=' + str(lab / 'data') + ',readonly',
            '--mount', 'type=bind,src=' + str(lab / 'state') + ',dst=' + str(lab / 'state'),
            '--mount', 'type=bind,src=' + str(socket_root) + ',dst=' + str(socket_root),
            '--mount', 'type=bind,src=' + str(lab / 'agent-state') + ',dst=/var/lib/whaledeck-agent',
            '--mount', 'type=bind,src=/var/run/docker.sock,dst=/var/run/docker.sock',
            *cli,
            '--env', 'Agent__SocketPath=' + str(socket_root / 'a'), '--env', 'Agent__AllowedPeerGid=' + str(gid),
            '--env', 'Agent__RequireResourceRegistry=true', '--env', 'Agent__WebsiteStateDirectory=' + str(state),
            '--entrypoint', 'dotnet', args.dotnet_image, '/agent/WhaleDeck.Agent.dll']
        cid = run(command).stdout.decode().strip(); agents.append(dict(role=suffix, containerId=cid)); running = cid
        actual = inspect(cid)
        assert actual['HostConfig']['NetworkMode'] == 'host' and not actual['HostConfig']['Privileged']
        run(['docker', 'start', cid]); return cid

    def stop_agent(*, kill=False):
        nonlocal running
        cid = running; actual = inspect(cid); assert actual['State']['Running']
        run(['docker', 'kill', '--signal', 'KILL', cid] if kill else ['docker', 'stop', '--time', '10', cid])
        actual = inspect(cid); agents[-1].update(actualExitCode=actual['State']['ExitCode'], hostPid=actual['State']['Pid'], actualSigkill=kill)
        assert not actual['State']['Running'] and (not kill or actual['State']['ExitCode'] == 137)
        output = run(['docker', 'logs', cid]); (lab / (agents[-1]['role'] + '.stdout.ndjson')).write_bytes(output.stdout)
        (lab / (agents[-1]['role'] + '.stderr.log')).write_bytes(output.stderr)
        run(['docker', 'rm', cid]); agents[-1]['exactContainerRemoved'] = True; running = None

    def client(mode, name):
        probe = REPO / 'deploy/validation/SiteRuntimeProvisionProbe/bin/Release/net10.0/SiteRuntimeProvisionProbe.dll'
        child(['dotnet', str(probe), mode, str(lab), str(socket_root / 'a'), str(key_file)], lab, name, timeout=75)
        return json.loads((lab / (name + '.log')).read_text())

    try:
        project = REPO / 'deploy/validation/SiteRuntimeProvisionProbe/SiteRuntimeProvisionProbe.csproj'
        result['buildExitCode'] = child(['dotnet', 'build', str(project), '-c', 'Release', '--disable-build-servers', '-m:1'], lab, 'build')
        root_role('prepare', f'chown -hR 0:{gid} /metadata; chmod 0750 /metadata; chmod 0640 /metadata/*', prepare=True)
        before = snapshot(source); metadata_before = snapshot(metadata)
        start_agent('first')
        result['firstApply'] = client('installed-apply', 'first-client')
        runtime = json.loads(run(['docker', 'inspect', runtime_name]).stdout)[0]
        assert runtime['Config']['Labels']['io.whaledeck.site-host.provision'] == operation
        assert runtime['Config']['Labels']['io.whaledeck.site-host.resource'] == 'whaledeck.sites'
        result['runtimeContainerId'] = runtime['Id']; result['runtimeNetworkId'] = next(iter(runtime['NetworkSettings']['Networks'].values()))['NetworkID']
        root_before = snapshot(state)
        root_role('change', 'cp /input /metadata/site-runtime.json', source_file=lab / 'changed-profile.json')
        result['changedPolicyRefusal'] = client('installed-unavailable', 'changed-policy-client')
        assert result['changedPolicyRefusal']['directBindingRpcRefused'] and result['changedPolicyRefusal']['directInspectRpcRefused']
        assert snapshot(state) == root_before
        root_role('restore', 'cp /input /metadata/site-runtime.json', source_file=lab / 'original-profile.json')
        result['restoredPolicyReadOnly'] = client('installed-inspect', 'restored-client')
        assert snapshot(state) == root_before
        stop_agent(kill=True)
        assert json.loads(run(['docker', 'inspect', runtime_name]).stdout)[0]['State']['Running']
        start_agent('after-sigkill')
        result['freshAgentReadOnlyReplay'] = client('installed-inspect', 'restart-client')
        assert snapshot(state) == root_before
        stop_agent()
        if args.delay_recorded_inspection:
            events = [line.split() for line in (lab / 'agent-state/replay-events').read_text().splitlines()]
            assert [event for event, _ in events[:3]] == ['delay', 'delay', 'inspect']
            assert all(event == 'inspect' for event, _ in events[3:])
            gaps = [round((float(events[i][1]) - float(events[i-1][1])) * 1000) for i in (1, 2)]
            assert gaps[0] >= 14000 and gaps[1] >= 19000
            retries = [json.loads(line) for line in (lab / 'after-sigkill.stdout.ndjson').read_bytes().splitlines()
                       if b'Rechecking the recorded installation' in line]
            assert [row['Properties']['Seconds'] for row in retries] == [5]
            result['recordedInspectionRetry'] = dict(gapsMs=gaps, delayedInspections=2, containerWrites=0)
        root_role('different-image', 'cp /input /metadata/site-runtime.json', source_file=lab / 'different-image-profile.json')
        start_agent('different-runtime-image')
        result['differentImageRefusedWithoutReplacement'] = client('installed-unavailable', 'different-image-client')
        assert snapshot(state) == root_before
        stop_agent()
        deferred = [json.loads(line) for line in (lab / 'different-runtime-image.stdout.ndjson').read_bytes().splitlines()
                    if b'WEBSITE_RUNTIME_REGISTRATION_DEFERRED' in line]
        assert len(deferred) == 1 and 'Exception' not in deferred[0]
        props = deferred[0]['Properties']
        assert props['Stage'] == 'runtime-creation' and props['Step'] == 'registration' and props['Kind'] == 'Rejected'
        assert type(props['ElapsedMilliseconds']) is int and props['ElapsedMilliseconds'] >= 0
        result['deferredReasonVerified'] = True
        root_role('invalid', 'cp /input /metadata/site-runtime.json', source_file=lab / 'invalid-profile.json')
        start_agent('invalid-registration')
        result['invalidRegistrationOtherServicesHealthy'] = client('installed-unavailable', 'invalid-client')
        assert snapshot(state) == root_before
        stop_agent()
        assert b'WEBSITE_RUNTIME_REGISTRATION_INVALID' in (lab / 'invalid-registration.stdout.ndjson').read_bytes()
        root_role('restore-final', 'cp /input /metadata/site-runtime.json', source_file=lab / 'original-profile.json')
        assert snapshot(metadata) == metadata_before and snapshot(source) == before
        assert {relative: sha(REPO / relative) for relative in frozen} == frozen
        if args.delay_first_health:
            events = [line.split() for line in (lab / 'agent-state/probe-events').read_text().splitlines()]
            assert [event for event, _ in events[:5]] == ['network', 'create', 'start', 'delay', 'health']
            assert all(event == 'health' for event, _ in events[5:])
            elapsed = round((float(events[4][1]) - float(events[3][1])) * 1000)
            assert 10000 <= elapsed < 25000
            result['firstProbeRetry'] = dict(delayMs=elapsed, networkCreates=1, containerCreates=1, starts=1)
        result.update(status='passed', rootBytesStableAcrossPolicyRefusalAndActualAgentKill=True,
            sourceAndMetadataBytesKept=True, sourceRehashed=True, actualHostHttp=3, actualApplyCalls=1)
    finally:
        if running:
            actual = inspect(running)
            if actual['State']['Running']:
                run(['docker', 'stop', '--time', '10', running])
            logs = run(['docker', 'logs', running], check=False)
            (lab / 'failed-agent.stdout.ndjson').write_bytes(logs.stdout); (lab / 'failed-agent.stderr.log').write_bytes(logs.stderr)
            agents[-1]['actualExitCode'] = inspect(running)['State']['ExitCode']
            run(['docker', 'rm', running]); agents[-1]['exactContainerRemoved'] = True
        found = run(['docker', 'inspect', runtime_name], check=False)
        if found.returncode == 0:
            runtime = json.loads(found.stdout)[0]
            assert runtime['Name'] == '/' + runtime_name and runtime['Config']['Labels'].get('io.whaledeck.site-host.provision') == operation
            result['runtimeContainerId'] = runtime['Id']; run(['docker', 'rm', '-f', runtime['Id']]); result['runtimeContainerRemoved'] = True
        found = run(['docker', 'network', 'inspect', runtime_name + '-network'], check=False)
        if found.returncode == 0:
            network = json.loads(found.stdout)[0]
            assert network['Labels'].get('io.whaledeck.site-host.provision') == operation and not network.get('Containers')
            result['runtimeNetworkId'] = network['Id']; run(['docker', 'network', 'rm', network['Id']]); result['runtimeNetworkRemoved'] = True
        try:
            root_role('restore-owner', f'chown -hR {uid}:{gid} /metadata', prepare=True)
            socket = socket_root / 'a'
            if socket.is_socket(): socket.unlink()
            socket_root.rmdir(); result['socketRootRemoved'] = True
        finally:
            result.update(rootFixtureRoles=roles, actualAgentProcesses=agents)
            (lab / 'result.json').write_text(json.dumps(result, indent=2) + '\n')
    assert result['status'] == 'passed'
    print(json.dumps(dict(lab=str(lab), status='passed', actualProductionAgentProcesses=4, actualHostHttp=3,
        actualAgentSigkill=True, applyCalls=1, rootBytesKept=True)), flush=True)


if __name__ == '__main__':
    main()
