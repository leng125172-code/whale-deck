#!/usr/bin/env python3
"""Check rendered TLS with an owned networkless Nginx container and synthetic keys.

No host ports, trust-store changes, image pulls, production resources or saved credentials.
This tests encrypted transfer, the private cache and TLS; it does not prove installed RPC delivery or publication.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import select
import shutil
import ssl
import subprocess
import tempfile
import time
import uuid
import warnings


def run(command, *, timeout=60, check=True, input=None):
    result = subprocess.run(command, input=input, capture_output=True, timeout=timeout, check=False)
    assert len(result.stdout) + len(result.stderr) <= 1024 * 1024, 'Output budget exceeded'
    if check and result.returncode:
        raise RuntimeError(f'{Path(command[0]).name} exit {result.returncode}')
    return result


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def nginx_workers(cid, deadline=None):
    def inspect(arguments, check=True):
        remaining = 60 if deadline is None else deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError('Nginx worker observation exceeded the reload budget')
        return run(['docker', 'exec', cid, '/bin/busybox', *arguments], timeout=remaining, check=check)

    children = inspect(['cat', '/proc/1/task/1/children']).stdout.split()
    assert len(children) <= 63
    workers = {}
    for raw in children:
        assert re.fullmatch(rb'[1-9][0-9]{0,9}', raw)
        pid = raw.decode('ascii')
        process = inspect(['cat', '/proc/' + pid + '/stat'], check=False)
        if process.returncode:
            assert inspect(['test', '-e', '/proc/' + pid], check=False).returncode == 1
            continue
        fields = process.stdout.decode().split(') ', 1)[1].split()
        assert len(fields) >= 20 and fields[19].isdigit()
        if fields[0] == 'Z':
            continue
        command = inspect(['cat', '/proc/' + pid + '/cmdline'], check=False)
        if command.returncode:
            assert inspect(['test', '-e', '/proc/' + pid], check=False).returncode == 1
            continue
        if command.stdout.startswith(b'nginx: worker process'):
            workers[pid] = fields[19]
    return workers


def wait_for_worker_retirement(previous, observe, deadline, *, now=time.monotonic, pause=time.sleep):
    assert previous, 'Reload requires observed original workers'
    while True:
        if now() >= deadline:
            raise TimeoutError('Original Nginx workers did not retire within the reload budget')
        current = observe()
        remaining = deadline - now()
        if remaining > 0 and current and all(current.get(pid) != started for pid, started in previous.items()):
            return current
        if remaining <= 0:
            raise TimeoutError('Original Nginx workers did not retire within the reload budget')
        pause(min(0.02, remaining))


def exchange(cid, port, host, context, *, sni=None):
    """TLS over an owned docker-exec nc pipe; no host socket or virtual NIC is needed."""
    incoming, outgoing = ssl.MemoryBIO(), ssl.MemoryBIO()
    stream = context.wrap_bio(incoming, outgoing, server_side=False, server_hostname=sni)
    child = subprocess.Popen(['docker', 'exec', '-i', cid, '/bin/busybox', 'nc', '-w', '2', '127.0.0.1', str(port)],
                             stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    deadline, received, sent = time.monotonic() + 10, 0, 0

    def flush():
        nonlocal sent
        while outgoing.pending:
            data = outgoing.read()
            child.stdin.write(data)
            child.stdin.flush()
            sent += len(data)

    def drive(action):
        nonlocal received
        while True:
            if time.monotonic() >= deadline:
                raise TimeoutError('TLS exchange budget exceeded')
            try:
                value = action()
                flush()
                return value
            except ssl.SSLWantReadError:
                flush()
                ready, _, _ = select.select([child.stdout], [], [], max(0, deadline - time.monotonic()))
                if not ready:
                    raise TimeoutError('TLS pipe read budget exceeded')
                data = os.read(child.stdout.fileno(), 65536)
                received += len(data)
                if not data:
                    raise EOFError('TLS pipe ended without the expected response')
                if received > 256 * 1024:
                    raise RuntimeError('TLS response budget exceeded')
                incoming.write(data)

    try:
        drive(stream.do_handshake)
        fingerprint = hashlib.sha256(stream.getpeercert(binary_form=True)).hexdigest()
        request = f'GET /?syntheticPrivate=tls-query-marker HTTP/1.1\r\nHost: {host}\r\nCookie: tls-cookie-marker\r\nConnection: close\r\n\r\n'.encode()
        offset = 0
        while offset < len(request):
            offset += drive(lambda: stream.write(request[offset:]))
        response = bytearray()
        while True:
            block = drive(lambda: stream.read(65536))
            if not block:
                break
            response.extend(block)
            if len(response) > 65536:
                raise RuntimeError('HTTP response budget exceeded')
        return {'protocol': stream.version(), 'leafSha256': fingerprint, 'bytesSent': sent, 'bytesReceived': received}, bytes(response)
    finally:
        child.stdin.close()
        try:
            child.wait(timeout=3)
        except subprocess.TimeoutExpired:
            child.kill()
            child.wait(timeout=3)
        child.stdout.close()
        child.stderr.close()


def context_for(chain_path, protocol=None):
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.load_verify_locations(cafile=str(chain_path))
    if protocol is not None:
        context.minimum_version = context.maximum_version = protocol
    return context


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True)
    parser.add_argument('--output-parent', required=True, type=Path)
    args = parser.parse_args()
    if os.geteuid() == 0 or not re.fullmatch(r'sha256:[a-f0-9]{64}', args.image) or not args.output_parent.is_dir():
        parser.error('Use a non-root owner, an immutable available image and an existing output directory')
    assert shutil.disk_usage(args.output_parent).free >= 20 * 1024**3
    image = json.loads(run(['docker', 'image', 'inspect', args.image]).stdout)[0]
    assert image['Id'] == args.image and image['Os'] == 'linux'
    repo = Path(__file__).resolve().parents[2]
    names = ['StaticSiteConfiguration.cs', 'WebsiteHttpsRedirect.cs', 'StaticSiteRuntimePlan.cs', 'StaticSiteTlsConfiguration.cs',
             'StaticSiteNginxConfiguration.cs', 'WebsiteCertificateMaterial.cs', 'WebsiteDraftTls.cs', 'SiteTlsReferenceBinding.cs',
             'WebsiteCertificateDelivery.cs']
    agent_names = ['SitePublicationFiles.cs', 'SitePublicationFiles.Tls.cs', 'SiteTlsCertificateStore.cs']
    paths = [f'src/WhaleDeck.Application/Sites/{name}' for name in names] + [
        f'src/WhaleDeck.Agent/Sites/{name}' for name in agent_names] + [
        'deploy/validation/StaticSiteTlsProbe.cs', 'deploy/sites/run-nginx.sh', 'Directory.Build.props', 'global.json']
    frozen = {name: sha(repo / name) for name in paths}
    driver_sha = sha(Path(__file__).resolve())
    lab = Path(tempfile.mkdtemp(prefix='site-tls-native.', dir=args.output_parent.resolve()))
    print(json.dumps({'lab': str(lab), 'status': 'preparing'}), flush=True)
    (lab / 'driver.py').write_bytes(Path(__file__).read_bytes())
    for name in paths:
        (lab / Path(name).name).write_bytes((repo / name).read_bytes())
    project = lab / 'probe'
    project.mkdir()
    for name in names:
        (project / name).write_bytes((repo / 'src/WhaleDeck.Application/Sites' / name).read_bytes())
    for name in agent_names:
        (project / name).write_bytes((repo / 'src/WhaleDeck.Agent/Sites' / name).read_bytes())
    (project / 'Program.cs').write_bytes((repo / 'deploy/validation/StaticSiteTlsProbe.cs').read_bytes())
    (project / 'Probe.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
        '<OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
        '<NoWarn>CA1416</NoWarn></PropertyGroup></Project>')
    runtime = lab / 'runtime'
    runtime.mkdir(mode=0o700)
    content = lab / 'content'
    content.mkdir(mode=0o755)
    token, cid = uuid.uuid4().hex, None
    evidence = {'scope': 'static-site-tls-configuration-only', 'sourceSha256': frozen, 'driverSha256': driver_sha,
                'image': args.image, 'requests': [], 'refusals': [], 'installedHostAccepted': False,
                'privateKeyDeliveryAccepted': False, 'siteApiOrUiAccepted': False, 'status': 'preparing'}
    try:
        build = run(['dotnet', 'build', str(project / 'Probe.csproj'), '-c', 'Release'], timeout=180, check=False)
        (lab / 'build.log').write_bytes(build.stdout + build.stderr)
        evidence['buildExitCode'] = build.returncode
        assert build.returncode == 0, 'TLS fixture compilation failed; see build.log'
        generated = run(['dotnet', str(project / 'bin/Release/net10.0/Probe.dll'), str(runtime)], check=False)
        (lab / 'generate.log').write_bytes(generated.stdout + generated.stderr)
        evidence['generatorExitCode'] = generated.returncode
        assert generated.returncode == 0, 'TLS fixture generation failed; see generate.log'
        public = json.loads((runtime / 'public.json').read_text())
        assert len(public['encryptedCacheReceipts']) == 6
        assert [row['State'] for row in public['encryptedCacheReceipts']].count('Stored') == 4
        assert [row['State'] for row in public['encryptedCacheReceipts']].count('Present') == 2
        evidence['encryptedEnvelopeToPrivateCacheAccepted'] = True
        (lab / 'public.json').write_bytes((runtime / 'public.json').read_bytes())
        keys = list(runtime.glob('tls/*/*/privkey.pem'))
        assert len(keys) == 4 and all(path.stat().st_uid == os.geteuid() and path.stat().st_mode & 0o777 == 0o600 for path in keys)
        evidence['syntheticPrivateKeyFilesPrivate'] = True
        for certificate in public['initial']['certificates']:
            public_dir = content / certificate['SiteId'].replace('-', '') / 'public'
            public_dir.mkdir(parents=True, mode=0o755)
            (public_dir / 'index.html').write_text('synthetic-tls-' + certificate['SiteId'] + '\n')
        global_config = '''worker_processes 1;
pid /tmp/nginx.pid;
error_log /dev/stderr warn;
events { worker_connections 64; }
http {
  default_type text/plain;
  client_body_temp_path /tmp/body;
  proxy_temp_path /tmp/proxy;
  fastcgi_temp_path /tmp/fastcgi;
  uwsgi_temp_path /tmp/uwsgi;
  scgi_temp_path /tmp/scgi;
  include /runtime/sites.conf;
}
'''
        (runtime / 'nginx.conf').write_text(global_config)
        for name in ['next', 'invalid-key']:
            (runtime / ('nginx-' + name + '.conf')).write_text(global_config.replace('sites.conf;', 'sites-' + name + '.conf;'))
        (runtime / 'run-nginx.sh').write_bytes((repo / 'deploy/sites/run-nginx.sh').read_bytes())
        (runtime / 'run-nginx.sh').chmod(0o700)
        cid = run(['docker', 'create', '--name', 'whaledeck-qa-tls-' + token, '--label', 'whaledeck.qa.tls=' + token,
            '--pull', 'never', '--network', 'none', '--read-only', '--user', f'{os.geteuid()}:{os.getegid()}',
            '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges', '--pids-limit', '64', '--memory', '128m', '--cpus', '0.5',
            '--no-healthcheck', '--log-driver', 'local', '--log-opt', 'max-size=1m', '--log-opt', 'max-file=1',
            '--log-opt', 'compress=false', '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777',
            '--mount', f'type=bind,src={runtime},dst=/runtime,readonly',
            '--mount', f'type=bind,src={content},dst=/srv/whaledeck/sites,readonly',
            '--mount', f'type=bind,src={runtime / "nginx.conf"},dst=/etc/nginx/nginx.conf,readonly',
            '--entrypoint', '/runtime/run-nginx.sh', args.image]).stdout.decode().strip()
        assert re.fullmatch('[a-f0-9]{64}', cid)
        evidence['containerId'], evidence['ownershipToken'] = cid, token
        run(['docker', 'start', cid])
        state = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        (lab / 'container-before.json').write_text(json.dumps(state, indent=2) + '\n')
        assert state['HostConfig']['NetworkMode'] == 'none' and not state['HostConfig']['PortBindings']
        assert state['HostConfig']['ReadonlyRootfs'] and state['Config']['User'] == f'{os.geteuid()}:{os.getegid()}'
        evidence['networklessUnprivilegedReadOnly'] = True
        assert run(['docker', 'exec', cid, '/bin/busybox', 'readlink', '/proc/1/exe']).stdout.strip() == b'/usr/sbin/nginx'
        tested = run(['docker', 'exec', cid, 'nginx', '-t', '-c', '/runtime/nginx.conf'])
        (lab / 'nginx-test.log').write_bytes(tested.stdout + tested.stderr)
        assert b'test is successful' in tested.stderr

        def certificate(phase, position):
            return public[phase]['certificates'][position]

        def chain(row):
            return runtime / row['Directory'][len('/runtime/'):] / 'fullchain.pem'

        def request(name, phase, position, host, *, port='https', sni=None, protocol=None):
            row = certificate(phase, position)
            result, response = exchange(cid, public['ports'][port], host, context_for(chain(row), protocol), sni=sni)
            headers, body = response.split(b'\r\n\r\n', 1)
            assert headers.startswith(b'HTTP/1.1 200 '), name
            assert result['leafSha256'] == row['LeafSha256'], name
            assert body == ('synthetic-tls-' + row['SiteId'] + '\n').encode(), name
            assert ('X-WhaleDeck-Site-Generation: ' + public[phase]['Generation']).encode() in headers
            evidence['requests'].append({'case': name, **result, 'responseSha256': hashlib.sha256(response).hexdigest()})

        request('rsa-tls12', 'initial', 0, 'one.example', sni='one.example', protocol=ssl.TLSVersion.TLSv1_2)
        request('rsa-alias-tls13', 'initial', 0, 'alias.example', sni='alias.example', protocol=ssl.TLSVersion.TLSv1_3)
        request('ecdsa-sni-tls12', 'initial', 1, 'other.example', sni='other.example', protocol=ssl.TLSVersion.TLSv1_2)
        request('ecdsa-sni-tls13', 'initial', 1, 'other.example', sni='other.example', protocol=ssl.TLSVersion.TLSv1_3)
        request('ipv4-san-without-sni', 'initial', 2, '127.0.0.1', port='ip', sni='127.0.0.1')
        request('ipv6-san-without-sni', 'initial', 2, '[::1]', port='ip', sni='::1')

        def refused(name, context, sni, expected, port='https'):
            try:
                exchange(cid, public['ports'][port], 'one.example', context, sni=sni)
            except ssl.SSLError as error:
                assert error.reason == expected, (name, error.reason)
                evidence['refusals'].append({'case': name, 'reason': error.reason})
            else:
                raise AssertionError(name + ' unexpectedly accepted')

        unchecked = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        unchecked.check_hostname = False
        unchecked.verify_mode = ssl.CERT_NONE
        refused('unknown-sni', unchecked, 'unknown.example', 'TLSV1_UNRECOGNIZED_NAME')
        refused('no-sni-on-named-socket', unchecked, None, 'TLSV1_UNRECOGNIZED_NAME')
        refused('untrusted-certificate', context_for(chain(certificate('initial', 1))), 'one.example', 'CERTIFICATE_VERIFY_FAILED')
        refused('wrong-ip-san', context_for(chain(certificate('initial', 2))), '127.0.0.2', 'CERTIFICATE_VERIFY_FAILED', port='ip')
        for protocol, name in [(ssl.TLSVersion.TLSv1, 'tls10'), (ssl.TLSVersion.TLSv1_1, 'tls11')]:
            with warnings.catch_warnings():
                warnings.simplefilter('ignore', DeprecationWarning)
                old = context_for(chain(certificate('initial', 0)), protocol)
            old.set_ciphers('ALL:@SECLEVEL=0')
            refused(name, old, 'one.example', 'TLSV1_ALERT_PROTOCOL_VERSION')

        plaintext = run(['docker', 'exec', '-i', cid, '/bin/busybox', 'nc', '-w', '2', '127.0.0.1', str(public['ports']['http'])],
                        input=b'GET / HTTP/1.1\r\nHost: one.example\r\nConnection: close\r\n\r\n').stdout
        assert plaintext.startswith(b'HTTP/1.1 200 ') and b'Location:' not in plaintext
        evidence['httpStillUsableWithoutRedirect'] = True
        before = sha(runtime / 'sites.conf')
        invalid = run(['docker', 'exec', cid, 'nginx', '-t', '-c', '/runtime/nginx-invalid-key.conf'], check=False)
        (lab / 'nginx-invalid-key.log').write_bytes(invalid.stdout + invalid.stderr)
        assert invalid.returncode != 0 and b'key values mismatch' in invalid.stderr and sha(runtime / 'sites.conf') == before
        evidence['activeIncludeSha256AfterRejectedCandidate'] = before
        request('invalid-candidate-kept-original', 'initial', 0, 'one.example', sni='one.example')
        evidence['wrongPrivateKeyCandidateRejectedWithoutActiveChange'] = True
        run(['docker', 'exec', cid, 'nginx', '-t', '-c', '/runtime/nginx-next.conf'])
        workers_before = nginx_workers(cid)
        assert workers_before
        os.replace(runtime / 'sites-next.conf', runtime / 'sites.conf')
        run(['docker', 'exec', cid, '/bin/busybox', 'kill', '-HUP', '1'])
        deadline = time.monotonic() + 5
        workers_after = wait_for_worker_retirement(workers_before, lambda: nginx_workers(cid, deadline), deadline)
        evidence['oldWorkersBeforeReload'] = workers_before
        evidence['workersAfterReload'] = workers_after
        evidence['reloadOldWorkersRetired'] = True
        while True:
            try:
                request('rotated-certificate', 'next', 0, 'one.example', sni='one.example')
                break
            except (ssl.SSLError, AssertionError):
                if time.monotonic() >= deadline:
                    raise
        request('other-site-kept-after-rotation', 'next', 1, 'other.example', sni='other.example')
        run(['docker', 'restart', '--time', '5', cid])
        restarted = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        (lab / 'container-restarted.json').write_text(json.dumps(restarted, indent=2) + '\n')
        assert restarted['State']['Pid'] != state['State']['Pid'] and restarted['State']['StartedAt'] != state['State']['StartedAt']
        request('actual-process-restart-kept-rotation', 'next', 0, 'one.example', sni='one.example')
        evidence['actualSameContainerRestartKeptRotation'] = True
        run(['docker', 'stop', '--time', '5', cid])
        logs = run(['docker', 'logs', cid])
        (lab / 'access.ndjson').write_bytes(logs.stdout)
        (lab / 'diagnostics.ndjson').write_bytes(logs.stderr)
        rows = logs.stdout.splitlines()
        assert len(rows) == 11
        evidence['structuredAccessRecords'] = len(rows)
        for line in rows:
            assert set(json.loads(line)) == {'site', 'status', 'bytes', 'seconds'}
        for line in logs.stderr.splitlines():
            assert json.loads(line) == {'component': 'WhaleDeck.SiteHost', 'eventId': 1801, 'level': 'Error', 'category': 'nginx_diagnostic'}
        assert all(marker not in logs.stdout + logs.stderr for marker in [b'tls-query-marker', b'tls-cookie-marker', b'PRIVATE KEY'])
        evidence['structuredLogsExcludePrivateInput'] = True
        evidence['status'] = 'passed'
    except Exception as error:
        evidence['status'] = 'failed'
        evidence['failure'] = {'type': type(error).__name__, 'detail': str(error)[:1000]}
        raise
    finally:
        if cid:
            current = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            assert current['Config']['Labels']['whaledeck.qa.tls'] == token
            run(['docker', 'rm', '-f', cid])
            assert run(['docker', 'inspect', cid], check=False).returncode != 0
            evidence['exactOwnedContainerRemoved'] = True
        keys = list(runtime.glob('tls/*/*/privkey.pem'))
        for path in keys:
            path.unlink()
        evidence['syntheticPrivateKeyFilesRemoved'] = len(keys)
        evidence['sourceUnchanged'] = frozen == {name: sha(repo / name) for name in paths} and sha(Path(__file__).resolve()) == driver_sha
        assert evidence['sourceUnchanged']
        (lab / 'result.json').write_text(json.dumps(evidence, indent=2) + '\n')
        print(json.dumps({'lab': str(lab), 'status': evidence['status']}), flush=True)


if __name__ == '__main__':
    main()
