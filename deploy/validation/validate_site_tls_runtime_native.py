#!/usr/bin/env python3
"""Exercise production TLS readiness and recovery in one owned, private Nginx runtime.

Uses synthetic certificates, fixed private IPv4/IPv6 host ports and the real Agent
runtime component. Does not enable the API queue, run TLS background jobs, change
host trust stores or install a release.
"""
import argparse
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import tempfile
import uuid

REPO = Path(__file__).resolve().parents[2]
HELPER = REPO / 'deploy/validation/validate_website_worker_native.py'
CONTROL = runpy.run_path(str(HELPER))
run, child, sha, ports = (CONTROL[name] for name in ('run', 'child', 'sha', 'ports'))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', required=True)
    parser.add_argument('--output-parent', required=True, type=Path)
    args = parser.parse_args()
    assert os.geteuid() != 0 and args.output_parent.is_dir()
    assert min(shutil.disk_usage(args.output_parent).free, shutil.disk_usage('/var/tmp').free) > 20 * 1024**3
    assert re.fullmatch(r'sha256:[a-f0-9]{64}', args.image)
    assert run(['docker', 'image', 'inspect', '--format', '{{.Id}}', args.image]).stdout.decode().strip() == args.image
    paths = {p for base in ['src', 'tests', 'deploy/validation/SiteRuntimeProvisionProbe'] for p in (REPO / base).rglob('*')
             if p.is_file() and not {'bin', 'obj'} & set(p.relative_to(REPO).parts) and p.suffix in {'.cs', '.csproj', '.proto', '.json'}}
    paths |= {Path(__file__).resolve(), HELPER, REPO / 'Directory.Build.props', REPO / 'global.json', REPO / 'deploy/sites/run-nginx.sh'}
    frozen = {str(p.relative_to(REPO)): sha(p) for p in sorted(paths)}
    lab = Path(tempfile.mkdtemp(prefix='site-tls-runtime-native.', dir=args.output_parent.resolve()))
    (lab / 'source-manifest.json').write_text(json.dumps(frozen, indent=2) + '\n')
    token = uuid.uuid4().hex; operation = uuid.uuid4(); port = ports(); name = 'wd-qa-tls-' + token[:16]
    root = lab / 'runtime, TLS'; root.mkdir(mode=0o700)
    data = lab / 'registered, 网站'; data.mkdir(mode=0o700); sites = data / 'sites'; sites.mkdir(mode=0o2770); sites.chmod(0o2770)
    for index in range(1, 4):
        site = uuid.UUID(str(index) * 8 + '-' + str(index) * 4 + '-4' + str(index) * 3 + '-8' + str(index) * 3 + '-' + str(index) * 12)
        content = sites / site.hex / 'public'; content.mkdir(parents=True); (content / 'index.html').write_text(f'synthetic-site-{index}\n')
    (lab / 'managed-paths.json').write_text(json.dumps({'schemaVersion': 1, 'dataRoot': str(data)}))
    (lab / 'file-roots.json').write_text(json.dumps([{'id': 'whaledeck.files.sites', 'type': 'FileRoot', 'externalId': '网站文件',
        'protectionLevel': 'Managed', 'path': str(sites), 'ownerUid': os.geteuid(), 'ownerGid': os.getegid(),
        'allowedActions': ['files-stat', 'files-download', 'files-upload']}], ensure_ascii=False))
    (lab / 'resources.json').write_text(json.dumps([{'Id': 'qa.site-worker', 'Type': 'SiteHost', 'ExternalId': name,
        'ProtectionLevel': 'ControlPlane', 'Path': str(root), 'AllowedActions': ['site-runtime-create', 'site-publish']}]))
    for filename in ['managed-paths.json', 'file-roots.json', 'resources.json']: (lab / filename).chmod(0o600)
    content_before = {str(p.relative_to(sites)): sha(p) for p in sites.rglob('index.html')}
    metadata_before = {name: sha(lab / name) for name in ['managed-paths.json', 'file-roots.json', 'resources.json']}
    evidence = {'scope': 'actual Agent TLS readiness, fixed private host and container probes, synthetic materials and direct publication component',
                'sourceSha256': frozen, 'image': args.image, 'status': 'preparing', 'wholeGoalComplete': False,
                'apiQueueOrBackgroundTlsOrAuthentikOrInstalledUiAccepted': False}
    print(json.dumps({'lab': str(lab), 'status': 'preparing'}), flush=True)
    try:
        project = REPO / 'deploy/validation/SiteRuntimeProvisionProbe/SiteRuntimeProvisionProbe.csproj'
        evidence['buildExitCode'] = child(['dotnet', 'build', str(project), '-c', 'Release', '--disable-build-servers', '-m:1'], lab, 'build')
        probe = project.parent / 'bin/Release/net10.0/SiteRuntimeProvisionProbe.dll'
        evidence['actualChildExitCode'] = child(['dotnet', str(probe), 'tls-runtime', str(lab), args.image,
            f'{os.geteuid()}:{os.getegid()}', str(port), str(operation)], lab, 'tls-runtime')
        case = json.loads((lab / 'tls-runtime-scenarios.json').read_text())
        assert case['passed'] and case['actualNginxNamespaceAndIpv4Ipv6HostTlsChecks'] and case['actualSniAndIpCertificateChecks']
        assert case['persistedTlsProbes'] == 5 and case['retainedHttpProbes'] == 1 and case['actualUnredirectedHttpChecks'] == 3
        assert case['actualCertificateRotation'] and case['wrongPeerAndGenerationAndCancellationRefused']
        assert case['keyMismatchAndPublicDigestMismatchAndExpiryRefusedBeforeReload']
        assert case['actualTlsProbeFailureRestoredPreviousTlsGeneration'] and case['freshComponentReadRestoredReceipt']
        assert content_before == {str(p.relative_to(sites)): sha(p) for p in sites.rglob('index.html')}
        assert all(sha(lab / filename) == h for filename, h in metadata_before.items())
        receipt = json.loads((lab / 'tls-runtime-receipt.json').read_text()); cid = receipt['ContainerId']
        actual = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
        assert actual['Id'] == cid and actual['State']['Running'] and actual['Config']['User'] == f'{os.geteuid()}:{os.getegid()}'
        assert actual['Config']['Labels']['io.whaledeck.site-host.provision'] == operation.hex
        assert all(binding['HostIp'] in ['127.0.0.1', '127.0.0.2', '::1'] for values in actual['HostConfig']['PortBindings'].values() for binding in values)
        evidence.update(runtimeContainerId=cid, runtimeNetworkId=receipt['NetworkId'], cases=case, status='passed')
    except Exception as error:
        evidence['failure'] = {'type': type(error).__name__, 'detail': str(error)[:1400]}
        raise
    finally:
        found = run(['docker', 'ps', '-aq', '--no-trunc', '--filter', 'name=^/' + name + '$']).stdout.decode().split()
        removed = []
        for cid in found:
            item = json.loads(run(['docker', 'inspect', cid]).stdout)[0]
            assert item['Name'] == '/' + name and item['Config']['Labels'].get('io.whaledeck.site-host.resource') == 'qa.site-worker'
            assert item['Config']['Labels'].get('io.whaledeck.site-host.provision') == operation.hex
            logs = run(['docker', 'logs', cid]); (lab / 'runtime.stdout.ndjson').write_bytes(logs.stdout); (lab / 'runtime.stderr.ndjson').write_bytes(logs.stderr)
            run(['docker', 'rm', '-f', cid]); removed.append(cid)
        evidence['removedRuntimeContainers'] = removed
        network = run(['docker', 'network', 'inspect', name + '-network'], check=False)
        if network.returncode == 0:
            item = json.loads(network.stdout)[0]
            assert item['Labels'].get('io.whaledeck.site-host.provision') == operation.hex and not item.get('Containers')
            run(['docker', 'network', 'rm', item['Id']]); evidence['removedNetworkId'] = item['Id']
        evidence['sourceUnchanged'] = frozen == {name: sha(REPO / name) for name in frozen}
        (lab / 'result.json').write_text(json.dumps(evidence, indent=2) + '\n')
        assert evidence['sourceUnchanged'], 'Sources changed during the original TLS runtime test.'
    assert evidence['status'] == 'passed'
    print(json.dumps({'lab': str(lab), 'status': 'passed'}), flush=True)


if __name__ == '__main__':
    main()
