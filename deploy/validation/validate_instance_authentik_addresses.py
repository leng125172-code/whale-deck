#!/usr/bin/env python3
"""Actual cached identity image and PostgreSQL; disposable resources only.

No real account, exposed port, external network, package installation or image
pull is used. Credential values stay in memory; evidence stores digests only.
This does not replace the installed BFF or clean online/offline VM acceptance.
"""


def main():
    from pathlib import Path
    import subprocess, json, os, time, tempfile, uuid, hashlib, shlex, sys
    os.umask(63)
    import argparse
    parser = argparse.ArgumentParser(description='Isolated cached Authentik/PostgreSQL address and credential lifecycle validation')
    parser.add_argument('--evidence-directory', required=True, type=Path)
    arguments = parser.parse_args()
    q = arguments.evidence_directory.resolve()
    prefix = 'identity-address-lifecycle'
    root = Path(__file__).resolve().parents[2]
    if not q.is_dir() or q.is_symlink() or any(q.iterdir()) or (q.stat().st_uid != os.getuid()) or q.stat().st_mode & 63:
        raise ValueError('Provide a fresh, private, owned evidence directory')
    image = '1jlddiirq5at1e3bd0-ghcr.xuanyuan.run/goauthentik/server:2026.8.3@sha256:ab9b4e8cc4ab3f8d1198d2db6aeea66bafea1963b3f2843589e0d163f97d9849'
    sock = Path(tempfile.mkdtemp(prefix='wdaddr.', dir='/var/tmp'))
    db = 'addr_' + uuid.uuid4().hex[:16]
    cid = None
    names = []
    steps = []
    profile = {'schemaVersion': 1, 'internalPanelOrigin': 'http://10.32.4.7:8080', 'externalPanelOrigin': 'http://10.32.4.8:8080', 'internalAuthority': 'http://10.32.4.7:8081/application/o/whaledeck-internal/', 'externalAuthority': 'http://10.32.4.8:8081/application/o/whaledeck-external/'}
    started = time.time()

    def call(command, **kw):
        return subprocess.run(command, capture_output=True, timeout=kw.pop('timeout', 180), **kw)

    def auth(stage, command, source=None, profile_value=None, detached=False, rotate=False):
        name = 'wdaddr-' + uuid.uuid4().hex
        names.append(name)
        args = ['docker', 'run', '--rm', '--name', name, '--pull', 'never', '--network', 'none', '--read-only', '--cpus', '2', '--memory', '1g', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges', '--tmpfs', '/tmp:rw,mode=1777,size=128m', '--tmpfs', '/data:rw,mode=1777,size=128m', '--mount', 'type=bind,src=' + str(sock) + ',dst=/var/run/postgresql', '-i']
        settings = {'AUTHENTIK_POSTGRESQL__HOST': '/var/run/postgresql', 'AUTHENTIK_POSTGRESQL__NAME': db, 'AUTHENTIK_POSTGRESQL__USER': 'postgres', 'AUTHENTIK_POSTGRESQL__PASSWORD': 'SYNTHETIC_UNUSED', 'AUTHENTIK_SECRET_KEY': 'SYNTHETIC_INSTANCE_ADDRESS_QA_ONLY_0123456789abcdef0123456789abcdef', 'AUTHENTIK_LOG_LEVEL': 'warning', 'AUTHENTIK_DISABLE_STARTUP_ANALYTICS': 'true', 'AUTHENTIK_DISABLE_UPDATE_CHECK': 'true', 'AUTHENTIK_ERROR_REPORTING__ENABLED': 'false', 'WHALEDECK_BOOTSTRAP_OIDC_DEFAULTS': 'true'}
        settings['WHALEDECK_ROTATE_API_TOKEN'] = 'true' if rotate else 'false'
        if profile_value is not None:
            settings['WHALEDECK_INSTANCE_ADDRESS_PROFILE'] = json.dumps(profile_value, separators=(',', ':'))
        for key, value in settings.items():
            args += ['-e', key + '=' + value]
        if detached:
            args.insert(2, '-d')
        args += ['--entrypoint', 'ak', image, *command]
        try:
            r = call(args, input=source, timeout=240)
        finally:
            if not detached:
                subprocess.run(['docker', 'rm', '-f', name], capture_output=True)
        item = {'stage': stage, 'exitCode': r.returncode, 'stdoutSha256': hashlib.sha256(r.stdout).hexdigest(), 'stderrSha256': hashlib.sha256(r.stderr).hexdigest()}
        steps.append(item)
        if r.returncode:
            errors = r.stderr.decode(errors='replace').splitlines()
            allowed = [l for l in errors if 'FieldError:' in l or 'Error:' in l or l.startswith('  File ')]
            (q / (prefix + '-' + stage + '-failure.txt')).write_text('\n'.join(allowed[-18:]))
        return r
    try:
        r = call(['docker', 'run', '-d', '--pull', 'never', '--network', 'none', '--user', str(os.getuid()) + ':' + str(os.getgid()), '--mount', 'type=bind,src=' + str(sock) + ',dst=/var/run/postgresql', '--tmpfs', '/var/lib/postgresql/data:rw,mode=1777,size=512m', '-e', 'PGDATA=/var/lib/postgresql/data/pgdata', '-e', 'POSTGRES_DB=' + db, '-e', 'POSTGRES_HOST_AUTH_METHOD=trust', 'postgres@sha256:d74eeac9a635390a49bc21bd49fccd973de707e2a53a76ac49b552b8712ec46f', '-c', 'listen_addresses='])
        assert r.returncode == 0
        cid = r.stdout.decode().strip()
        (q / (prefix + '-container.txt')).write_text(cid)
        (q / (prefix + '-socket.txt')).write_text(str(sock))
        for _ in range(35):
            if call(['docker', 'exec', cid, 'pg_isready', '-h', '/var/run/postgresql', '-U', 'postgres', '-d', db], timeout=10).returncode == 0:
                break
            time.sleep(1)
        r = auth('startup', ['server'], detached=True)
        assert r.returncode == 0, 'Actual Authentik server did not start'
        server_name = names[-1]
        (q / (prefix + '-auth-server.txt')).write_text(server_name)
        ready = False
        for _ in range(150):
            if call(['docker', 'exec', server_name, 'ak', 'healthcheck'], timeout=15).returncode == 0:
                ready = True
                break
            state = call(['docker', 'inspect', '--format', '{{.State.Running}}', server_name], timeout=10)
            if state.stdout.strip() != b'true':
                break
            time.sleep(1)
        if not ready:
            logs = call(['docker', 'logs', '--tail', '80', server_name])
            safe = [line for line in (logs.stdout + logs.stderr).decode(errors='replace').splitlines() if 'Error:' in line or 'failed' in line.lower()]
            (q / (prefix + '-startup-failure.txt')).write_text('\n'.join(safe[-15:]))
        assert ready, 'Actual Authentik server did not reach its own health check'
        seed = b"from authentik.core.models import User, Group\nfrom authentik.crypto.builder import CertificateBuilder\nu,_=User.objects.get_or_create(username='akadmin', defaults={'name':'Synthetic QA Admin','is_active':True})\nu.set_password('SYNTHETIC_PRIVATE_QA_ONLY');u.save()\ng,_=Group.objects.get_or_create(name='authentik Admins',defaults={'is_superuser':True});u.groups.add(g)\nfrom authentik.crypto.models import CertificateKeyPair\nCertificateKeyPair.objects.filter(name='authentik Internal JWT Certificate').update(name='WhaleDeck QA custom signing key')\nif not CertificateKeyPair.objects.filter(name='WhaleDeck QA custom signing key').exists():\n b=CertificateBuilder('WhaleDeck QA custom signing key');b.build();b.save()\nprint('QA_SEED_READY')\n"
        r = auth('seed', ['shell', '--no-startup', '--no-imports'], seed)
        assert r.returncode == 0 and b'QA_SEED_READY' in r.stdout, 'Actual Authentik seed failed'
        source = subprocess.check_output(['python3', '-I', str(root / 'deploy/install/instance-addresses.py'), 'provisioning-source', '--script', str(root / 'deploy/install/provision-authentik.py')])
        r = auth('provision', ['shell', '--no-startup', '--no-imports'], source, profile)
        if r.returncode:
            check = b"from authentik.providers.oauth2.models import OAuth2Provider\nfrom authentik.core.models import Token\nassert OAuth2Provider.objects.count()==0\nassert not Token.objects.filter(identifier='whaledeck-api').exists()\nprint('QA_ROLLBACK_VERIFIED')\n"
            verified = auth('rollback', ['shell', '--no-startup', '--no-imports'], check)
            assert verified.returncode == 0 and b'QA_ROLLBACK_VERIFIED' in verified.stdout
            raise RuntimeError('Provisioning failed; real empty-provider/token rollback verified')
        values = {}
        for line in r.stdout.decode().splitlines():
            if line.startswith('WHALEDECK_'):
                key, value = shlex.split(line)[0].split('=', 1)
                values[key] = value
        assert len(values) == 8 and values['WHALEDECK_OIDC_INTERNAL_AUTHORITY'] == profile['internalAuthority'] and (values['WHALEDECK_OIDC_EXTERNAL_AUTHORITY'] == profile['externalAuthority'])
        snapshot_code = b"import hashlib,json\nfrom authentik.core.models import Application,Token,User\nfrom authentik.providers.oauth2.models import OAuth2Provider\nrows=[]\nfor p in OAuth2Provider.objects.filter(name__in=['Whale Deck Internal','Whale Deck External']).order_by('name'):\n rows.append({'id':p.pk,'name':p.name,'clientIdHash':hashlib.sha256(p.client_id.encode()).hexdigest(),'secretHash':hashlib.sha256(p.client_secret.encode()).hexdigest(),'redirects':p._redirect_uris,'subject':p.sub_mode,'issuer':p.issuer_mode,'signingKey':str(p.signing_key_id),'grants':p.grant_types,'scopes':sorted(str(x) for x in p.property_mappings.values_list('pk',flat=True))})\napps=list(Application.objects.filter(slug__in=['whaledeck-internal','whaledeck-external']).order_by('slug').values('slug','name','meta_launch_url','meta_description','provider_id'))\nt=Token.objects.get(identifier='whaledeck-api');u=User.objects.get(username='akadmin')\nprint('QA_SNAPSHOT='+json.dumps({'providers':rows,'apps':apps,'tokenHash':hashlib.sha256(t.key.encode()).hexdigest(),'tokenUser':t.user_id,'tokenIntent':t.intent,'expiring':t.expiring,'groups':sorted(str(x) for x in u.groups.values_list('pk',flat=True))},sort_keys=True))\n"

        def parse_values(reply):
            return {key: value for line in reply.stdout.decode().splitlines() if line.startswith('WHALEDECK_') for key, value in [shlex.split(line)[0].split('=', 1)]}

        def snapshot(stage):
            reply = auth(stage, ['shell', '--no-startup', '--no-imports'], snapshot_code)
            assert reply.returncode == 0, 'Actual identity snapshot failed'
            return json.loads(next((line.removeprefix('QA_SNAPSHOT=') for line in reply.stdout.decode().splitlines() if line.startswith('QA_SNAPSHOT='))))
        initial = snapshot('initial-snapshot')
        for row in initial['providers']:
            name = 'internal' if row['name'].endswith('Internal') else 'external'
            assert row['subject'] == 'user_uuid' and row['issuer'] == 'per_provider' and (len(row['scopes']) == 3)
            explicit = [item['url'] for item in row['redirects'] if item['matching_mode'] == 'strict' and item['redirect_uri_type'] == 'authorization']
            assert explicit == [profile[name + 'PanelOrigin'] + '/signin-oidc/' + name]
        replay = auth('replay', ['shell', '--no-startup', '--no-imports'], source, profile)
        assert replay.returncode == 0 and parse_values(replay) == values
        assert snapshot('replay-snapshot') == initial
        custom = b"from authentik.core.models import Application\nfrom authentik.providers.oauth2.models import OAuth2Provider\np=OAuth2Provider.objects.get(name='Whale Deck External');p._redirect_uris=[*p._redirect_uris,{'matching_mode':'strict','redirect_uri_type':'authorization','url':'http://10.32.4.99:8080/signin-oidc/external'}];p.save(update_fields=['_redirect_uris'])\na=Application.objects.get(slug='whaledeck-external');a.name='Synthetic custom title';a.meta_description='Synthetic custom description';a.meta_launch_url='http://10.32.4.99:8080/custom';a.save(update_fields=['name','meta_description','meta_launch_url'])\n"
        assert auth('customize', ['shell', '--no-startup', '--no-imports'], custom).returncode == 0
        before_rotate = snapshot('before-rotation')
        rotated = auth('rotate', ['shell', '--no-startup', '--no-imports'], source, profile, rotate=True)
        assert rotated.returncode == 0
        next_values = parse_values(rotated)
        assert len(next_values) == 8 and next_values['WHALEDECK_AUTHENTIK_API_TOKEN'] != values['WHALEDECK_AUTHENTIK_API_TOKEN']
        for key in values:
            if key != 'WHALEDECK_AUTHENTIK_API_TOKEN':
                assert values[key] == next_values[key]
        after_rotate = snapshot('after-rotation')
        assert after_rotate['tokenHash'] != before_rotate['tokenHash']
        assert {k: v for k, v in after_rotate.items() if k != 'tokenHash'} == {k: v for k, v in before_rotate.items() if k != 'tokenHash'}
        invalid_secret = b'from authentik.providers.oauth2.models import OAuth2Provider\np=OAuth2Provider.objects.get(name=\'Whale Deck External\');p.client_secret="SYNTHETIC_UNSUPPORTED_QUOTE\'";p.save(update_fields=[\'client_secret\'])\n'
        assert auth('invalid-private-output', ['shell', '--no-startup', '--no-imports'], invalid_secret).returncode == 0
        before_failure = snapshot('before-failed-rotation')
        rejected = auth('rejected-rotate', ['shell', '--no-startup', '--no-imports'], source, profile, rotate=True)
        assert rejected.returncode != 0
        steps[-1]['expectedFailure'] = True
        assert snapshot('failed-rotation-rollback') == before_failure
        assert call(['docker', 'exec', server_name, 'ak', 'healthcheck'], timeout=15).returncode == 0
        print(json.dumps({'passed': True, 'steps': steps, 'profileSourceSha256': hashlib.sha256(source).hexdigest(), 'privateFieldCount': len(values), 'replayStable': True, 'rotationPreservedCustomizedMetadata': True, 'rotationFailureRolledBack': True, 'elapsedSeconds': time.time() - started}))
    finally:
        for name in names:
            subprocess.run(['docker', 'rm', '-f', name], capture_output=True)
        if cid:
            state = call(['docker', 'inspect', '--format', '{{json .State}}', cid])
            (q / (prefix + '-postgres-state.json')).write_bytes(state.stdout)
            subprocess.run(['docker', 'rm', '-f', cid], capture_output=True)
        if sock.exists():
            for item in sock.iterdir():
                assert item.name in ('.s.PGSQL.5432', '.s.PGSQL.5432.lock')
                item.unlink()
            sock.rmdir()
        (q / (prefix + '-steps.json')).write_text(json.dumps(steps, indent=2))

if __name__ == "__main__":
    main()
