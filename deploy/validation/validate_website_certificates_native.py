#!/usr/bin/env python3
"""Run certificate storage tests against an owned, network-isolated PostgreSQL."""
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
import xml.etree.ElementTree as ET


def run(argv, **kwargs):
    return subprocess.run(argv, check=True, capture_output=True, **kwargs)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--postgres-image', required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    args = parser.parse_args()
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', args.postgres_image):
        parser.error('Use the exact locally inspected image ID.')
    repo = Path(__file__).resolve().parents[2]
    args.output_parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    lab = Path(tempfile.mkdtemp(prefix='website-certificates-native.', dir=args.output_parent.resolve()))
    shutil.copy2(__file__, lab / 'driver.py')
    sources = [p for base in ['src', 'tests'] for p in (repo / base).rglob('*')
               if p.suffix in ('.cs', '.csproj') and not {'bin', 'obj'}.intersection(p.relative_to(repo).parts)]
    frozen = {str(p.relative_to(repo)): sha(p) for p in sources}
    assembly_root = repo / 'tests/WhaleDeck.IntegrationTests/bin/Release/net10.0'
    socket_parent = Path(tempfile.mkdtemp(prefix='wdcert.', dir='/tmp'))
    socket_dir = socket_parent / 's'; socket_dir.mkdir(mode=0o777); socket_dir.chmod(0o777)
    nonce = uuid.uuid4().hex; database = 'wdv_cert_' + nonce[:16]
    site_databases = ['wdv_sites_' + uuid.uuid4().hex[:16] for _ in range(4)]
    tls_database = 'wdv_tls_' + uuid.uuid4().hex[:16]
    delivery_database = 'wdv_delivery_' + uuid.uuid4().hex[:16]
    evidence = {'sourceSha256': frozen, 'image': args.postgres_image,
                'database': database, 'scope': 'certificate metadata, encrypted storage and HTTP contracts; no website HTTPS deployment',
                'passed': False, 'ownershipToken': nonce, 'siteDatabases': site_databases, 'tlsDatabase': tls_database, 'deliveryDatabase': delivery_database}
    cid = None
    (lab / 'source-manifest.json').write_text(json.dumps(frozen, indent=2) + '\n')
    print(json.dumps({'lab': str(lab), 'status': 'starting'}), flush=True)
    try:
        cid = run(['docker', 'create', '--name', 'whaledeck-qa-certificates-' + nonce,
                   '--label', 'whaledeck.qa.certificates=' + nonce, '--network', 'none', '--read-only',
                   '--user', '999:999', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges',
                   '--memory', '768m', '--cpus', '1', '--pids-limit', '128',
                   '--log-driver', 'local', '--log-opt', 'max-size=1m', '--log-opt', 'max-file=1', '--log-opt', 'compress=false',
                   '--tmpfs', '/var/lib/postgresql:rw,noexec,nosuid,size=512m,uid=999,gid=999,mode=0700',
                   '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777',
                   '--mount', f'type=bind,src={socket_dir},dst=/var/run/postgresql',
                   '-e', 'PGDATA=/var/lib/postgresql/18/docker', '-e', 'POSTGRES_HOST_AUTH_METHOD=trust',
                   '-e', 'POSTGRES_INITDB_ARGS=--auth-local=trust', args.postgres_image,
                   'postgres', '-c', 'listen_addresses=', '-c', 'unix_socket_permissions=0777',
                   '-c', 'shared_buffers=64MB', '-c', 'max_connections=20']).stdout.decode().strip()
        assert re.fullmatch('[a-f0-9]{64}', cid)
        evidence['containerId'] = cid
        run(['docker', 'start', cid])
        deadline = time.monotonic() + 60
        while True:
            ready = subprocess.run(['docker', 'exec', cid, 'pg_isready', '-h', '/var/run/postgresql', '-U', 'postgres'], capture_output=True)
            if ready.returncode == 0:
                break
            state = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            if not state['State']['Running'] or time.monotonic() > deadline:
                raise RuntimeError('The original owned PostgreSQL did not become ready.')
            time.sleep(1)
        state = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        assert state['HostConfig']['NetworkMode'] == 'none' and not state['HostConfig']['PortBindings']
        assert state['HostConfig']['ReadonlyRootfs'] and state['Config']['User'] == '999:999'
        evidence['nativePostgresExecutable'] = run(['docker', 'exec', cid, 'readlink', '/proc/1/exe']).stdout.decode().strip()
        assert evidence['nativePostgresExecutable'].endswith('/postgres')
        sql = 'CREATE ROLE wd_certificate_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;\n'
        sql += ''.join(f'CREATE DATABASE {name} OWNER wd_certificate_app;\n' for name in [database, *site_databases, tls_database, delivery_database])
        run(['docker', 'exec', '-i', cid, 'psql', '-X', '-v', 'ON_ERROR_STOP=1', '-h', '/var/run/postgresql', '-U', 'postgres', '-d', 'postgres'], input=sql.encode())
        env = dict(os.environ, DOTNET_PROCESSOR_COUNT='2',
                   WHALEDECK_NATIVE_CERTIFICATE_CONNECTION=f'Host={socket_dir};Database={database};Username=wd_certificate_app;Pooling=false')
        for name, dbname in zip(['WHALEDECK_NATIVE_SITE_DRAFT_CONNECTION', 'WHALEDECK_NATIVE_SITE_DRAFT_UPGRADE_CONNECTION',
                                'WHALEDECK_NATIVE_SITE_PUBLICATION_CONNECTION', 'WHALEDECK_NATIVE_SITE_PLANNING_CONNECTION'], site_databases):
            env[name] = f'Host={socket_dir};Database={dbname};Username=wd_certificate_app;Pooling=false'
        env['WHALEDECK_NATIVE_DRAFT_TLS_CONNECTION'] = f'Host={socket_dir};Database={tls_database};Username=wd_certificate_app;Pooling=false'
        env['WHALEDECK_NATIVE_DELIVERY_RETENTION_CONNECTION'] = f'Host={socket_dir};Database={delivery_database};Username=wd_certificate_app;Pooling=false'
        env['WHALEDECK_NATIVE_DELIVERY_RETENTION_EVIDENCE'] = str(lab / 'delivery-retention.json')
        argv = ['dotnet', 'test', 'tests/WhaleDeck.IntegrationTests/WhaleDeck.IntegrationTests.csproj', '-c', 'Release',
                '--no-restore', '--disable-build-servers', '-m:1', '--filter',
                'FullyQualifiedName~NativeWebsiteDeliveryRetentionTests|FullyQualifiedName~NativeWebsiteDraftTlsTests|FullyQualifiedName~NativeWebsiteCertificateTests|FullyQualifiedName~WebsiteHttpTests|FullyQualifiedName~WebsiteCertificateProtectionTests|FullyQualifiedName~WebsiteJsonInputMemoryTests|FullyQualifiedName~NativeWebsiteDraftRepositoryTests|FullyQualifiedName~NativeWebsitePublicationRepositoryTests|FullyQualifiedName~NativeWebsitePublicationPlanningTests',
                '--results-directory', str(lab / 'results'), '--logger', 'trx;LogFileName=certificates.trx', '--verbosity', 'minimal']
        with (lab / 'test.log').open('wb') as output:
            child = subprocess.Popen(argv, cwd=repo, env=env, stdout=output, stderr=subprocess.STDOUT, start_new_session=True)
            evidence['testPid'] = child.pid; deadline = time.monotonic() + 600
            while child.poll() is None:
                if time.monotonic() > deadline or (lab / 'test.log').stat().st_size > 8 * 1024**2:
                    os.killpg(child.pid, signal.SIGTERM); evidence['actualTestExitCode'] = child.wait(timeout=30)
                    raise RuntimeError('The original test exceeded its time or output budget; it was not restarted.')
                time.sleep(0.25)
            evidence['actualTestExitCode'] = child.wait()
        if evidence['actualTestExitCode'] != 0:
            raise RuntimeError('The actual certificate test process failed; its original log is retained.')
        root = ET.parse(lab / 'results/certificates.trx').getroot()
        counters = next(item for item in root.iter() if item.tag.endswith('Counters')).attrib
        evidence['counters'] = counters
        assert evidence['actualTestExitCode'] == 0
        assert counters['total'] == counters['executed'] == counters['passed'] == '69'
        assert counters.get('notExecuted', '0') == counters.get('failed', '0') == '0'
        results = [item for item in root.iter() if item.tag.endswith('UnitTestResult')]
        assert len(results) == 69 and all(item.attrib['outcome'] == 'Passed' for item in results)
        assert any('ApiStoredKeyBecomesAnOperationBoundEnvelopeWithoutSharingItsProtectionProvider' in item.attrib['testName'] for item in results)
        assert any('RuntimeSealerUsesOnlyItsBoundedConfiguredCapabilityFileAndNeverRenewsTheBinding' in item.attrib['testName'] for item in results)
        retention = json.loads((lab / 'delivery-retention.json').read_text())
        assert retention['passed'] and retention['actual4096CapacityAndRejected4097'] and retention['automaticRetirementRestoredCapacity']
        assert retention['rollbackAndConcurrentSingleRetirement'] and retention['queuedExecutingUnknownProtectedAndSettledRetired'] and retention['repeatableReadRefusedBeforeCleanup']
        assert all(sha(repo / path) == digest for path, digest in frozen.items())
        evidence['assemblySha256'] = {p.name: sha(p) for p in assembly_root.glob('WhaleDeck.*.dll')}
        evidence['passed'] = True
    finally:
        if cid:
            state = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            assert state['Config']['Labels']['whaledeck.qa.certificates'] == nonce
            logs = run(['docker', 'logs', cid]); (lab / 'postgres.log').write_bytes(logs.stdout)
            (lab / 'postgres-stderr.log').write_bytes(logs.stderr)
            run(['docker', 'rm', '-f', cid]); evidence['removedExactContainer'] = cid
        (lab / 'result.json').write_text(json.dumps(evidence, indent=2) + '\n')
        shutil.rmtree(socket_parent)
    print(json.dumps({'lab': str(lab), 'passed': True}), flush=True)


if __name__ == '__main__':
    main()
