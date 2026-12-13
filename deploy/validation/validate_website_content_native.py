#!/usr/bin/env python3
"""Owned containers only: actual registered-file helper -> non-root Nginx403/200.

Backup device metadata is the explicit existing transport fixture. This is not
installed Authentik, the Worker HTTP workflow or whole-site publication proof.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[2]
CONTROL = r'''
import importlib.util,json,os,pathlib,shutil,sys
sys.path.insert(0,'/source/deploy/validation')
import test_file_operations as tests
driver=tests.driver
meta=pathlib.Path('/work/fixture.json')
if sys.argv[1]=='setup':
    case=tests.FileOperationTests('test_create_directory_permissions_and_replay_do_not_recreate');case.setUp()
    try:
        case.base.chmod(0o755);case.root.chmod(0o755)
        for path in ['11111111111141118111111111111111','11111111111141118111111111111111/public']:
            request=case.request(case.command('mkdir',target=path,mode='0755'))
            assert case.engine.apply(request)['state']=='Completed'
        index='11111111111141118111111111111111/public/index.html'
        body=b'website-content-native-approved\n'
        command=tests.common.FileTransportTests.command(case,body,name=index)
        assert driver.upload(command,tests.common.FileTransportTests.body(case,body))['state']=='Completed'
        foreign=case.root/'existing-private.txt';foreign.write_bytes(b'preserved-private');foreign.chmod(0o640)
        data={'base':str(case.base),'root':str(case.root),'registry':str(case.registry),'state':str(case.state),'index':index,
              'foreign':[foreign.stat().st_ino,foreign.stat().st_mode,foreign.read_bytes().hex()]}
        assert (case.root/index).stat().st_uid==0 and ((case.root/index).stat().st_mode&0o777)==0o600
        case.temporary._finalizer.detach()
        meta.write_text(json.dumps(data));meta.chmod(0o644)
        print(json.dumps(data))
    finally:
        case.backups.close()
        for patch in reversed(case.patches):patch.stop()
elif sys.argv[1]=='approve':
    data=json.loads(meta.read_text());driver.BASE=data['base'];driver.REGISTRY=data['registry'];driver.STATE=data['state']
    engine=tests.operations.FileOperations(driver)
    command={'kind':'chmod','sourceRootId':'test.shared','sourcePath':data['index'],'targetRootId':'','targetPath':'',
             'expectedVersion':driver.inspect({'rootId':'test.shared','path':data['index']})['version'],'mode':'0644'}
    request={'operationId':'22222222222242228222222222222222','owner':'A'*64,'plan':engine.plan(command)}
    receipt=engine.apply(request);assert receipt['state']=='Completed'
    index=pathlib.Path(data['root'])/data['index'];assert index.stat().st_uid==0 and (index.stat().st_mode&0o777)==0o644
    foreign=pathlib.Path(data['root'])/'existing-private.txt';assert [foreign.stat().st_ino,foreign.stat().st_mode,foreign.read_bytes().hex()]==data['foreign']
    assert engine.apply(request)['state']=='Completed'
    print(json.dumps({'receipt':receipt,'rootOwnerKept':True,'foreignFileKept':True,'replayWithoutRewrite':True}))
elif sys.argv[1]=='cleanup':
    data=json.loads(meta.read_text());base=pathlib.Path(data['base'])
    assert base.parent==pathlib.Path('/work') and base.name.startswith('wd-files-test-') and not base.is_symlink()
    shutil.rmtree(base);meta.unlink()
else:raise RuntimeError('Unknown QA action')
'''


def run(args, **options):
    return subprocess.run(args, capture_output=True, timeout=options.pop('timeout', 45), check=options.pop('check', True), **options)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--python-image', required=True)
    parser.add_argument('--nginx-image', required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    args = parser.parse_args()
    if os.geteuid() == 0 or not args.output_parent.is_dir() or any(not re.fullmatch(r'sha256:[a-f0-9]{64}', item) for item in (args.python_image, args.nginx_image)):
        parser.error('Use a non-root owner, an existing output parent and immutable existing image IDs.')
    assert shutil.disk_usage(args.output_parent).free > 20 * 1024**3
    for item in (args.python_image, args.nginx_image):
        assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', item]).stdout.decode().strip() == item
    lab = Path(tempfile.mkdtemp(prefix='website-content-native.', dir=args.output_parent.resolve()))
    source = lab / 'source'; work = lab / 'work'; work.mkdir(mode=0o755)
    sources = [*sorted((ROOT/'deploy/host').glob('*.py')), *[ROOT/'deploy/validation'/name for name in ('test_file_transport.py', 'test_file_operations.py', 'file_backup_fixture.py')]]
    hashes = {}
    for path in sources:
        relative = path.relative_to(ROOT); target = source / relative; target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, target); hashes[str(relative)] = hashlib.sha256(path.read_bytes()).hexdigest()
    (lab/'control.py').write_text(CONTROL)
    (lab/'nginx.conf').write_text('pid /tmp/nginx.pid; error_log stderr warn; events {} http { access_log off; client_body_temp_path /tmp/body; proxy_temp_path /tmp/proxy; fastcgi_temp_path /tmp/fastcgi; uwsgi_temp_path /tmp/uwsgi; scgi_temp_path /tmp/scgi; server { listen 127.0.0.1:18088; root /content/11111111111141118111111111111111/public; index index.html; } }\n')
    token = uuid.uuid4().hex; owned = []; helper = None; data = None
    report = {'scope': 'registered-root actual file helpers and readonly nonroot Nginx, synthetic backup device metadata; no installed BFF/Worker/Authentik claim', 'sources': hashes, 'driverSha256': hashlib.sha256(Path(__file__).read_bytes()).hexdigest(), 'pythonImage': args.python_image, 'nginxImage': args.nginx_image, 'http': [], 'qaLabel': token, 'ownedContainers': owned, 'containerConfigurations': []}
    def create(role, image, extra, command):
        cmd = ['docker', 'create', '--name', 'wd-site-content-' + token[:16] + '-' + role, '--label', 'io.whaledeck.qa.website-content=' + token,
               '--network', 'none', '--read-only', '--security-opt', 'no-new-privileges:true', '--cap-drop', 'ALL', '--pids-limit', '64', '--memory', '512m', '--cpus', '2', *extra, image, *command]
        cid = run(cmd).stdout.decode().strip(); owned.append(cid)
        item = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        assert item['Config']['Labels']['io.whaledeck.qa.website-content'] == token and item['HostConfig']['NetworkMode'] == 'none' and not item['HostConfig']['PortBindings']
        assert item['HostConfig']['ReadonlyRootfs'] and item['Config']['User'] == ('0:0' if role == 'root' else '65534:65534')
        assert all(mount['Source'] != '/var/run/docker.sock' for mount in item['Mounts'])
        if role == 'nginx': assert any(mount['Destination'] == '/content' and not mount['RW'] for mount in item['Mounts'])
        report['containerConfigurations'].append({'id': cid, 'role': role, 'user': item['Config']['User'], 'networkMode': item['HostConfig']['NetworkMode'], 'readOnlyRootfs': item['HostConfig']['ReadonlyRootfs'], 'portBindings': item['HostConfig']['PortBindings'], 'capDrop': item['HostConfig']['CapDrop'], 'securityOptions': item['HostConfig']['SecurityOpt'], 'mounts': item['Mounts']})
        run(['docker', 'start', cid]); return cid
    try:
        helper = create('root', args.python_image, ['--user', '0:0', *sum((['--cap-add', cap] for cap in ('CHOWN', 'DAC_OVERRIDE', 'FOWNER', 'SETUID', 'SETGID')), []),
            '--mount', f'type=bind,src={source},dst=/source,readonly', '--mount', f'type=bind,src={work},dst=/work', '--mount', f'type=bind,src={lab/"control.py"},dst=/qa/control.py,readonly',
            '--env', 'TMPDIR=/work', '--env', 'PYTHONDONTWRITEBYTECODE=1', '--entrypoint', 'python3'], ['-B', '-c', 'import time;time.sleep(3600)'])
        actual = run(['docker', 'exec', helper, 'python3', '-B', '/qa/control.py', 'setup']); (lab/'setup.log').write_bytes(actual.stdout + actual.stderr); data = json.loads(actual.stdout)
        relative = Path(data['root']).relative_to('/work'); root = work / relative
        server = create('nginx', args.nginx_image, ['--user', '65534:65534', '--tmpfs', '/tmp:rw,nosuid,nodev,size=16m',
            '--mount', f'type=bind,src={root},dst=/content,readonly', '--mount', f'type=bind,src={lab/"nginx.conf"},dst=/qa/nginx.conf,readonly', '--entrypoint', '/usr/sbin/nginx'], ['-c', '/qa/nginx.conf', '-g', 'daemon off;'])
        def http(expected):
            for attempt in range(20):
                response = run(['docker', 'exec', '--user', '65534:65534', server, 'wget', '-S', '-O', '-', 'http://127.0.0.1:18088/'], check=False)
                if b'Connection refused' not in response.stderr: break
                time.sleep(.1)
            raw = response.stdout + response.stderr; (lab/f'http-{expected}.log').write_bytes(raw)
            assert f'HTTP/1.1 {expected}'.encode() in raw, raw
            assert (response.returncode == 0) == (expected == 200)
            if expected == 200: assert response.stdout == b'website-content-native-approved\n'
            report['http'].append({'status': expected, 'actualExitCode': response.returncode, 'sha256': hashlib.sha256(raw).hexdigest()})
        http(403)
        actual = run(['docker', 'exec', helper, 'python3', '-B', '/qa/control.py', 'approve']); (lab/'approve.log').write_bytes(actual.stdout + actual.stderr); report['approval'] = json.loads(actual.stdout)
        http(200)
        for relative, digest in hashes.items():
            assert hashlib.sha256((ROOT/relative).read_bytes()).hexdigest() == digest and hashlib.sha256((source/relative).read_bytes()).hexdigest() == digest
        report['sourcesAndBackupsRehashed'] = True
        assert hashlib.sha256(Path(__file__).read_bytes()).hexdigest() == report['driverSha256']
    finally:
        for cid in list(reversed(owned)):
            if cid == helper and data is not None:
                result = run(['docker', 'exec', helper, 'python3', '-B', '/qa/control.py', 'cleanup'], check=False)
                report['privateFixtureCleanupExitCode'] = result.returncode
            run(['docker', 'rm', '-f', cid])
            missing = run(['docker', 'inspect', cid], check=False)
            assert missing.returncode != 0 and b'no such object' in missing.stderr.lower()
        report['exactContainersAbsent'] = len(owned)
        (lab/'report.json').write_text(json.dumps(report, indent=2) + '\n')
    assert report.get('sourcesAndBackupsRehashed') and report['privateFixtureCleanupExitCode'] == 0 and report['exactContainersAbsent'] == 2
    print(json.dumps({'lab': str(lab), 'http': report['http'], 'actualRootApproval': True, 'exactContainersAbsent': 2}))


if __name__ == '__main__': main()
