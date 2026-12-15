#!/usr/bin/env python3
"""Actual application-owner SQL, BackgroundService, private UDS and owned Nginx chain.

Identity directory and BFF ticket creation are controlled fixtures. No installed
Authentik, public UI, real LAN, new package or whole-goal acceptance is claimed.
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


def run(argv, *, data=None, timeout=60, check=True):
    result = subprocess.run(argv, input=data, capture_output=True, timeout=timeout, check=False)
    if len(result.stdout) + len(result.stderr) > 1024 * 1024:
        raise RuntimeError('Worker native control output budget exceeded.')
    if check and result.returncode:
        raise RuntimeError(f'Worker native control exited {result.returncode}: ' + result.stderr.decode(errors='replace')[:1600])
    return result


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def child(argv, lab, name, env=None, timeout=300):
    with (lab / f'{name}.log').open('wb') as output:
        process = subprocess.Popen(argv, stdout=output, stderr=subprocess.STDOUT, env=env, start_new_session=True)
        start = time.monotonic()
        try:
            while process.poll() is None:
                if time.monotonic() - start > timeout or (lab / f'{name}.log').stat().st_size > 8 * 1024**2:
                    raise RuntimeError('Worker native child exceeded its original deadline or output budget.')
                time.sleep(.2)
            code = process.wait()
            (lab / f'{name}-exit.json').write_text(json.dumps({'pid': process.pid, 'actualWaitExitCode': code}) + '\n')
            if code:
                raise RuntimeError(f'Worker native {name} exited {code}; original log retained.')
            return code
        finally:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGKILL)
                process.wait(timeout=10)


def ports():
    # QA selection only; the actual provisioner independently refuses occupied ports.
    for _ in range(100):
        owned = []
        try:
            first = socket.socket(); first.bind(('127.0.0.1', 0)); owned.append(first)
            port = first.getsockname()[1]
            for address in ['127.0.0.2', '::1']:
                item = socket.socket(socket.AF_INET6 if ':' in address else socket.AF_INET)
                owned.append(item)
                if ':' in address:
                    item.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
                item.bind((address, port))
            if port >= 65535:
                continue
            plain = socket.socket()
            owned.append(plain)
            plain.bind(('127.0.0.2', port + 1))
            return port
        except OSError:
            pass
        finally:
            for item in owned:
                item.close()
    raise RuntimeError('No private Worker QA port available.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True)
    parser.add_argument('--postgres-image', required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    args = parser.parse_args()
    assert os.geteuid() != 0 and args.output_parent.is_dir()
    assert min(shutil.disk_usage(args.output_parent).free, shutil.disk_usage('/var/tmp').free) > 20 * 1024**3
    for image in [args.image, args.postgres_image]:
        assert re.fullmatch(r'sha256:[a-f0-9]{64}', image)
        assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', image]).stdout.decode().strip() == image
    repo = Path(__file__).resolve().parents[2]
    paths = sorted({str(p.relative_to(repo)) for p in (repo / 'src').rglob('*') if p.is_file() and
        not {'bin', 'obj'} & set(p.relative_to(repo).parts) and p.suffix in {'.cs', '.csproj', '.proto', '.sql', '.props', '.targets'}} |
        {str(p.relative_to(repo)) for p in (repo / 'deploy/validation/SiteRuntimeProvisionProbe').glob('*') if p.suffix in {'.cs', '.csproj'}} |
        {'Directory.Build.props', str(Path(__file__).resolve().relative_to(repo))})
    frozen = {name: sha(repo / name) for name in paths}
    lab = Path(tempfile.mkdtemp(prefix='website-worker-native.', dir=args.output_parent.resolve()))
    backup = lab / 'sources'; backup.mkdir()
    for name in paths:
        target = backup / name; target.parent.mkdir(parents=True, exist_ok=True); target.write_bytes((repo / name).read_bytes())
    (lab / 'source-manifest.json').write_text(json.dumps(frozen, indent=2) + '\n')
    token = uuid.uuid4().hex; operation = uuid.uuid4(); port = ports()
    root = lab / 'runtime, worker'; root.mkdir(mode=0o700)
    data_root = lab / 'registered, 网站 data'; data_root.mkdir(mode=0o700)
    sites = data_root / 'sites'; sites.mkdir(mode=0o2770); sites.chmod(0o2770)
    content = sites / uuid.UUID('11111111-1111-4111-8111-111111111111').hex / 'public'
    content.mkdir(parents=True); (content / 'index.html').write_text('synthetic-site-one\n')
    (lab / 'managed-paths.json').write_text(json.dumps({'schemaVersion': 1, 'dataRoot': str(data_root)})); (lab / 'managed-paths.json').chmod(0o600)
    (lab / 'file-roots.json').write_text(json.dumps([{'id': 'whaledeck.files.sites', 'type': 'FileRoot', 'externalId': '网站文件',
        'protectionLevel': 'Managed', 'path': str(sites), 'ownerUid': os.geteuid(), 'ownerGid': os.getegid(),
        'allowedActions': ['files-stat', 'files-download', 'files-upload']}], ensure_ascii=False)); (lab / 'file-roots.json').chmod(0o600)
    name = 'wd-qa-' + token[:16] + '-worker'
    (lab / 'resources.json').write_text(json.dumps([{'Id': 'qa.site-worker', 'Type': 'SiteHost', 'ExternalId': name,
        'ProtectionLevel': 'ControlPlane', 'Path': str(root), 'AllowedActions': ['site-runtime-create', 'site-publish']}])); (lab / 'resources.json').chmod(0o600)
    content_before = sha(content / 'index.html')
    metadata_before = {n: sha(lab / n) for n in ['managed-paths.json', 'file-roots.json', 'resources.json']}
    socket_parent = Path(tempfile.mkdtemp(prefix='wdsw.', dir='/tmp')); socket_dir = socket_parent / 's'; socket_dir.mkdir(); socket_dir.chmod(0o777)
    database = 'wdv_sites_' + token[:16]; pg = None
    evidence = {'scope': 'actual SQL-Worker-private-UDS-owned-Nginx-SQL with controlled identity/session fixtures',
        'sourceSha256': frozen, 'image': args.image, 'postgresImage': args.postgres_image,
        'wholeGoalComplete': False, 'installedOrAuthentikOrPublicUiAccepted': False}
    print(json.dumps({'lab': str(lab), 'status': 'preparing'}), flush=True)
    try:
        project = repo / 'deploy/validation/SiteRuntimeProvisionProbe/SiteRuntimeProvisionProbe.csproj'
        evidence['buildExitCode'] = child(['dotnet', 'build', str(project), '-c', 'Release', '--disable-build-servers', '-m:1'], lab, 'build')
        pg = run(['docker', 'create', '--name', 'wd-qa-site-worker-pg-' + token, '--label', 'whaledeck.qa.site-worker=' + token,
            '--network', 'none', '--read-only', '--user', '999:999', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges',
            '--memory', '768m', '--cpus', '1', '--pids-limit', '128', '--log-driver', 'local', '--log-opt', 'max-size=1m',
            '--log-opt', 'max-file=1', '--log-opt', 'compress=false',
            '--tmpfs', '/var/lib/postgresql:rw,noexec,nosuid,size=512m,uid=999,gid=999,mode=0700',
            '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777', '--mount', f'type=bind,src={socket_dir},dst=/var/run/postgresql',
            '-e', 'PGDATA=/var/lib/postgresql/18/docker', '-e', 'POSTGRES_HOST_AUTH_METHOD=trust', '-e', 'POSTGRES_INITDB_ARGS=--auth-local=trust',
            args.postgres_image, 'postgres', '-c', 'listen_addresses=', '-c', 'unix_socket_permissions=0777',
            '-c', 'shared_buffers=64MB', '-c', 'max_connections=20']).stdout.decode().strip()
        assert re.fullmatch('[a-f0-9]{64}', pg); evidence['postgresContainerId'] = pg
        run(['docker', 'start', pg]); deadline = time.monotonic() + 120
        while True:
            ready = run(['docker', 'exec', pg, 'pg_isready', '-h', '/var/run/postgresql', '-U', 'postgres'], check=False)
            executable = run(['docker', 'exec', pg, 'readlink', '/proc/1/exe'], check=False).stdout.decode().strip()
            if ready.returncode == 0 and executable == '/usr/lib/postgresql/18/bin/postgres':
                break
            assert time.monotonic() < deadline; time.sleep(.2)
        inspect = json.loads(run(['docker', 'inspect', pg]).stdout)[0]
        assert inspect['HostConfig']['NetworkMode'] == 'none' and not inspect['HostConfig']['PortBindings']
        assert inspect['Config']['User'] == '999:999' and inspect['HostConfig']['ReadonlyRootfs']
        assert inspect['HostConfig']['Memory'] == 768 * 1024**2 and inspect['HostConfig']['PidsLimit'] == 128
        sql = f'CREATE ROLE wd_site_worker LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;\nCREATE DATABASE {database} OWNER wd_site_worker;\n'
        run(['docker', 'exec', '-i', pg, 'psql', '-X', '-v', 'ON_ERROR_STOP=1', '-h', '/var/run/postgresql', '-U', 'postgres', '-d', 'postgres'], data=sql.encode())
        env = dict(os.environ, WHALEDECK_NATIVE_SITE_WORKER_CONNECTION=f'Host={socket_dir};Database={database};Username=wd_site_worker;Pooling=false')
        probe = project.parent / 'bin/Release/net10.0/SiteRuntimeProvisionProbe.dll'
        evidence['workerExitCode'] = child(['dotnet', str(probe), 'worker', str(lab), args.image,
            f'{os.geteuid()}:{os.getegid()}', str(port), str(operation)], lab, 'worker', env=env)
        scenarios = json.loads((lab / 'worker-scenarios.json').read_text())
        assert scenarios['actualBackgroundWorkerAndPrivateUdsRootNginxSql'] and scenarios['actualApplyCalls'] == 2
        assert scenarios['actualHttpChecks'] == 3 and scenarios['actualConnectionAbortedAfterHostReceipt']
        assert scenarios['executingSqlFenceRetainedOnLostResponse'] and scenarios['freshWorkerOnlyInspectedPermanentReceipt']
        assert scenarios['rootBytesKeptOnReconcile'] and scenarios['rawUnconfirmedIntentIgnored']
        assert scenarios['disabledAndCurrentAdminAndBffRefusedBeforeApply'] and scenarios['productionRetryPolicyEnabled']
        tls_worker = json.loads((lab / 'tls-worker-scenarios.json').read_text())
        assert tls_worker['passed'] and tls_worker['actualConfirmedSqlBackgroundWorkerUdsNginxTlsSql']
        assert tls_worker['workerApiProtectionProviderAbsent'] and tls_worker['staleConfirmAndStartAndLateExpiryRefusedBeforeRoot']
        assert tls_worker['physicalTlsApplyCalls'] == 3 and tls_worker['physicalCertificateStageCalls'] == 2
        assert tls_worker['tls12AndTls13ExternalRequests'] == 4 and tls_worker['freshTlsWorkerOnlyInspectedOriginalReceipt']
        assert tls_worker['lastTlsSiteUnpublishedWithoutKeyDelivery'] and tls_worker['latestCertificateReplacementDidNotForceKeyRedelivery']
        tls_http = json.loads((lab / 'tls-http-scenarios.json').read_text())
        assert tls_http['passed'] and tls_http['actualHttpCookieCsrfSqlWorkerPrivateRpcNginxSql']
        runtime_read = tls_http['runtimeRead']
        assert runtime_read['capabilityReads'] == runtime_read['bindingReads'] == 1
        assert runtime_read['slowReplyMs'] >= 5200 and runtime_read['missingTlsRefused']
        evidence['runtimeRead'] = runtime_read
        assert scenarios['monitorUpgradeChecked'] is True
        evidence['monitorUpgradeChecked'] = True
        assert scenarios['plainHomepageChecks'] == 2
        evidence['plainHomepageChecks'] = scenarios['plainHomepageChecks']
        homepage = tls_http['homepage']
        assert homepage['healthy'] == homepage['restored'] == 200 and homepage['missingStatus'] in (403, 404)
        assert homepage['tls'] and homepage['stoppedRefused']
        evidence['homepage'] = homepage
        availability = tls_http['availability']
        assert availability['threshold'] == 2 and availability['missingChecks'] == 3
        assert availability['missingStatus'] == homepage['missingStatus']
        assert availability['incidents'] == availability['recoveries'] == 1
        assert all(availability[key] for key in ('ownerOnly', 'lateIgnored', 'revocationPaused', 'unpublishCleared', 'hostedCheck', 'expiredLeaseReclaimed'))
        assert all(availability[key] for key in ('pauseReasonPersisted', 'identityOutageRetried', 'approvalClearsReason'))
        evidence['availability'] = availability
        limits = tls_http['transfer']
        assert limits['bodyBytes'] == 262144 and limits['MaxConcurrentRequests'] == 1 and limits['DownloadKiBPerSecond'] == 64
        assert limits['transferMs'] >= 2500 and limits['concurrentStatus'] == 429 and limits['restoredStatus'] == 200
        assert limits['oldClientRefused'] and limits['unauthorizedRefused'] and limits['cleared']
        assert limits['crossListener'] and limits['unsupportedAgentRefused']
        evidence['transfer'] = limits
        traffic = tls_http['siteTraffic']
        assert traffic['actualSqlRpcDockerLogs'] and traffic['redacted'] and traffic['stoppedRefused']
        assert traffic['Requests'] >= 2 and traffic['after404'] == traffic['Requests'] + 1
        assert traffic['BodyBytes'] > 0 and traffic['filtered'] == traffic['exact404'] > 0
        search = traffic['search']
        assert search['BodyBytes'] > 0 and search['P95Ms'] >= 0 and search['invalid'] == 9
        assert search['Requests'] >= 3 and search['excluded'] == 0
        evidence['siteTraffic'] = traffic
        assert tls_http['expiryTracksPublishedVersionAndOwnerInbox']
        assert tls_http['queuedRevocationCancelledBeforeStageAndReplacementPublished']
        assert tls_http['publicRevisionOnlyInHttp'] and tls_http['actualTls12AndTls13'] == 6
        assert tls_http['physicalApplyCalls'] == 7 and tls_http['physicalStageCalls'] == 4
        redirect = tls_http['httpsRedirect']
        assert redirect['forwarded'] == 4 and redirect['missing'] == 3
        assert redirect['temporary'] == 307 and redirect['plainRestored'] == 200
        assert redirect['encrypted'] == 200 and redirect['status'] == 308
        assert all(redirect[k] for k in ('preservedQuery', 'fixedPort', 'unsupportedAgentRefused', 'previousClientRefused', 'cleared'))
        evidence['httpsRedirect'] = redirect
        assert tls_http['originalConfirmReplayNoWork'] and tls_http['currentAdministratorRefusedBeforeRoot']
        assert tls_http['anonymousCsrfPrivateKeyAndLogoutRefused']
        certificate_stage = json.loads((lab / 'certificate-stage-scenarios.json').read_text())
        assert certificate_stage['passed'] and certificate_stage['actualEncryptedSqlWorkerUdsAgentCache']
        assert certificate_stage['actualNginxSyntaxWithStagedKey'] and certificate_stage['transportRefusals'] == 8
        assert certificate_stage['currentAuthorityAndLeaseAndCertificateRefusals'] and certificate_stage['legacyTlsExecutionRefused']
        assert content_before == sha(content / 'index.html') and all(sha(lab / n) == h for n, h in metadata_before.items())
        receipt = json.loads((lab / 'worker-runtime-receipt.json').read_text()); cid = receipt['ContainerId']
        actual = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        assert actual['Id'] == cid and actual['Name'] == '/' + name and actual['State']['Running']
        assert actual['Config']['Labels']['io.whaledeck.site-host.resource'] == 'qa.site-worker'
        assert actual['Config']['Labels']['io.whaledeck.site-host.provision'] == operation.hex
        evidence.update(ownedRuntimeContainerId=cid, ownedNetworkId=receipt['NetworkId'], scenariosSha256=sha(lab / 'worker-scenarios.json'),
            actualOwnerRoleAndFormalMigrations=True, actualBackgroundWorkerRootAndSql=True,
            certificateStageSha256=sha(lab / 'certificate-stage-scenarios.json'), tlsWorkerSha256=sha(lab / 'tls-worker-scenarios.json'),
            tlsHttpSha256=sha(lab / 'tls-http-scenarios.json'), actualPublicHttpTls=True,
            actualCertificateStage=True, actualConfirmedTlsWorker=True, status='passed')
    except Exception as error:
        evidence['failure'] = {'type': type(error).__name__, 'detail': str(error)[:1600]}
        raise
    finally:
        if pg:
            item = json.loads(run(['docker', 'inspect', pg]).stdout)[0]; assert item['Config']['Labels']['whaledeck.qa.site-worker'] == token
            logs = run(['docker', 'logs', pg]); (lab / 'postgres.log').write_bytes(logs.stdout + logs.stderr)
            run(['docker', 'rm', '-f', pg]); evidence['exactPostgresRemoved'] = True
        found = run(['docker', 'ps', '-aq', '--no-trunc', '--filter', 'name=^/' + name + '$']).stdout.decode().split()
        removed = []
        for cid in found:
            item = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            assert item['Name'] == '/' + name and item['Config']['Labels'].get('io.whaledeck.site-host.resource') == 'qa.site-worker'
            logs = run(['docker', 'logs', cid]); (lab / 'runtime.stdout.ndjson').write_bytes(logs.stdout); (lab / 'runtime.stderr.ndjson').write_bytes(logs.stderr)
            run(['docker', 'rm', '-f', cid]); removed.append(cid)
        evidence['removedRuntimeContainers'] = removed
        network = run(['docker', 'network', 'inspect', name + '-network'], check=False)
        if network.returncode == 0:
            item = json.loads(network.stdout)[0]; assert item['Labels'].get('io.whaledeck.site-host.resource') == 'qa.site-worker' and not item.get('Containers')
            run(['docker', 'network', 'rm', item['Id']]); evidence['removedNetworkId'] = item['Id']
        shutil.rmtree(socket_parent); evidence['privateSocketParentRemoved'] = not socket_parent.exists()
        evidence['sourceUnchanged'] = frozen == {name: sha(repo / name) for name in paths}
        (lab / 'result.json').write_text(json.dumps(evidence, indent=2) + '\n')
        assert evidence['sourceUnchanged'], 'Frozen Worker sources changed during native execution.'
    assert evidence.get('status') == 'passed'
    print(json.dumps({'lab': str(lab), 'status': 'passed', 'actualSqlWorkerUdsRootSql': True,
        'httpRequests': 3, 'httpApplyCalls': 2, 'tlsRequests': 4, 'tlsApplyCalls': 3, 'tlsStageCalls': 2, 'publicHttpTlsApplyCalls': 7, 'publicHttpTlsRequests': 6, 'redirectRequests': 8}), flush=True)


if __name__ == '__main__':
    main()
