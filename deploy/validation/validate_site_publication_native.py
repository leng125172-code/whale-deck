#!/usr/bin/env python3
"""Run fixed-runtime publication transactions against one owned, networkless Nginx.

The real Agent component executes native preflight/reload/HTTP checks. This is not
an installed website center, a published host port, or a public authorization flow.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import tempfile
import time
import uuid


def run(argv, *, timeout=60, check=True):
    result = subprocess.run(argv, capture_output=True, timeout=timeout, check=False)
    if len(result.stdout) + len(result.stderr) > 1024 * 1024:
        raise RuntimeError('Native control output exceeded its budget.')
    if check and result.returncode:
        raise RuntimeError(f'Native control exited {result.returncode}: ' + result.stderr.decode(errors='replace')[:1600])
    return result


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def child(argv, lab, name, *, env=None, timeout=300):
    with (lab / (name + '.log')).open('wb') as output:
        process = subprocess.Popen(argv, stdout=output, stderr=subprocess.STDOUT, env=env, start_new_session=True)
        start = time.monotonic()
        try:
            while process.poll() is None:
                if time.monotonic() - start > timeout or output.tell() > 8 * 1024 * 1024:
                    raise RuntimeError('Native child exceeded its original time or output budget.')
                time.sleep(0.2)
            code = process.wait()
            (lab / (name + '-exit.json')).write_text(json.dumps({'pid': process.pid, 'actualWaitExitCode': code}) + '\n')
            if code:
                raise RuntimeError(f'Native {name} child actually exited {code}; original log retained.')
            return code
        finally:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGTERM)
                try:
                    process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
                    process.wait(timeout=5)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True)
    parser.add_argument('--output-parent', required=True, type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', args.image) or not args.output_parent.is_dir() or os.geteuid() == 0:
        parser.error('A non-root owner, existing immutable local image and existing output directory are required.')
    assert shutil.disk_usage(args.output_parent).free > 20 * 1024**3
    assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', args.image]).stdout.decode().strip() == args.image
    repo = Path(__file__).resolve().parents[2]
    paths = ['src/WhaleDeck.Application/Sites/StaticSiteConfiguration.cs', 'src/WhaleDeck.Application/Sites/WebsiteHttpsRedirect.cs',
        'src/WhaleDeck.Application/Sites/StaticSiteNginxConfiguration.cs',
        'src/WhaleDeck.Application/Sites/StaticSiteRuntimePlan.cs', 'src/WhaleDeck.Application/Sites/StaticSiteTlsConfiguration.cs',
        'src/WhaleDeck.Application/Sites/WebsiteCertificateMaterial.cs', 'src/WhaleDeck.Application/Sites/WebsiteDraftTls.cs',
        'src/WhaleDeck.Application/Sites/SiteTlsReferenceBinding.cs', 'src/WhaleDeck.Application/Sites/WebsiteCertificateDelivery.cs',
        'src/WhaleDeck.Agent/WhaleDeck.Agent.csproj',
        'src/WhaleDeck.Agent/Services/BoundedProcessRunner.cs',
        'src/WhaleDeck.Agent/Services/ResourceRegistry.cs', 'src/WhaleDeck.Agent/Services/NativeImagePlatform.cs',
        'src/WhaleDeck.Agent/Sites/SitePublicationFiles.cs', 'src/WhaleDeck.Agent/Sites/StaticSitePublication.cs',
        'src/WhaleDeck.Agent/Sites/DockerStaticSiteRuntime.cs', 'deploy/sites/run-nginx.sh',
        'deploy/validation/SitePublicationProbe/Program.cs', 'deploy/validation/SitePublicationProbe/SitePublicationProbe.csproj',
        'tests/WhaleDeck.UnitTests/Application/StaticSiteRuntimePlanTests.cs',
        'tests/WhaleDeck.UnitTests/Agent/StaticSitePublicationTests.cs']
    paths += [str(path.relative_to(repo)) for path in sorted((repo / 'src/WhaleDeck.Agent/Sites').glob('*.cs')) if str(path.relative_to(repo)) not in paths]
    frozen = {name: sha(repo / name) for name in paths}
    driver_sha = sha(Path(__file__).resolve())
    lab = Path(tempfile.mkdtemp(prefix='site-publication-native.', dir=args.output_parent.resolve()))
    (lab / 'driver.py').write_bytes(Path(__file__).read_bytes())
    for index, name in enumerate(paths):
        (lab / f'source-{index:02d}-{Path(name).name}').write_bytes((repo / name).read_bytes())
    (lab / 'source-manifest.json').write_text(json.dumps(frozen, indent=2) + '\n')
    print(json.dumps({'lab': str(lab), 'status': 'preparing'}), flush=True)
    token = uuid.uuid4().hex
    root = lab / 'runtime'
    root.mkdir(mode=0o700)
    content = root / 'content'
    content.mkdir(mode=0o700)
    for index, site_id in enumerate(['11111111111141118111111111111111', '22222222222242228222222222222222', '33333333333343338333333333333333'], 1):
        public = content / site_id / 'public'
        public.mkdir(parents=True, mode=0o755)
        (public / 'index.html').write_text(f'synthetic-site-{index}\n')
        (public / '.env').write_text('synthetic-hidden-marker\n')
    (root / 'run-nginx.sh').write_bytes((repo / 'deploy/sites/run-nginx.sh').read_bytes())
    (root / 'run-nginx.sh').chmod(0o600)
    project = repo / 'deploy/validation/SitePublicationProbe/SitePublicationProbe.csproj'
    probe = project.parent / 'bin/Release/net10.0/SitePublicationProbe.dll'
    evidence = {'scope': 'fixed-networkless-site-runtime-component-only', 'image': args.image,
        'sourceSha256': frozen, 'driverSha256': driver_sha, 'hostPortsPublished': False,
        'installedWebsiteCenterAccepted': False, 'wholeGoalComplete': False}
    cid = None
    crash_child = None
    try:
        evidence['buildExitCode'] = child(['dotnet', 'build', str(project), '-c', 'Release', '--disable-build-servers', '-m:1'], lab, 'build')
        initialization = run(['dotnet', str(probe), 'initialize', str(root)])
        (lab / 'initialize.log').write_bytes(initialization.stdout + initialization.stderr)
        evidence['initialization'] = json.loads(initialization.stdout)
        name = 'whaledeck-qa-site-publish-' + token
        registry = lab / 'resources.json'
        registry.write_text(json.dumps([{'Id': 'qa.site-host', 'Type': 'SiteHost', 'ExternalId': name,
            'ProtectionLevel': 'ControlPlane', 'Path': str(root), 'AllowedActions': ['site-publish']}]))
        registry.chmod(0o600)
        created = run(['docker', 'create', '--name', name, '--label', 'whaledeck.qa.site-publication=' + token,
            '--label', 'io.whaledeck.site-host.resource=qa.site-host', '--label', 'io.whaledeck.protected=true',
            '--network', 'none', '--read-only', '--user', f'{os.geteuid()}:{os.getegid()}', '--cap-drop', 'ALL',
            '--security-opt', 'no-new-privileges', '--pids-limit', '64', '--memory', '128m', '--cpus', '0.5',
            '--no-healthcheck', '--log-driver', 'local', '--log-opt', 'max-size=1m', '--log-opt', 'max-file=1',
            '--log-opt', 'compress=false', '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777',
            '--mount', f'type=bind,src={root},dst=/runtime,readonly',
            '--mount', f'type=bind,src={content},dst=/srv/whaledeck/sites,readonly',
            '--entrypoint', '/bin/sh', args.image, '/runtime/run-nginx.sh', '--managed-runtime'])
        cid = created.stdout.decode().strip()
        assert re.fullmatch(r'[a-f0-9]{64}', cid)
        evidence.update(containerId=cid, ownershipLabelToken=token)
        run(['docker', 'start', cid])
        before = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        (lab / 'container-before.json').write_text(json.dumps(before, indent=2) + '\n')
        assert before['Config']['Labels']['whaledeck.qa.site-publication'] == token
        env = dict(os.environ, WHALEDECK_QA_SITE_USER=f'{os.geteuid()}:{os.getegid()}')
        evidence['scenarioExitCode'] = child(['dotnet', str(probe), 'exercise', str(root), cid, args.image,
            str(registry), str(lab / 'scenarios.json')], lab, 'scenarios', env=env)
        scenarios = json.loads((lab / 'scenarios.json').read_text())
        assert [receipt['Outcome'] for receipt in scenarios['receipts']] == ['Applied'] * 4 + ['Restored', 'Unknown']
        assert {row['name'] for row in scenarios['requests']} == {
            'named', 'alias', 'shared-listener', 'unknown-host', 'explicit-default', 'privacy',
            'updated-name', 'removed-name', 're-added', 'failed-reload-old-still-live',
            'actual-runtime-restart-target-observed'}
        assert len(scenarios['requests']) == 11 and len(scenarios['refusals']) == 6
        assert scenarios['actualNativeSyntaxRefusal'] and scenarios['actualFailedReloadRestored']
        assert scenarios['lastSiteRemovedListenersClosed'] and scenarios['actualContainerStopStartUnknownFenced']
        assert scenarios['explicitObservedRecoveryNoReload'] and scenarios['durableDiscardLateApplyFenced']
        assert scenarios['recovered']['Outcome'] == 'Applied' and scenarios['discarded']['Outcome'] == 'Restored'
        assert len(scenarios['recoveryRefusals']) == 4
        crash_operation = str(uuid.uuid4())
        marker = lab / 'publication-inflight.json'
        crash_argv = ['dotnet', str(probe), 'crash-publication', str(root), cid, args.image, str(registry),
            str(marker), crash_operation, scenarios['finalGeneration']]
        with (lab / 'publication-crash.log').open('wb') as output:
            crash_child = subprocess.Popen(crash_argv, stdout=output, stderr=subprocess.STDOUT, env=env, start_new_session=True)
            deadline = time.monotonic() + 60
            while not marker.exists():
                assert crash_child.poll() is None, 'Publication helper exited before its held durable-intent boundary.'
                assert time.monotonic() < deadline and output.tell() < 8 * 1024**2, 'Publication crash boundary exceeded its bound.'
                time.sleep(0.1)
            held = json.loads(marker.read_text())
            assert held == {'phase': 'after-durable-intent-and-native-reload', 'pid': crash_child.pid}
            assert (root / 'pending.json').exists()
            assert json.loads((root / 'state.json').read_text())['Generation'] == scenarios['finalGeneration']
            live_configuration_sha = sha(root / 'current.conf')
            os.killpg(crash_child.pid, signal.SIGKILL)
            actual_exit = crash_child.wait(timeout=10)
            assert actual_exit == -9
        evidence['actualPublicationHelperKilled'] = {'pid': crash_child.pid, 'actualWaitExitCode': actual_exit, 'boundary': held['phase']}
        evidence['publicationRecoveryExitCode'] = child(['dotnet', str(probe), 'recover-publication', str(root), cid, args.image,
            str(registry), str(lab / 'publication-recovery.json'), crash_operation, scenarios['finalGeneration']], lab, 'publication-recovery', env=env)
        recovered = json.loads((lab / 'publication-recovery.json').read_text())
        assert recovered['inspected']['State'] == 'Pending' and recovered['inspected']['RuntimeMatch'] == 'Target'
        assert recovered['confirmed']['OperationId'] == crash_operation and recovered['confirmed']['Outcome'] == 'Applied'
        assert recovered['reloadCalls'] == 0 and recovered['nativeConfigurationSha256'] == live_configuration_sha
        assert recovered['rootBeforeReplaySha256'] == recovered['rootAfterReplaySha256'] and len(recovered['requests']) == 1
        root_after_recovery = {str(path.relative_to(root)): sha(path) for path in root.rglob('*') if path.is_file()}
        (lab / 'publication-root-before-fresh-replay.json').write_text(json.dumps(root_after_recovery, indent=2) + '\n')
        evidence['publicationReplayExitCode'] = child(['dotnet', str(probe), 'replay-recovery', str(root), cid, args.image,
            str(registry), str(lab / 'publication-replay.json'), crash_operation, scenarios['finalGeneration']], lab, 'publication-replay', env=env)
        replayed = json.loads((lab / 'publication-replay.json').read_text())
        root_after_replay = {str(path.relative_to(root)): sha(path) for path in root.rglob('*') if path.is_file()}
        (lab / 'publication-root-after-fresh-replay.json').write_text(json.dumps(root_after_replay, indent=2) + '\n')
        assert replayed['inspected']['State'] == 'Settled' and replayed['confirmed'] == recovered['confirmed']
        assert replayed['reloadCalls'] == 0 and root_after_replay == root_after_recovery
        assert replayed['nativeConfigurationSha256'] == live_configuration_sha and len(replayed['requests']) == 1
        evidence.update(actualPublicationCrashFreshHelperRecoveryAndReplay=True, actualOperationRecoveryRefusals=4,
            actualRecoveryHttpChecks=2, permanentUnstartedDiscardPreventsDelayedApply=True,
            immutableNativeConfigurationAcrossRecoverySha256=live_configuration_sha)
        after = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        (lab / 'container-after.json').write_text(json.dumps(after, indent=2) + '\n')
        assert before['Id'] == after['Id'] and before['State']['Pid'] != after['State']['Pid']
        assert before['State']['StartedAt'] != after['State']['StartedAt'] and after['State']['Running']
        assert run(['docker', 'exec', cid, '/bin/busybox', 'readlink', '/proc/1/exe']).stdout.decode().strip() == '/usr/sbin/nginx'
        run(['docker', 'stop', '--time', '10', cid])
        logs = run(['docker', 'logs', cid])
        (lab / 'access.ndjson').write_bytes(logs.stdout)
        (lab / 'stderr.ndjson').write_bytes(logs.stderr)
        raw = logs.stdout + logs.stderr
        for marker in [b'syntheticPrivate', b'query-marker', b'cookie-marker', b'synthetic-authorization-marker',
                       b'synthetic-hidden-marker', b'invalid_synthetic_private_config']:
            assert marker not in raw, marker
        access = [json.loads(line) for line in logs.stdout.splitlines() if line]
        faults = [json.loads(line) for line in logs.stderr.splitlines() if line]
        assert len(access) >= 11 and all(set(row) == {'site', 'status', 'bytes', 'seconds'} for row in access)
        assert faults and all(row == {'component': 'WhaleDeck.SiteHost', 'eventId': 1801, 'level': 'Error', 'category': 'nginx_diagnostic'} for row in faults)
        evidence.update(actualPidOneNginx=True, actualSameContainerProcessRestart=True,
            scenarioSha256=sha(lab / 'scenarios.json'), accessRows=len(access), fixedDiagnosticRows=len(faults),
            accessSha256=sha(lab / 'access.ndjson'), diagnosticSha256=sha(lab / 'stderr.ndjson'))
        assert {name: sha(repo / name) for name in paths} == frozen
        assert sha(Path(__file__).resolve()) == driver_sha
        evidence['sourceUnchanged'] = True
        evidence['status'] = 'passed'
    finally:
        if crash_child is not None and crash_child.poll() is None:
            os.killpg(crash_child.pid, signal.SIGKILL)
            crash_child.wait(timeout=10)
        if cid:
            owned = run(['docker', 'inspect', cid], check=False)
            if owned.returncode == 0:
                inspected = json.loads(owned.stdout)[0]
                if inspected['Id'] != cid or inspected['Config']['Labels'].get('whaledeck.qa.site-publication') != token:
                    raise RuntimeError('Refusing cleanup of a non-owned container.')
                run(['docker', 'rm', '-f', cid])
            missing = run(['docker', 'inspect', cid], check=False)
            evidence['ownedContainerRemoved'] = missing.returncode != 0 and b'no such object' in missing.stderr.lower()
        (lab / 'result.json').write_text(json.dumps(evidence, indent=2) + '\n')
    assert evidence.get('status') == 'passed' and evidence.get('ownedContainerRemoved')
    print(json.dumps({'lab': str(lab), 'status': 'passed', 'containerRemoved': True}), flush=True)


if __name__ == '__main__':
    main()
