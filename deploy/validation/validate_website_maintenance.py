"""Compare published MaintenanceHost builds using real Nginx and a delayed test API.

Pass two self-contained linux-x64 publish directories, a Python 3.12 glibc
image and a gateway image by local digest. The fixture publishes no host ports.
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack
from hashlib import sha256
import http.client
import http.server
import json
from pathlib import Path
import re
import subprocess
import sys
import threading
import time
import uuid


SITE = '82d39daa-836c-4a30-b05e-a62a57688b81'
SITES = '/api/v1/websites'
ACME = SITES + '/certificates/acme/' + SITE
SLOW = {
    'runtime': ('GET', SITES + '/runtime'),
    'traffic': ('GET', SITES + '/' + SITE + '/traffic?hours=24'),
    'expiry': ('GET', SITES + '/certificates/expiry'),
    'homepage': ('POST', SITES + '/' + SITE + '/homepage-checks'),
    'draft': ('PUT', SITES + '/' + SITE + '/draft'),
    'inspection': ('GET', SITES + '/certificates/' + SITE + '/inspection?expectedVersion=1'),
    'directory': ('POST', SITES + '/certificates/acme/directory'),
    'review': ('POST', ACME + '/review'),
    'complete': ('POST', ACME + '/complete'),
    'submit': ('POST', ACME + '/submit'),
    'jobs': ('GET', '/api/v1/jobs'),
}


CATALOG = {
    'workspace': ('GET', '/api/v1/development/workspaces/catalog'),
    'update': ('POST', '/api/v1/images/check-update'),
    'register': ('POST', '/api/v1/development/workspaces'),
    'pull': ('POST', '/api/v1/containers/pull'),
    'wrong-method': ('GET', '/api/v1/images/check-update'),
    'child': ('GET', '/api/v1/development/workspaces/catalog/other'),
}


class Upstream(http.server.BaseHTTPRequestHandler):
    hits = {}
    lock = threading.Lock()

    def log_message(self, *args):
        pass

    def handle_request(self):
        if self.path == '/counts':
            with self.lock:
                return self.reply(200, dict(self.hits))
        if self.path == '/health/live':
            return self.reply(200, {'ready': True})
        if self.path == SITES + '/certificates/changes/' + SITE:
            return self.reply(503, {'code': 'TEST_APPLICATION_BUSY'}, 'application/problem+json')
        if self.path == SITES + '/publications/' + SITE:
            return self.reply(504, '<html>test gateway</html>', 'text/html')
        if (self.command, self.path) not in SLOW.values():
            return self.reply(404, {})
        if self.headers.get('Host') != 'fixture.example:8080':
            return self.reply(400, {})
        name = next(k for k, pair in SLOW.items() if pair == (self.command, self.path))
        if self.command != 'GET':
            if self.headers.get('Idempotency-Key') != SITE or self.rfile.read(2) != b'{}':
                return self.reply(400, {})
        with self.lock:
            self.hits[name] = self.hits.get(name, 0) + 1
        time.sleep(17 if name == 'update' else 6.5)
        self.reply(200, {'name': name})

    do_GET = do_POST = do_PUT = handle_request

    def reply(self, status, value, media='application/json'):
        data = (value if isinstance(value, str) else json.dumps(value)).encode()
        try:
            self.send_response(status)
            self.send_header('Content-Type', media)
            self.send_header('Content-Length', str(len(data)))
            self.end_headers()
            self.wfile.write(data)
        except (BrokenPipeError, ConnectionResetError):
            pass


def request(method, path, *, direct=False, body=b'{}'):
    peer = http.client.HTTPConnection('api' if direct else '127.0.0.1', 8080, timeout=25)
    try:
        peer.request(method, path, body=None if method == 'GET' else body,
                     headers={'Host': 'fixture.example:8080', 'Idempotency-Key': SITE, 'Content-Type': 'application/json'})
        reply = peer.getresponse()
        return reply.status, reply.getheader('Content-Type', '').split(';')[0], reply.read(4096)
    finally:
        peer.close()


def client(old):
    for _ in range(180):
        try:
            if request('GET', '/health/live')[0] == 200:
                break
        except OSError:
            pass
        time.sleep(.25)
    else:
        raise RuntimeError('Proxy readiness check failed')

    def measure(name):
        start = time.monotonic()
        status, media, data = request(*SLOW[name])
        elapsed = round((time.monotonic() - start) * 1000)
        if old or name == 'jobs' or (SLOW is CATALOG and name not in ('workspace', 'update')):
            assert status == 503 and media == 'text/html' and '维护中'.encode() in data, (name, status, media)
        else:
            assert status == 200 and json.loads(data) == {'name': name}, (name, status, media)
        return name, {'status': status, 'elapsedMs': elapsed}

    with ThreadPoolExecutor(max_workers=len(SLOW)) as pool:
        results = dict(pool.map(measure, SLOW))
    status, media, data = request('GET', SITES + '/certificates/changes/' + SITE)
    assert (status, media, json.loads(data)) == (503, 'application/problem+json', {'code': 'TEST_APPLICATION_BUSY'})
    status, media, data = request('GET', SITES + '/publications/' + SITE)
    assert status == 503 and media == 'text/html' and '维护中'.encode() in data
    if not old and SLOW is not CATALOG:
        assert request('POST', ACME + '/review', body=b'X' * 8193)[0] == 413
    counts = json.loads(request('GET', '/counts', direct=True)[2])
    assert counts == dict.fromkeys(SLOW, 1), counts
    print(json.dumps({'results': results, 'requests': counts, 'problemPreserved': True, 'htmlTranslated': True}))


def docker(*args):
    proc = subprocess.run(['docker', *args], capture_output=True, text=True, timeout=100)
    if proc.returncode:
        # Report only fixed fixture locations and the failure class.
        frames = re.findall(r'File "/fixture.py", line ([0-9]+)', proc.stderr)
        kinds = re.findall(r'^(?:[a-z.]+\.)?([a-zA-Z]+(?:Error|Exception|Timeout|Disconnected)):', proc.stderr, re.M)
        raise RuntimeError((args[0], proc.returncode, frames[-5:], kinds[-1:]))
    return proc.stdout.strip()


def exercise(folder, old, args):
    with ExitStack() as cleanup:
        net = 'wd-website-proxy-' + uuid.uuid4().hex
        docker('network', 'create', '--internal', net)
        cleanup.callback(docker, 'network', 'rm', net)
        assert docker('network', 'inspect', '--format', '{{.Internal}}', net) == 'true'
        script = Path(__file__).resolve()

        fixture_mode = ['catalog'] if args.catalog else []

        def start(image, network, options, command):
            cid = docker('run', '-d', '--pull', 'never', '--network', network, '--user', '1000:1000',
                         '--read-only', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges',
                         '--pids-limit', '160', '--memory', '512m', '--cpus', '2',
                         '--tmpfs', '/tmp:rw,noexec,nosuid,nodev,size=32m,mode=1777',
                         '--mount', f'type=bind,src={script},dst=/fixture.py,readonly', *options, image, *command)
            assert re.fullmatch('[0-9a-f]{64}', cid)
            cleanup.callback(docker, 'rm', '-f', '-v', cid)
            assert docker('inspect', '--format', '{{len .HostConfig.PortBindings}}', cid) == '0'
            return cid

        start(args.python_image, net, ['--network-alias', 'api', '--entrypoint', 'python3'],
              ['-B', '-I', '/fixture.py', 'upstream', *fixture_mode])
        # The test gateway shares the maintenance network namespace. Its
        # loopback listeners stand in for the two Compose port mappings.
        config = args.previous_config if old else script.parents[1] / 'gateway/nginx.conf'
        gateway = start(args.gateway_image, net,
                        ['--mount', f'type=bind,src={config.resolve(strict=True)},dst=/gateway.conf,readonly',
                         '--entrypoint', 'sh'],
                        ['-ec', """sed 's/listen 8080;/listen 127.0.0.1:18080;/;s/listen 8081;/listen 127.0.0.1:18081;/;s/worker_processes auto;/worker_processes 2;/' /gateway.conf > /tmp/nginx.conf
touch /tmp/whaledeck-https-map.conf /tmp/whaledeck-ide-server.conf /tmp/whaledeck-panel-https.conf
exec nginx -c /tmp/nginx.conf -g 'daemon off;'"""])
        folder = folder.resolve(strict=True)
        service = start(args.python_image, 'container:' + gateway,
                        ['--mount', f'type=bind,src={folder},dst=/wd,readonly', '--workdir', '/wd',
                         '-e', 'DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1', '-e', 'DOTNET_EnableDiagnostics=0',
                         '--entrypoint', '/wd/WhaleDeck.MaintenanceHost'], [])
        result = json.loads(docker('exec', service, 'python3', '-B', '-I', '/fixture.py', 'old' if old else 'new', *fixture_mode))
        result['assemblySha256'] = sha256((folder / 'WhaleDeck.MaintenanceHost.dll').read_bytes()).hexdigest()
        result['nginxSha256'] = sha256(config.read_bytes()).hexdigest()
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalog', action='store_true', help='Test workspace catalog and image update timeouts')
    for name in ('previous', 'previous-config', 'candidate'):
        parser.add_argument('--' + name, type=Path, required=True)
    for name in ('python-image', 'gateway-image'):
        parser.add_argument('--' + name, required=True)
    args = parser.parse_args()
    for image in (args.python_image, args.gateway_image):
        if not re.fullmatch('sha256:[a-f0-9]{64}', image):
            parser.error('Use local immutable image IDs')
    old = exercise(args.previous, True, args)
    new = exercise(args.candidate, False, args)
    assert old['assemblySha256'] != new['assemblySha256']
    print(json.dumps({'previous': old, 'candidate': new, 'syntheticApi': True, 'hostPorts': 0}, indent=2))


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Assertions must be enabled')
    if sys.argv[1:] in (['upstream', 'catalog'], ['old', 'catalog'], ['new', 'catalog']):
        SLOW = CATALOG
        sys.argv.pop()
    if sys.argv[1:] in (['upstream'], ['old'], ['new']) and Path(__file__).resolve() != Path('/fixture.py'):
        raise SystemExit('The helper processes run inside the test containers only')
    if sys.argv[1:] == ['upstream']:
        http.server.ThreadingHTTPServer.request_queue_size = 32
        http.server.ThreadingHTTPServer(('0.0.0.0', 8080), Upstream).serve_forever()
    elif sys.argv[1:] in (['old'], ['new']):
        client(sys.argv[1] == 'old')
    else:
        main()
