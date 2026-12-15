#!/usr/bin/env python3
"""Validate draft persistence with a fresh networkless PostgreSQL and its application owner role.

Uses an explicitly provided immutable local image. Only a private Unix socket is mounted;
no host port, production database, host sudo, image pull or shared cleanup is involved.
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
import xml.etree.ElementTree as ET


def command(argv, *, data=None, timeout=60, check=True):
    result = subprocess.run(argv, input=data, capture_output=True, timeout=timeout, check=False)
    if len(result.stdout) + len(result.stderr) > 1024 * 1024:
        raise RuntimeError('Native control output exceeded its budget.')
    if check and result.returncode:
        raise RuntimeError(f'Native control command exited {result.returncode}: ' + result.stderr.decode(errors='replace')[:2000])
    return result


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--postgres-image', required=True)
    parser.add_argument('--output-parent', required=True, type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', args.postgres_image) or not args.output_parent.is_dir():
        parser.error('An immutable existing image ID and existing output parent are required.')
    assert shutil.disk_usage(args.output_parent).free > 20 * 1024**3
    assert command(['docker', 'image', 'inspect', '--format', '{{.Id}}', args.postgres_image]).stdout.decode().strip() == args.postgres_image
    repo = Path(__file__).resolve().parents[2]
    paths = ['src/WhaleDeck.Domain/Entities/WebsiteDrafts.cs',
        'src/WhaleDeck.Application/Sites/IWebsiteDraftRepository.cs', 'src/WhaleDeck.Application/Sites/WebsiteDraftModels.cs',
        'src/WhaleDeck.Application/Sites/StaticSiteConfiguration.cs', 'src/WhaleDeck.Application/Sites/WebsiteHttpsRedirect.cs', 'src/WhaleDeck.Application/Sites/StaticSiteNginxConfiguration.cs',
        'src/WhaleDeck.Infrastructure/Persistence/WebsiteDraftRepository.cs',
        'src/WhaleDeck.Infrastructure/Persistence/PlatformDbContext.cs', 'src/WhaleDeck.Infrastructure/Persistence/PlatformDbContext.WebsiteDrafts.cs',
        'src/WhaleDeck.Infrastructure/Persistence/Migrations/WebsiteDraftSql.cs',
        'src/WhaleDeck.Infrastructure/Persistence/Migrations/PlatformDbContextModelSnapshot.cs',
        'tests/WhaleDeck.IntegrationTests/NativeWebsiteDraftRepositoryTests.cs', 'tests/WhaleDeck.IntegrationTests/WebsiteDraftModelTests.cs',
        'tests/WhaleDeck.UnitTests/Application/WebsiteDraftWriteTests.cs', '.github/workflows/website-drafts-native.yml']
    paths += ['src/WhaleDeck.Application/Sites/WebsiteAuthorization.cs', 'tests/WhaleDeck.UnitTests/Application/WebsiteAuthorizationTests.cs',
        'tests/WhaleDeck.IntegrationTests/WebsiteDraftSessionBindingModelTests.cs',
        'src/WhaleDeck.Application/Services/BffSessionValidation.cs', 'src/WhaleDeck.Infrastructure/Identity/MemoryBffSessionStorage.cs']
    paths += [str(path.relative_to(repo)) for path in (repo / 'src/WhaleDeck.Infrastructure/Persistence/Migrations').glob('*_WebsiteDraftCatalog*.cs')]
    paths += [str(path.relative_to(repo)) for path in (repo / 'src/WhaleDeck.Infrastructure/Persistence/Migrations').glob('*_WebsiteDraftSessionBindings*.cs')]
    paths += ['src/WhaleDeck.Domain/Entities/WebsitePublications.cs', 'src/WhaleDeck.Application/Sites/WebsitePublicationModels.cs',
        'src/WhaleDeck.Application/Sites/IWebsitePublicationRepository.cs', 'src/WhaleDeck.Application/Sites/StaticSiteRuntimePlan.cs',
        'src/WhaleDeck.Infrastructure/Persistence/WebsitePublicationRepository.cs', 'src/WhaleDeck.Infrastructure/Persistence/PlatformDbContext.WebsitePublications.cs',
        'src/WhaleDeck.Infrastructure/Persistence/Migrations/WebsitePublicationSql.cs',
        'tests/WhaleDeck.IntegrationTests/NativeWebsitePublicationRepositoryTests.cs', 'tests/WhaleDeck.UnitTests/Application/WebsitePublicationTests.cs', 'tests/WhaleDeck.IntegrationTests/WebsitePublicationModelTests.cs']
    paths += [str(path.relative_to(repo)) for path in (repo / 'src/WhaleDeck.Infrastructure/Persistence/Migrations').glob('*_WebsitePublicationIntents*.cs')]
    paths += ['src/WhaleDeck.Domain/Entities/WebsitePublicationPlan.cs', 'src/WhaleDeck.Application/Sites/WebsitePublicationPlanning.cs',
        'src/WhaleDeck.Infrastructure/Agent/WebsitePublicationPlanProtector.cs', 'src/WhaleDeck.Infrastructure/Persistence/WebsitePublicationRepository.Planning.cs',
        'src/WhaleDeck.Infrastructure/Persistence/Migrations/WebsitePublicationPlanSql.cs', 'tests/WhaleDeck.IntegrationTests/NativeWebsitePublicationPlanningTests.cs',
        'tests/WhaleDeck.IntegrationTests/WebsitePublicationPlanningTests.cs']
    paths += [str(path.relative_to(repo)) for path in (repo / 'src/WhaleDeck.Infrastructure/Persistence/Migrations').glob('*_WebsitePublicationPlans*.cs')]
    paths += ['src/WhaleDeck.Application/Sites/WebsitePublicationExecution.cs',
        'tests/WhaleDeck.UnitTests/Application/WebsitePublicationDispatchTests.cs']
    paths += ['src/WhaleDeck.Application/Sites/WebsiteManagement.cs',
        'src/WhaleDeck.Infrastructure/Persistence/WebsitePublicationRepository.Status.cs',
        'src/WhaleDeck.Infrastructure/WebsitePublicationRegistration.cs', 'src/WhaleDeck.Api/Program.cs',
        'src/WhaleDeck.Api/Middleware/TraceAndErrors.cs', 'src/WhaleDeck.Api/Controllers/WebsitesController.cs',
        'src/WhaleDeck.Api/Sites/WebsiteInputs.cs', 'src/WhaleDeck.Api/Sites/WebsiteInputFilters.cs',
        'tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.cs', 'tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.Fixture.cs',
        'tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.Backend.cs']
    paths += ['src/WhaleDeck.Application/Sites/WebsitePublicationJobDispatcher.cs', 'src/WhaleDeck.Application/Services/JobRetryService.cs',
        'src/WhaleDeck.Infrastructure/Persistence/JobRepository.cs', 'tests/WhaleDeck.UnitTests/Application/JobRetryServiceTests.cs']
    assert len(paths) == len(set(paths)) == 61
    # Include newly referenced TLS/certificate types and every formal migration as well.
    paths += sorted(str(path.relative_to(repo)) for base in ['src', 'tests'] for path in (repo / base).rglob('*')
                    if path.suffix in ('.cs', '.csproj') and not {'bin', 'obj'}.intersection(path.relative_to(repo).parts)
                    and str(path.relative_to(repo)) not in paths)
    assert len(paths) == len(set(paths))
    assert 'src/WhaleDeck.Infrastructure/Persistence/Migrations/WebsiteDraftTlsSql.cs' in paths
    frozen = {name: sha(repo / name) for name in paths}
    driver_sha = sha(Path(__file__).resolve())
    lab = Path(tempfile.mkdtemp(prefix='website-drafts-native.', dir=args.output_parent.resolve()))
    (lab / 'driver.py').write_bytes(Path(__file__).read_bytes())
    for index, name in enumerate(paths):
        (lab / f'source-{index:02d}-{Path(name).name}').write_bytes((repo / name).read_bytes())
    (lab / 'source-manifest.json').write_text(json.dumps(frozen, indent=2) + '\n')
    print(json.dumps({'lab': str(lab), 'status': 'preparing'}), flush=True)
    socket_parent = Path(tempfile.mkdtemp(prefix='wds.', dir='/tmp'))
    socket_dir = socket_parent / 's'
    socket_dir.mkdir()
    socket_dir.chmod(0o777)  # The parent remains 0700; only this user's private mount is shared with the guest UID.
    token = uuid.uuid4().hex
    database = 'wdv_sites_' + token[:16]
    upgrade_database = 'wdv_sites_' + token[16:]
    publication_database = 'wdv_sites_' + uuid.uuid4().hex[:16]
    planning_database = 'wdv_sites_' + uuid.uuid4().hex[:16]
    assert len({database, upgrade_database, publication_database, planning_database}) == 4
    evidence = {'scope': 'website-draft-and-publication-metadata-only; root receipts are explicit fixtures', 'image': args.postgres_image,
        'sourceSha256': frozen, 'driverSha256': driver_sha, 'database': database,
        'publicSiteApiAccepted': False, 'sitePublicationAccepted': False, 'wholeGoalComplete': False}
    cid = None
    try:
        created = command(['docker', 'create', '--name', 'whaledeck-qa-site-drafts-' + token,
            '--label', 'whaledeck.qa.website-drafts=' + token, '--network', 'none', '--read-only',
            '--user', '999:999', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges',
            '--memory', '768m', '--cpus', '1', '--pids-limit', '128',
            '--log-driver', 'local', '--log-opt', 'max-size=1m', '--log-opt', 'max-file=1', '--log-opt', 'compress=false',
            '--tmpfs', '/var/lib/postgresql:rw,noexec,nosuid,size=512m,uid=999,gid=999,mode=0700',
            '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777',
            '--mount', f'type=bind,src={socket_dir},dst=/var/run/postgresql',
            '-e', 'PGDATA=/var/lib/postgresql/18/docker', '-e', 'POSTGRES_HOST_AUTH_METHOD=trust',
            '-e', 'POSTGRES_INITDB_ARGS=--auth-local=trust', args.postgres_image,
            'postgres', '-c', 'listen_addresses=',
            '-c', 'unix_socket_permissions=0777', '-c', 'shared_buffers=64MB', '-c', 'max_connections=20'])
        cid = created.stdout.decode().strip()
        assert re.fullmatch('[a-f0-9]{64}', cid)
        evidence['containerId'] = cid
        evidence['ownershipToken'] = token
        command(['docker', 'start', cid])
        deadline = time.monotonic() + 120
        while True:
            ready = command(['docker', 'exec', cid, 'pg_isready', '-h', '/var/run/postgresql', '-U', 'postgres', '-d', 'postgres'], check=False)
            executable = command(['docker', 'exec', cid, 'readlink', '/proc/1/exe'], check=False).stdout.decode().strip()
            if ready.returncode == 0 and executable == '/usr/lib/postgresql/18/bin/postgres':
                break
            observed = json.loads(command(['docker', 'inspect', cid]).stdout)[0]['State']
            if not observed['Running']:
                evidence['actualPostgresExitCode'] = observed['ExitCode']
                raise RuntimeError('The original owned PostgreSQL exited during initialization; no native test was started.')
            if time.monotonic() > deadline:
                raise RuntimeError('The original owned PostgreSQL did not become ready within its bound.')
            time.sleep(1)
        state = json.loads(command(['docker', 'inspect', cid]).stdout)[0]
        assert state['Config']['Labels']['whaledeck.qa.website-drafts'] == token
        assert state['HostConfig']['NetworkMode'] == 'none' and not state['HostConfig']['PortBindings']
        assert state['HostConfig']['ReadonlyRootfs'] and state['HostConfig']['Memory'] == 768 * 1024**2
        assert state['Config']['User'] == '999:999'
        evidence['actualPostgresPidOneExecutable'] = executable
        sql = f'CREATE ROLE wd_site_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;\nCREATE DATABASE {database} OWNER wd_site_app;\nCREATE DATABASE {upgrade_database} OWNER wd_site_app;\nCREATE DATABASE {publication_database} OWNER wd_site_app;\nCREATE DATABASE {planning_database} OWNER wd_site_app;\n'
        command(['docker', 'exec', '-i', cid, 'psql', '-X', '-v', 'ON_ERROR_STOP=1', '-h', '/var/run/postgresql', '-U', 'postgres', '-d', 'postgres'], data=sql.encode())
        environment = dict(os.environ, WHALEDECK_NATIVE_SITE_DRAFT_CONNECTION=f'Host={socket_dir};Database={database};Username=wd_site_app;Pooling=false',
            WHALEDECK_NATIVE_SITE_DRAFT_UPGRADE_CONNECTION=f'Host={socket_dir};Database={upgrade_database};Username=wd_site_app;Pooling=false',
            WHALEDECK_NATIVE_SITE_PUBLICATION_CONNECTION=f'Host={socket_dir};Database={publication_database};Username=wd_site_app;Pooling=false',
            WHALEDECK_NATIVE_SITE_PLANNING_CONNECTION=f'Host={socket_dir};Database={planning_database};Username=wd_site_app;Pooling=false')
        argv = ['dotnet', 'test', str(repo / 'tests/WhaleDeck.IntegrationTests/WhaleDeck.IntegrationTests.csproj'),
            '-c', 'Release', '--no-restore', '--disable-build-servers', '-m:1', '--filter', 'FullyQualifiedName~NativeWebsiteDraftRepositoryTests|FullyQualifiedName~NativeWebsitePublicationRepositoryTests|FullyQualifiedName~NativeWebsitePublicationPlanningTests',
            '--results-directory', str(lab / 'results'), '--logger', 'trx;LogFileName=website-drafts.trx', '--logger', 'console;verbosity=minimal']
        with (lab / 'test.log').open('wb') as output:
            child = subprocess.Popen(argv, cwd=repo, env=environment, stdout=output, stderr=subprocess.STDOUT, start_new_session=True)
            evidence['testPid'] = child.pid
            deadline = time.monotonic() + 600
            while child.poll() is None:
                if time.monotonic() > deadline or (lab / 'test.log').stat().st_size > 8 * 1024**2:
                    os.killpg(child.pid, signal.SIGTERM)
                    evidence['actualTestOsExitCode'] = child.wait(timeout=30)
                    raise RuntimeError('The original native test exceeded its time/output budget; it was not relaunched.')
                time.sleep(0.25)
            evidence['actualTestOsExitCode'] = child.wait()
        assert evidence['actualTestOsExitCode'] == 0, 'Actual native test failed; original log and fixture are retained until cleanup.'
        report = lab / 'results/website-drafts.trx'
        tree = ET.parse(report).getroot()
        counters = next(item for item in tree.iter() if item.tag.endswith('Counters')).attrib
        assert counters['executed'] == counters['passed'] == counters['total'] == '4'
        assert counters['failed'] == counters['notExecuted'] == '0'
        tests = [item for item in tree.iter() if item.tag.endswith('UnitTestResult')]
        assert len(tests) == 4 and all(item.attrib['outcome'] == 'Passed' for item in tests)
        assert {item.attrib['testName'].split('.')[-1] for item in tests} == {
            'DraftsPersistAtomicallyWithReplayIsolationConflictsAndImmutableHistory',
            'ActualBffSessionBindingUpgradesWithoutRewritingHistoryAndLateRevocationRollsBack',
            'PublicationMetadataSeparatesFrozenDraftsAndRequiresExactReceiptsUnderHostFence',
            'SignedConfirmationAndExpiryResolutionSerializeRegistrationWithoutRenewalOrFalseAbsence'}
        evidence.update(nativePassed=True, actualApplicationOwnerAndFormalMigrationsPassed=True,
            actualTransactionsReplayConcurrentConflictsRollbackHistoryAndDownGuardPassed=True,
            actualBffBindingUpgradeHistoryPreservationAndAuthorizationRollbackPassed=True,
            actualPublicationMetadataAndSyntheticReceiptStateMachinePassed=True,
            actualSignedConfirmationExpiryGateAndLateAuthorizationRollbackPassed=True,
            actualConfirmedDispatchLostResponseAndReadOnlyReconciliationPassed=True,
            counters=counters, reportSha256=sha(report), testLogSha256=sha(lab / 'test.log'))
    except Exception as error:
        evidence['nativePassed'] = False
        evidence['failure'] = {'type': type(error).__name__, 'detail': str(error)[:2000]}
        raise
    finally:
        if cid:
            state = json.loads(command(['docker', 'inspect', cid]).stdout)[0]
            assert state['Config']['Labels']['whaledeck.qa.website-drafts'] == token
            try:
                logs = command(['docker', 'logs', cid])
                (lab / 'postgres.log').write_bytes(logs.stdout + logs.stderr)
            finally:
                command(['docker', 'rm', '-f', cid])
                evidence['exactOwnedContainerRemoved'] = True
        shutil.rmtree(socket_parent)
        evidence['exactPrivateSocketDirectoryRemoved'] = not socket_parent.exists()
        evidence['sourceAndDriverUnchanged'] = frozen == {name: sha(repo / name) for name in paths} and driver_sha == sha(Path(__file__).resolve())
        if not evidence['sourceAndDriverUnchanged']:
            evidence['nativePassed'] = False
            evidence['failure'] = {'type': 'SourceChanged', 'detail': 'Frozen native sources or driver changed during execution.'}
        (lab / 'result.json').write_text(json.dumps(evidence, indent=2) + '\n')
        print(json.dumps({'lab': str(lab), 'nativePassed': evidence.get('nativePassed', False)}), flush=True)
        assert evidence['sourceAndDriverUnchanged'], 'Frozen sources changed; this is not an accepted native result.'


if __name__ == '__main__':
    main()
