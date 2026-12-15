"""Read historical delivery retirement in an owned installed QA guest.

No clock changes, lifecycle inserts, cleanup calls or secret material reads.
"""
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import traceback
import uuid

MEDIA = Path('/mnt/wd-tavern-proof')
SOURCE = '94971aec9dd0df24a61c537157a07621420835ab'


def run(arguments, *, input=None):
    value = subprocess.run(arguments, input=input, capture_output=True, timeout=40)
    assert value.returncode == 0, 'RETENTION_OBSERVATION_COMMAND_FAILED'
    assert len(value.stdout) + len(value.stderr) <= 1024 * 1024
    return value.stdout


def instant(value):
    result = datetime.fromisoformat(value.replace('Z', '+00:00'))
    assert result.tzinfo is not None
    return result.astimezone(timezone.utc)


def main():
    assert len(sys.argv) == 1 and os.geteuid() == 0
    assert run(['systemd-detect-virt', '--vm']).strip() == b'kvm'
    assert not run(['ip', 'route', 'show', 'default']).strip()
    assert not any((path / 'device').exists() for path in Path('/sys/class/net').iterdir())
    path = MEDIA / 'retention-expected.json'
    info = path.lstat()
    assert stat.S_ISREG(info.st_mode) and info.st_uid == 0 and not info.st_mode & 0o022
    expected = json.loads(path.read_text())
    assert expected['source'] == SOURCE
    checkout = Path('/data/GitRepos/whale-deck')
    assert run(['git', '--no-optional-locks', '-C', str(checkout), 'rev-parse', 'HEAD']).decode().strip() == SOURCE
    for relative, digest in expected['productSourceSha256'].items():
        assert hashlib.sha256((checkout / relative).read_bytes()).hexdigest() == digest
    jobs = expected['procurementJobIds']
    assert len(jobs) == len(set(jobs)) == 7 and all(str(uuid.UUID(value)) == value for value in jobs)
    worker = json.loads(run(['docker', 'inspect', 'whaledeck-worker']))[0]
    assert worker['Id'] == expected['workerContainerId']
    assert re.fullmatch('[a-f0-9]{64}', expected['workerContainerId'])
    origin_path = MEDIA / 'retention-origin.json'
    origin_info = origin_path.lstat()
    assert stat.S_ISREG(origin_info.st_mode) and origin_info.st_uid == 0 and not origin_info.st_mode & 0o022
    origin_bytes = origin_path.read_bytes()
    assert hashlib.sha256(origin_bytes).hexdigest() == expected['historicalWorkerMetadataSha256']
    historical = json.loads(origin_bytes)
    assert historical['source'] == SOURCE and historical['workerContainerId'] == worker['Id']
    assert historical['readOnlyReader'] == 'debugfs'
    assert all(re.fullmatch('[a-f0-9]{64}', historical[name]) for name in ['parentDiskSha256', 'dockerMetadataSha256'])
    historical_postboot_start = instant(historical['postbootStartedAtUtc'])
    historical_postboot_finish = instant(historical['postbootFinishedAtUtc'])
    preboot_start = instant(historical['prebootWorkerStartedAtUtc'])
    preboot_finish = instant(historical['prebootWorkerStoppedAtUtc'])
    assert preboot_start < preboot_finish < historical_postboot_start < historical_postboot_finish
    assert historical_postboot_finish < instant(worker['State']['StartedAt'])
    assert worker['State']['Running'] and worker['State']['Health']['Status'] == 'healthy'
    assert worker['Config']['Labels']['org.opencontainers.image.revision'] == SOURCE
    assert not any(mount['Destination'] == '/var/lib/whaledeck/data-protection' for mount in worker['Mounts'])
    ids = ','.join("'" + value + "'::uuid" for value in jobs)
    # IDs come from the root-owned read-only QA manifest, after UUID validation.
    query = """
      BEGIN READ ONLY;
      SET LOCAL statement_timeout='5s';
      SET LOCAL lock_timeout='2s';
      WITH site AS (SELECT id FROM website_drafts WHERE display_name='本机HTTPS验证'),
      deliveries AS (
        SELECT plan_id FROM website_publication_deliveries
        UNION ALL SELECT plan_id FROM website_publication_delivery_retirements
      )
      SELECT json_build_object(
        'databaseNow',clock_timestamp(),
        'siteIds',(SELECT json_agg(id) FROM site),
        'globalDeliveriesEverCount',(SELECT count(*) FROM deliveries),
        'activePackages',(SELECT count(*) FROM website_publication_deliveries),
        'jobs',(SELECT json_agg(json_build_object('id',id,'state',state,'completedAtUtc',completed_at_utc) ORDER BY id)
                FROM operation_jobs WHERE id IN (JOB_IDS)),
        'plans',(SELECT json_agg(json_build_object('id',p.id,'planSha256',p.plan_sha256,'planState',p.state,
                 'action',i.action,'intentState',i.state,'createdAtUtc',i.created_at_utc,'completedAtUtc',i.completed_at_utc) ORDER BY p.created_at_utc)
                 FROM website_publication_plans p JOIN site s ON s.id=p.site_id
                 LEFT JOIN website_publication_intents i ON i.id=p.id),
        'retirements',(SELECT json_agg(json_build_object('planId',r.plan_id,'envelopeSha256',r.envelope_sha256,
                 'createdAtUtc',r.created_at_utc,'expiresAtUtc',r.expires_at_utc,'retiredAtUtc',r.retired_at_utc,
                 'auditActor',a.actor_subject,'auditAction',a.action,'auditTargetType',a.target_type,
                 'auditTargetId',a.target_id,'auditResult',a.result,'auditTrace',a.trace_id,
                 'auditOccurredAtUtc',a.occurred_at_utc,'auditEnvelopeSha256',a.detail_json->>'envelopeSha256',
                 'reason',a.detail_json->>'reason',
                 'preparedEnvelopeSha256',(SELECT x.detail_json->>'deliverySha256' FROM audit_events x
                    WHERE x.action='websites.publication.plan' AND x.result='Prepared'
                    AND x.detail_json->>'operationId'=p.id::text)) ORDER BY r.created_at_utc)
                 FROM website_publication_delivery_retirements r JOIN website_publication_plans p ON p.id=r.plan_id
                 JOIN site s ON s.id=p.site_id JOIN audit_events a ON a.id=r.audit_event_id)
      );
      COMMIT;
    """.replace('JOB_IDS', ids)
    value = json.loads(run(['docker', 'exec', '-i', '-u', 'postgres', 'database-platform-postgres',
                            'psql', '-qXAt', '--set=ON_ERROR_STOP=1', '-d', 'whaledeck'], input=query.encode()))
    print('WHALEDECK_RETENTION_READONLY_ROWS=' + json.dumps(value, separators=(',', ':')), flush=True)
    assert value['siteIds'] == [expected['siteId']]
    assert value['globalDeliveriesEverCount'] == 2 and value['activePackages'] == 0
    assert {row['id'] for row in value['jobs']} == set(jobs)
    assert sum(row['state'] == 'Succeeded' for row in value['jobs']) == 6
    assert sum(row['state'] == 'Failed' for row in value['jobs']) == 1
    before_reboot = max(instant(row['completedAtUtc']) for row in value['jobs'])
    plans = value['plans']
    assert len(plans) == 3 and all(row['planState'] == 'Registered' and row['intentState'] == 'Applied' for row in plans)
    publications = [row for row in plans if row['action'] == 'Publish']
    assert len(publications) == 2 and {row['id'] for row in publications} == set(expected['tlsPublicationIds'])
    last_publish = max(instant(row['completedAtUtc']) for row in publications)
    stop = next(row for row in plans if row['action'] == 'Unpublish')
    assert last_publish < historical_postboot_start <= instant(stop['createdAtUtc'])
    assert {row['planId'] for row in value['retirements']} == set(expected['tlsPublicationIds'])
    periodic = []
    postboot = []
    assert preboot_start < last_publish < preboot_finish
    for row in value['retirements']:
        assert re.fullmatch('[a-f0-9]{64}', row['envelopeSha256'])
        assert row['envelopeSha256'] == row['auditEnvelopeSha256'] == row['preparedEnvelopeSha256']
        assert row['auditActor'] == 'system:website-delivery-retention'
        assert row['auditAction'] == 'websites.publication.delivery.retire'
        assert row['auditTargetType'] == 'WebsitePublicationPlan' and row['auditTargetId'] == row['planId']
        assert row['auditResult'] == 'Retired' and row['auditTrace'] == 'website-delivery-retention'
        assert row['reason'] == 'ExpiredInactive'
        assert instant(row['retiredAtUtc']) == instant(row['auditOccurredAtUtc'])
        assert instant(row['expiresAtUtc']) <= instant(row['retiredAtUtc'])
        retired = instant(row['retiredAtUtc'])
        assert last_publish < retired < historical_postboot_finish
        if retired < preboot_finish:
            periodic.append(row['planId'])
        else:
            assert historical_postboot_start < retired
            postboot.append(row['planId'])
    assert periodic and len(periodic) + len(postboot) == len(value['retirements'])
    assert len(expected['privateCacheFiles']) == 4
    for name, metadata in expected['privateCacheFiles'].items():
        assert re.fullmatch(r'tls/[a-f0-9]{32}/[1-9][0-9]*-[a-f0-9]{64}/(?:fullchain|privkey)\.pem', name)
        file = Path('/var/lib/whaledeck-agent/sites') / name
        assert not file.is_symlink() and stat.S_ISREG(file.lstat().st_mode)
        assert hashlib.sha256(file.read_bytes()).hexdigest() == metadata['sha256']
        info = file.lstat()
        assert (info.st_uid, info.st_gid, stat.S_IMODE(info.st_mode)) == (metadata['uid'], metadata['gid'], metadata['mode'])
    result = {'passed': True, 'source': SOURCE, 'bootId': Path('/proc/sys/kernel/random/boot_id').read_text().strip(),
              'readOnlySql': True, 'clockChanged': False, 'retentionFunctionCalledByObserver': False,
              'retirementsPredateObserverBoot': True,
              'periodicRetirementBeforeOriginalRebootPlanIds': periodic,
              'retirementAfterOriginalRebootPlanIds': postboot,
              'postbootRetirementClassifiedAsPeriodic': False,
              'originalPrebootWorkerStartedAtUtc': preboot_start.isoformat(),
              'originalPrebootWorkerStoppedAtUtc': preboot_finish.isoformat(),
              'retirementsAfterAllForegroundTlsDeliveryCreation': True,
              'originalPrebootProcurementCompletedAtUtc': before_reboot.isoformat(),
              'originalPostbootWorkerStartedAtUtc': historical_postboot_start.isoformat(),
              'historicalWorkerMetadataFromReadOnlyOriginDisk': True,
              'historicalWorkerMetadataSha256': expected['historicalWorkerMetadataSha256'],
              'historicalParentDiskSha256': historical['parentDiskSha256'],
              'lastTlsPublicationCompletedAtUtc': last_publish.isoformat(), 'database': value,
              'originalAgentPrivateCacheUnchanged': True, 'workerHealthyAndExactSource': True,
              'workerWithoutApiDataProtectionMount': True, 'physicalWorkstationAccepted': False}
    print('WHALEDECK_INSTALLED_DELIVERY_RETENTION=' + json.dumps(result, separators=(',', ':')), flush=True)


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print('WHALEDECK_INSTALLED_DELIVERY_RETENTION_FAILED=' + json.dumps({'type': type(error).__name__, 'line': traceback.extract_tb(error.__traceback__)[-1].lineno}), flush=True)
        sys.exit(1)
