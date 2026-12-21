"""Test identity failure logging with a local nginx upstream and no external network."""
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import tempfile
import time
import uuid


def run(*args, data=None):
    return subprocess.run(['docker', *args], input=data, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                          timeout=30, check=True).stdout


def main():
    root = Path(__file__).resolve().parents[2]
    image = next(line.split('=', 1)[1] for line in (root/'.images.env.example').read_text().splitlines()
                 if line.startswith('NGINX_IMAGE='))
    assert re.fullmatch('nginx:[a-z0-9.-]+@sha256:[a-f0-9]{64}', image)
    config = (root/'deploy/gateway/nginx.conf').read_text()
    spec = importlib.util.spec_from_file_location('identity_logs', Path(__file__).with_name('installed_identity_failures.py'))
    collector = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(collector)
    name = 'wd-identity-log-' + uuid.uuid4().hex
    setup = 'touch /tmp/whaledeck-https-map.conf /tmp/whaledeck-ide-server.conf /tmp/whaledeck-panel-https.conf; '
    args = ['run', '--pull=never', '--network=none', '--user=101:101', '--read-only', '--cap-drop=ALL',
            '--security-opt=no-new-privileges', '--tmpfs=/tmp:rw,noexec,nosuid,size=16m']
    with tempfile.TemporaryDirectory(prefix='wd-identity-') as temp:
        path = Path(temp)/'nginx.conf'
        path.write_text(config)
        path.chmod(0o444)
        args += ['--mount', f'type=bind,src={path},dst=/etc/nginx/qa.conf,readonly', '--entrypoint=sh']
        run(*args, '--rm', image, '-ec', setup + 'exec nginx -c /etc/nginx/qa.conf -t')
        config = config.replace('worker_processes auto;', 'worker_processes 1;')
        config = config.replace('set $authentik_upstream http://authentik:9000;', '''
    set $authentik_upstream http://127.0.0.1:18082;
    if ($uri = /missing) { set $authentik_upstream http://127.0.0.1:18083; }
''')
        config = config.replace('  server {\n    listen 8080;', '''
  server {
    listen 127.0.0.1:18082;
    location = /ready { return 204; }
    location = /api/v3/flows/executor/private-marker { return 503; }
    location = /api/v3/flows/executor/normal { return 200; }
    location = /api/v3/flows/executor/denied { return 401; }
    location / { return 500; }
  }
  server {
    listen 8080;''')
        path.chmod(0o600)
        path.write_text(config)
        path.chmod(0o444)
        run(*args, '--rm', '--name', name, '-d', image, '-ec',
            setup + "exec nginx -c /etc/nginx/qa.conf -g 'daemon off;'")
        try:
            def request(method, url):
                body = b'private-marker' if method == 'POST' else b''
                data = (f'{method} {url}?state=private-marker HTTP/1.1\r\nHost: private-marker.invalid\r\n'
                        'Cookie: session=private-marker\r\nAuthorization: Bearer private-marker\r\n'
                        'Referer: https://private-marker.invalid/\r\nConnection: close\r\n'
                        f'Content-Length: {len(body)}\r\n\r\n').encode() + body
                result = run('exec', '-i', name, 'nc', '-w', '3', '127.0.0.1', '8081', data=data)
                return int(result.split(b' ', 2)[1])

            deadline = time.monotonic() + 12
            while True:
                try:
                    assert request('GET', '/ready') == 204
                    break
                except subprocess.CalledProcessError:
                    if time.monotonic() > deadline or run('inspect', '-f', '{{.State.Running}}', name).strip() != b'true':
                        raise
                    time.sleep(0.2)
            assert request('POST', '/api/v3/flows/executor/normal') == 200
            assert request('POST', '/api/v3/flows/executor/denied') == 401
            assert request('POST', '/api/v3/flows/executor/private-marker') == 503
            assert request('GET', '/private-marker') == 500
            assert request('GET', '/missing') == 502
            logs = subprocess.run(['docker','logs',name], capture_output=True, timeout=10, check=True)
            assert b'private-marker' not in logs.stdout + logs.stderr
            rows = [json.loads(line) for line in logs.stdout.splitlines()]
            assert [(r['status'],r['operation'],r['method']) for r in rows] == [
                (503,'flow','post'), (500,'other','get'), (502,'other','get')]
            for row in rows:
                assert set(row) == {'event','timestamp','status','operation','method','upstreamStatus','seconds',
                                    'connectSeconds','headerSeconds','responseSeconds'}
                assert row['event'] == 'identity_proxy_failure' and row['seconds'] >= 0
                assert 0 <= time.time() - row['timestamp'] < 60
                assert row['upstreamStatus'] == str(row['status'])
            assert float(rows[0]['headerSeconds']) >= 0 and rows[-1]['headerSeconds'] == '-'
            summary = collector.summarize(logs.stdout, int(time.time()) - 60, int(time.time()))
            assert summary['count'] == 3 and summary['flowPosts'] == 1
            assert summary['recent'][0]['headerMs'] is not None and summary['recent'][2]['headerMs'] is None
            assert 'private-marker' not in json.dumps(summary)
            print('nginx: 200/204/401 silent, 500/502/503 classified, no marker in either stream')
        finally:
            run('stop', '--time=5', name)


if __name__ == '__main__':
    main()
