#!/usr/bin/env python3
"""Exercise the static-site renderer in one owned, networkless nginx container.

This is component evidence, not a registered site/API/UI or installed-host acceptance.
No image pulls, host ports, Docker socket mounts, or existing resources are used.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile
import uuid
from xml.sax.saxutils import escape


def run(command, timeout=120, check=True):
    result = subprocess.run(command, capture_output=True, timeout=timeout, check=False)
    if len(result.stdout) + len(result.stderr) > 1024 * 1024:
        raise RuntimeError('Native component output exceeded its budget.')
    if check and result.returncode:
        raise RuntimeError(f'Native command exited {result.returncode}: ' + result.stderr.decode(errors='replace')[:2000])
    return result


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True, help='Already available immutable sha256 image ID containing nginx and BusyBox nc.')
    parser.add_argument('--output-parent', required=True, type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', args.image):
        parser.error('--image must be an immutable local image ID')
    if not args.output_parent.is_dir():
        parser.error('--output-parent must already exist')
    repo = Path(__file__).resolve().parents[2]
    sources = [repo / 'src/WhaleDeck.Application/Sites' / name for name in
               ['StaticSiteConfiguration.cs', 'WebsiteHttpsRedirect.cs', 'StaticSiteNginxConfiguration.cs', 'StaticSiteRuntimePlan.cs',
                'StaticSiteTlsConfiguration.cs', 'WebsiteCertificateMaterial.cs', 'WebsiteDraftTls.cs', 'SiteTlsReferenceBinding.cs']]
    bridge = repo / 'deploy/sites/run-nginx.sh'
    sources.append(bridge)
    run(['/bin/sh', '-n', str(bridge)])
    frozen = {str(path.relative_to(repo)): sha(path) for path in sources}
    driver_sha = sha(Path(__file__).resolve())
    assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', args.image]).stdout.decode().strip() == args.image
    lab = Path(tempfile.mkdtemp(prefix='static-sites-native.', dir=args.output_parent.resolve()))
    (lab / 'driver.py').write_bytes(Path(__file__).read_bytes())
    for path in sources:
        (lab / path.name).write_bytes(path.read_bytes())
    print(json.dumps({'lab': str(lab), 'status': 'preparing'}), flush=True)
    token = uuid.uuid4().hex
    config = lab / 'config'
    config.mkdir(mode=0o755)
    (config / 'run-nginx.sh').write_bytes(bridge.read_bytes())
    (config / 'run-nginx.sh').chmod(0o755)
    project = lab / 'probe'
    project.mkdir()
    (project / 'Probe.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
        '<OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>'
        '<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>'
        '<ItemGroup><ProjectReference Include="' + escape(str(repo / 'src/WhaleDeck.Application/WhaleDeck.Application.csproj'), {'"': '&quot;'}) +
        '" /></ItemGroup></Project>')
    (project / 'Program.cs').write_text('''using WhaleDeck.Application.Sites;
var first = Guid.Parse("11111111-1111-4111-8111-111111111111");
var second = Guid.Parse("22222222-2222-4222-8222-222222222222");
var third = Guid.Parse("33333333-3333-4333-8333-333333333333");
SiteListener v4 = new("0.0.0.0", 18080), v6 = new("::", 18082);
var configuration = StaticSiteConfiguration.Create([
    new(first, [v4, v6], ["one.example", "alias.example", "例子.测试", "::1"]),
    new(second, [new("0.0.0.0", 18081)], [], true),
    new(third, [v4, v6], ["other.example"])
], [new("0.0.0.0", 8080), new("::", 8080)]);
File.WriteAllText(args[0], StaticSiteNginxConfiguration.Render(configuration));
File.WriteAllText(args[0] + ".empty", StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create([], [])));
''')
    built = run(['dotnet', 'run', '--project', str(project / 'Probe.csproj'), '-c', 'Release', '--', str(config / 'sites.conf')], timeout=300)
    (lab / 'generator.log').write_bytes(built.stdout + built.stderr)
    global_config = '''worker_processes 1;
pid /tmp/nginx.pid;
error_log /dev/stderr crit;
events { worker_connections 64; }
http {
  include /etc/nginx/mime.types;
  default_type application/octet-stream;
  server_tokens off;
  client_body_temp_path /tmp/client;
  proxy_temp_path /tmp/proxy;
  fastcgi_temp_path /tmp/fastcgi;
  uwsgi_temp_path /tmp/uwsgi;
  scgi_temp_path /tmp/scgi;
  include /qa/sites.conf;
}
'''
    (config / 'nginx.conf').write_text(global_config)
    (config / 'empty.conf').write_text(global_config.replace('/qa/sites.conf;', '/qa/sites.conf.empty;'))
    root = lab / 'content'
    root.mkdir(mode=0o755)
    ids = ['11111111111141118111111111111111', '22222222222242228222222222222222', '33333333333343338333333333333333']
    for index, site_id in enumerate(ids, 1):
        public = root / 'sites' / site_id / 'public'
        public.mkdir(parents=True)
        (public / 'index.html').write_text(f'synthetic-site-{index}\n')
        (public / '.env').write_text('synthetic-hidden-marker\n')
        (public / 'folder').mkdir()
        (public / 'folder/index.html').write_text('synthetic-nested-index\n')
        (public / 'outside-link').symlink_to('../../../outside-marker.txt')
    (root / 'outside-marker.txt').write_text('synthetic-outside-marker\n')
    for path in root.rglob('*'):
        if not path.is_symlink():
            path.chmod(0o755 if path.is_dir() else 0o644)
    cid = None
    evidence = {'scope': 'static-renderer-native-component-only', 'image': args.image,
                'productionSourceSha256': frozen, 'driverSha256': driver_sha,
                'generatedIncludeSha256': sha(config / 'sites.conf'), 'requests': [],
                'installedHostAccepted': False, 'siteApiOrUiAccepted': False}
    try:
        created = run(['docker', 'create', '--name', 'whaledeck-qa-static-' + token,
            '--label', 'whaledeck.qa.static=' + token, '--network', 'none', '--read-only',
            '--user', '101:101', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges',
            '--pids-limit', '64', '--memory', '128m', '--cpus', '0.5', '--no-healthcheck',
            '--log-driver', 'local', '--log-opt', 'max-size=1m', '--log-opt', 'max-file=1', '--log-opt', 'compress=false',
            '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777',
            '--mount', f'type=bind,src={config},dst=/qa,readonly',
            '--mount', f'type=bind,src={root},dst=/srv/whaledeck,readonly',
            '--mount', f'type=bind,src={config / "nginx.conf"},dst=/etc/nginx/nginx.conf,readonly',
            '--entrypoint', '/qa/run-nginx.sh', args.image])
        cid = created.stdout.decode().strip()
        assert re.fullmatch('[a-f0-9]{64}', cid)
        evidence['containerId'] = cid
        evidence['ownershipLabelToken'] = token
        run(['docker', 'start', cid])
        inspected = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        assert inspected['Config']['Labels']['whaledeck.qa.static'] == token
        assert inspected['HostConfig']['NetworkMode'] == 'none' and not inspected['HostConfig']['PortBindings']
        assert inspected['HostConfig']['ReadonlyRootfs'] and inspected['Config']['User'] == '101:101'
        actual_pid_one_exe = run(['docker', 'exec', cid, 'readlink', '/proc/1/exe']).stdout.decode().strip()
        assert actual_pid_one_exe == '/usr/sbin/nginx'
        tested = run(['docker', 'exec', cid, 'nginx', '-t', '-c', '/qa/nginx.conf'])
        (lab / 'nginx-test.log').write_bytes(tested.stdout + tested.stderr)
        assert b'test is successful' in tested.stderr
        empty_test = run(['docker', 'exec', cid, 'nginx', '-t', '-c', '/qa/empty.conf'], check=False)
        (lab / 'empty-nginx-test.log').write_bytes(empty_test.stdout + empty_test.stderr)
        assert empty_test.returncode == 0, 'Deleting the last site must leave a valid nginx configuration.'
        evidence['actualEmptyConfigurationSyntaxPassed'] = True
        cases = [
            ('named', '127.0.0.1', 18080, 'one.example', '/', 'GET', 200, b'synthetic-site-1\n'),
            ('alias', '127.0.0.1', 18080, 'alias.example', '/', 'GET', 200, b'synthetic-site-1\n'),
            ('idna-alias', '127.0.0.1', 18080, 'xn--fsqu00a.xn--0zwm56d', '/', 'GET', 200, b'synthetic-site-1\n'),
            ('second-named', '127.0.0.1', 18080, 'other.example', '/', 'GET', 200, b'synthetic-site-3\n'),
            ('unknown-host', '127.0.0.1', 18080, 'unknown.example', '/', 'GET', 404, None),
            ('ip-not-implicit-default', '127.0.0.1', 18080, '127.0.0.1', '/', 'GET', 404, None),
            ('explicit-ip-default', '127.0.0.1', 18081, '127.0.0.1', '/', 'GET', 200, b'synthetic-site-2\n'),
            ('missing', '127.0.0.1', 18080, 'one.example', '/missing', 'GET', 404, None),
            ('hidden', '127.0.0.1', 18080, 'one.example', '/.env', 'GET', 404, None),
            ('symlink', '127.0.0.1', 18080, 'one.example', '/outside-link?syntheticPrivate=query-marker', 'GET', 404, None),
            ('post', '127.0.0.1', 18080, 'one.example', '/', 'POST', 405, None),
            ('head', '127.0.0.1', 18080, 'one.example', '/', 'HEAD', 200, b''),
            ('nested', '127.0.0.1', 18080, 'one.example', '/folder/', 'GET', 200, b'synthetic-nested-index\n'),
            ('private-query', '127.0.0.1', 18080, 'one.example', '/?syntheticPrivate=query-marker', 'GET', 200, b'synthetic-site-1\n'),
            ('ipv6-named', '::1', 18082, 'one.example', '/', 'GET', 200, b'synthetic-site-1\n'),
            ('ipv6-other', '::1', 18082, 'other.example', '/', 'GET', 200, b'synthetic-site-3\n'),
            ('ipv6-literal-host', '::1', 18082, '[::1]', '/', 'GET', 200, b'synthetic-site-1\n'),
            ('ipv6-unmatched', '::1', 18082, 'unmatched.example', '/', 'GET', 404, None)]
        for name, address, port, host, path, method, expected, body in cases:
            request = f'{method} {path} HTTP/1.1\r\nHost: {host}\r\nCookie: syntheticPrivate=cookie-marker\r\nAuthorization: Bearer synthetic-authorization-marker\r\nConnection: close\r\nContent-Length: 0\r\n\r\n'
            response = run(['docker', 'exec', cid, '/bin/sh', '-c',
                'printf "%s" "$1" | nc -w 5 "$2" "$3"', 'static-qa', request, address, str(port)], timeout=15).stdout
            headers, actual_body = response.split(b'\r\n\r\n', 1)
            actual = int(headers.split(b' ', 2)[1])
            assert actual == expected, (name, actual, expected)
            if body is not None:
                assert actual_body == body, name
            assert b'synthetic-hidden-marker' not in response and b'synthetic-outside-marker' not in response
            assert b'X-Content-Type-Options: nosniff' in headers or expected == 404 and name in ['unknown-host', 'ip-not-implicit-default', 'ipv6-unmatched']
            evidence['requests'].append({'case': name, 'status': actual, 'responseSha256': hashlib.sha256(response).hexdigest()})
        run(['docker', 'stop', '--time', '10', cid])
        logs = run(['docker', 'logs', cid])
        (lab / 'access.ndjson').write_bytes(logs.stdout)
        (lab / 'stderr.log').write_bytes(logs.stderr)
        rows = [json.loads(line) for line in logs.stdout.splitlines()]
        assert len(rows) == len(cases)
        assert all(set(row) == {'site', 'status', 'bytes', 'seconds'} for row in rows)
        for marker in [b'query-marker', b'cookie-marker', b'synthetic-authorization-marker', b'/outside-link', b'/missing']:
            assert marker not in logs.stdout + logs.stderr
        diagnostics = [json.loads(line) for line in logs.stderr.splitlines()]
        assert diagnostics, 'The symlink rejection must still produce an observable fault.'
        assert all(row == {'component': 'WhaleDeck.SiteHost', 'eventId': 1801,
                          'level': 'Error', 'category': 'nginx_diagnostic'} for row in diagnostics)
        evidence['nginxSyntaxPassed'] = True
        evidence['actualIpv4AndIpv6HttpPassed'] = True
        evidence['structuredAccessRecords'] = len(rows)
        evidence['structuredDiagnosticRecords'] = len(diagnostics)
        evidence['actualContainerPidOneExecutable'] = actual_pid_one_exe
        evidence['requestPrivateValuesAbsentFromFixtureLogs'] = True
        evidence['nativeComponentPassed'] = True
    except Exception as error:
        evidence['nativeComponentPassed'] = False
        evidence['failure'] = {'type': type(error).__name__, 'detail': str(error)[:2000]}
        raise
    finally:
        if cid:
            current = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            assert current['Config']['Labels']['whaledeck.qa.static'] == token
            run(['docker', 'rm', '-f', cid])
            evidence['exactOwnedContainerRemoved'] = True
        evidence['productionSourcesUnchanged'] = frozen == {str(path.relative_to(repo)): sha(path) for path in sources}
        assert evidence['productionSourcesUnchanged'] and sha(Path(__file__).resolve()) == driver_sha
        (lab / 'result.json').write_text(json.dumps(evidence, indent=2) + '\n')
        print(json.dumps({'lab': str(lab), 'passed': evidence.get('nativeComponentPassed', False)}), flush=True)


if __name__ == '__main__':
    main()
