#!/usr/bin/env python3
"""Run Pebble and the ASP.NET test process next to the pinned Nginx image on isolated loopback."""
import argparse
from contextlib import contextmanager
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import uuid

from validate_website_acme_native import PEBBLE, SCRIPT, postgres, remove_owned

NGINX = 'sha256:5616878291a2eed594aee8db4dade5878cf7edcb475e59193904b198d9b830de'
CONFIG = '''
set -eu
while [ ! -s /runtime/nginx.conf ]; do sleep 0.1; done
nginx -t -c /runtime/nginx.conf
exec nginx -c /runtime/nginx.conf -g 'daemon off;'
'''


@contextmanager
def owned(tag, args):
    cid = subprocess.check_output(['docker', 'create', '--user', f'{os.getuid()}:{os.getgid()}',
        '--label', 'whaledeck.qa.acme=' + tag, '--read-only', '--security-opt', 'no-new-privileges',
        '--cap-drop', 'ALL', '--memory', '1g', '--cpus', '2', '--pids-limit', '160',
        '--tmpfs', '/tmp:rw,nosuid,nodev,size=256m,mode=1777', '--log-driver', 'none', *args], text=True).strip()
    assert re.fullmatch(r'[a-f0-9]{64}', cid)
    try:
        yield cid
    finally:
        remove_owned(cid, tag)


def inspect(cid):
    state = json.loads(subprocess.check_output(['docker', 'inspect', cid]))[0]
    assert not state['HostConfig']['PortBindings'] and state['HostConfig']['ReadonlyRootfs']
    return state


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--pebble', type=Path, required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    parser.add_argument('--sdk-image', required=True)
    parser.add_argument('--postgres-image', required=True)
    args = parser.parse_args()
    if not __debug__ or os.getuid() == 0:
        raise RuntimeError('Requires unprivileged Python with assertions enabled')
    assert re.fullmatch('sha256:[a-f0-9]{64}', args.sdk_image)
    pebble = args.pebble.resolve(strict=True)
    assert sha256(pebble.read_bytes()).hexdigest() == PEBBLE
    repo = Path(__file__).resolve().parents[2]
    suite = repo / 'tests/WhaleDeck.IntegrationTests/bin/Release/net10.0'
    lab = Path(tempfile.mkdtemp(prefix='website-http01.', dir=args.output_parent.resolve()))
    print(lab, flush=True)
    files = [Path(__file__).resolve(), Path(__file__).with_name('validate_website_acme_native.py'),
             *repo.glob('src/WhaleDeck.*/Sites/*.cs'), *suite.glob('WhaleDeck.*.dll'),
             *repo.glob('src/WhaleDeck.Agent/Services/WebsitePublication*.cs'),
             *repo.glob('src/WhaleDeck.Infrastructure/Agent/AgentGateway.Website*.cs'),
             *repo.glob('src/WhaleDeck.Infrastructure/Persistence/WebsiteAcme*.cs'),
             repo / 'src/WhaleDeck.Agent/Services/CapabilitySecurity.cs',
             repo / 'src/WhaleDeck.Agent/Services/AgentGrpcService.cs',
             repo / 'src/WhaleDeck.Contracts/WebsiteHttp01Binding.cs',
             repo / 'src/WhaleDeck.Contracts/Protos/website_publication.proto',
             repo / 'src/WhaleDeck.Infrastructure/WebsitePublicationRegistration.cs',
             repo / 'src/WhaleDeck.Infrastructure/Persistence/WebsiteCertificateRepository.cs',
             repo / 'src/WhaleDeck.Application/Services/NotificationSources.cs',
             repo / 'src/WhaleDeck.Api/Program.cs',
             repo / 'src/WhaleDeck.Domain/Entities/WebsiteAcmeRecords.cs',
             repo / 'src/WhaleDeck.Infrastructure/Persistence/PlatformDbContext.WebsiteAcme.cs',
             *repo.glob('src/WhaleDeck.Infrastructure/Persistence/Migrations/*WebsiteAcme*.cs'),
             repo / 'src/WhaleDeck.Api/Controllers/WebsiteAcmeController.cs',
             repo / 'tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.Fixture.cs',
             repo / 'tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.Http01.cs',
             repo / 'tests/WhaleDeck.IntegrationTests/NativeWebsiteHttp01Tests.cs']
    before = {str(p.relative_to(repo)): sha256(p.read_bytes()).hexdigest() for p in files}
    (lab / 'manifest.json').write_text(json.dumps(before, indent=2))
    root = lab / 'runtime'
    root.mkdir(mode=0o700)
    (root / 'content').mkdir(mode=0o700)
    tag = uuid.uuid4().hex
    script = SCRIPT.replace('"httpPort":5002', '"httpPort":20000').replace('NativeWebsiteAcmeTests', 'NativeWebsiteHttp01Tests')
    assert script.count('"httpPort":20000') == 1
    script = script.replace('"httpPort":20000', '"httpPort":20000,"profiles":{"default":{"description":"QA","validityPeriod":120}}')
    with postgres(args.postgres_image, tag) as mounts, owned(tag, ['--network', 'none', '--add-host', 'alpha.whaledeck.test:127.0.0.1',
                     '--add-host', 'beta.whaledeck.test:127.0.0.1',
                     '--mount', f'type=bind,src={root},dst=/runtime,readonly',
                     '--mount', f'type=bind,src={root}/content,dst=/srv/whaledeck/sites,readonly',
                     '--entrypoint', '/bin/sh', 'nginx@' + NGINX, '-c', CONFIG]) as nginx:
        assert inspect(nginx)['HostConfig']['NetworkMode'] == 'none'
        subprocess.run(['docker', 'start', nginx], check=True, capture_output=True)
        with owned(tag, ['--network', 'container:' + nginx, *mounts,
                         '-e', 'WHALEDECK_HTTP01_PEER_GID=' + str(os.getgid()),
                         '--mount', f'type=bind,src={root},dst=/runtime',
                         '--mount', f'type=bind,src={suite},dst=/suite,readonly',
                         '--mount', f'type=bind,src={pebble},dst=/pebble,readonly',
                         '-e', 'HOME=/tmp', '-e', 'DOTNET_CLI_TELEMETRY_OPTOUT=1', '-e', 'DOTNET_NOLOGO=1',
                         '-e', 'WHALEDECK_ISOLATED_HTTP01=1', '-e', 'PEBBLE_VA_NOSLEEP=1',
                         '-e', 'PEBBLE_WFE_NONCEREJECT=0', '-e', 'PEBBLE_AUTHZREUSE=0',
                         args.sdk_image, 'sh', '-c', script]) as sdk:
            state = inspect(sdk)
            assert state['HostConfig']['NetworkMode'] == 'container:' + nginx
            assert not any(v.startswith('PEBBLE_VA_ALWAYS_VALID=') for v in state['Config']['Env'])
            result = subprocess.run(['docker', 'start', '-a', sdk], timeout=360, capture_output=True)
            (lab / 'test.log').write_bytes(result.stdout + result.stderr)
            result.check_returncode()
            assert re.search(rb'Failed:\s+0, Passed:\s+1, Skipped:\s+0, Total:\s+1\b', result.stdout)
            assert inspect(nginx)['State']['Running']
    assert before == {str(p.relative_to(repo)): sha256(p.read_bytes()).hexdigest() for p in files}
    evidence = dict(passed=True, nginx=NGINX, pebble=PEBBLE, sdk=args.sdk_image, hostPorts=False, publicOrder=False, postgres=args.postgres_image, privateRpc=True, bff=True,
                    backgroundVerification=True, sessionRevoked=True, exclusiveClaim=True, receiptRecovered=True,
                    renewalLifetimeSeconds=120, renewedAfterLogout=True, renewalCancellation=True, renewalAdminRevoked=True,
                    renewalDowngradeRefused=True, manualReplacementClearedGrant=True)
    (lab / 'result.json').write_text(json.dumps(evidence, indent=2))
    print(json.dumps(evidence))


if __name__ == '__main__':
    main()
