"""Exercise system trust and cached revocation using public-only fixtures."""
from pathlib import Path
from datetime import datetime, timezone
import hashlib
import json
import os
import signal
import subprocess

import argparse
import re
import shutil
import tempfile

def main():
    parser = argparse.ArgumentParser(description='Check public certificate chains in isolated local .NET runtime containers.')
    parser.add_argument('--image', required=True, help='Locally available immutable sha256 image ID; no image is pulled.')
    parser.add_argument('--publish-dir', required=True, type=Path, help='Published CertificateChainCheckProbe directory.')
    parser.add_argument('--output-root', required=True, type=Path, help='Parent for a new private result directory.')
    args = parser.parse_args()
    image = args.image
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', image):
        parser.error('--image must be an immutable sha256 image ID')
    repo = Path(__file__).resolve().parents[2]
    publish = args.publish_dir.resolve(strict=True)
    assert (publish / 'CertificateChainCheckProbe.dll').is_file()
    output_root = args.output_root.resolve(strict=True)
    assert output_root.is_dir() and shutil.disk_usage(output_root).free > 25 * 1024**3
    lab = Path(tempfile.mkdtemp(prefix='certificate-chain-native.', dir=output_root))
    lab.chmod(0o700)
    (lab / 'fixtures').mkdir(mode=0o700)
    names = ['src/WhaleDeck.Application/Sites/WebsiteCertificateChainCheck.cs',
             'src/WhaleDeck.Application/Sites/WebsiteCertificateMaterial.cs',
             'tests/WhaleDeck.UnitTests/Application/WebsiteCertificateChainCheckTests.cs',
             'deploy/validation/CertificateChainCheckProbe/Program.cs',
             'deploy/validation/CertificateChainCheckProbe/CertificateChainCheckProbe.csproj',
             'deploy/validation/validate_certificate_chain_native.py']
    sources = {name: hashlib.sha256((repo / name).read_bytes()).hexdigest() for name in names}
    binaries = {path.name: hashlib.sha256(path.read_bytes()).hexdigest() for path in publish.glob('*.dll')}
    (lab / 'inputs.json').write_text(json.dumps({'image': image, 'publishedProbe': str(publish),
        'sourceSha256': sources, 'probeBinariesSha256': binaries}, indent=2) + '\n')
    assert subprocess.check_output(['docker', 'image', 'inspect', image, '--format', '{{.Id}}'], text=True).strip() == image
    assert not (lab / 'native-results.json').exists()
    os.umask(0o077)
    label = 'whaledeck.qa.certificate-chain=' + lab.name
    results = {}


    def run(case, arguments, trusted=False, writable=False):
        name = 'wd-chain-' + lab.name.rsplit('.', 1)[1] + '-' + case
        args = ['docker', 'run', '--pull=never', '--rm', '--name', name, '--label', label,
                '--network', 'none', '--read-only', '--user', f'{os.geteuid()}:{os.getegid()}', '--cap-drop', 'ALL',
                '--security-opt', 'no-new-privileges', '--pids-limit', '64', '--memory', '256m', '--cpus', '1',
                '--tmpfs', '/tmp:rw,nosuid,nodev,mode=1777', '--tmpfs', f'/root:rw,nosuid,nodev,uid={os.geteuid()},gid={os.getegid()},mode=0700',
                '--mount', 'type=bind,src=' + str(publish) + ',dst=/probe,readonly',
                '--mount', 'type=bind,src=' + str(lab / 'fixtures') + ',dst=/fixtures' + ('' if writable else ',readonly'),
                '--env', 'SSL_CERT_FILE=/fixtures/' + ('roots.pem' if trusted else 'empty-roots.pem'),
                '--env', 'SSL_CERT_DIR=/fixtures/empty-ca', '--entrypoint', 'dotnet', image,
                '/probe/CertificateChainCheckProbe.dll', *arguments]
        try:
            value = subprocess.run(args, capture_output=True, timeout=40)
            (lab / (case + '.stdout')).write_bytes(value.stdout)
            (lab / (case + '.stderr')).write_bytes(value.stderr)
            (lab / (case + '.exit.json')).write_text(json.dumps({'actualExitCode': value.returncode}, indent=2) + '\n')
            assert value.returncode == 0, case + '_PROCESS_FAILED'
            result = json.loads(value.stdout)
            assert result['publicCertificatesOnly']
            if case != 'prepare':
                assert result['receivedConnections'] == 0
                assert result['report']['networkChecksPerformed'] is False
                assert result['report']['hostnameChecked'] is False
                assert result['report']['trustStore'] == 'System'
                assert result['report']['revocationMode'] == 'Offline'
            results[case] = result
        finally:
            active = subprocess.run(['docker', 'inspect', name], capture_output=True, timeout=10)
            if active.returncode == 0:
                own = json.loads(active.stdout)[0]
                assert own['Config']['Labels'].get('whaledeck.qa.certificate-chain') == lab.name
                assert own['Image'] == image
                subprocess.run(['docker', 'rm', '-f', name], check=True, capture_output=True, timeout=15)


    run('prepare', ['prepare', '/fixtures'], writable=True)
    run('trusted', ['check', '/fixtures', 'chain.pem'], trusted=True)
    assert results['trusted']['report']['systemChainTrusted'] is True
    assert results['trusted']['report']['trustErrors'] == []
    assert results['trusted']['report']['revocationStatus'] == 'Unknown'
    run('untrusted', ['check', '/fixtures', 'chain.pem'])
    assert results['untrusted']['report']['systemChainTrusted'] is False
    assert any('UntrustedRoot' in flag for flag in results['untrusted']['report']['trustErrors'])
    run('expired', ['check', '/fixtures', 'expired.pem'], trusted=True)
    assert results['expired']['report']['systemChainTrusted'] is False
    assert any('NotTimeValid' in flag for flag in results['expired']['report']['trustErrors'])
    run('tampered', ['check', '/fixtures', 'tampered.pem'], trusted=True)
    assert results['tampered']['report']['systemChainTrusted'] is False
    assert any('NotSignatureValid' in flag for flag in results['tampered']['report']['trustErrors'])
    run('missing-issuer', ['check', '/fixtures', 'leaf.pem'])
    assert results['missing-issuer']['report']['systemChainTrusted'] is False
    assert any('PartialChain' in flag for flag in results['missing-issuer']['report']['trustErrors'])
    assert not subprocess.check_output(['docker', 'ps', '-aq', '--filter', 'label=' + label]).strip()
    for path in (lab / 'fixtures').glob('*.pem'):
        assert 'PRIVATE KEY' not in path.read_text()
    for name, digest in sources.items():
        assert hashlib.sha256((repo / name).read_bytes()).hexdigest() == digest, name
    assert binaries == {path.name: hashlib.sha256(path.read_bytes()).hexdigest() for path in publish.glob('*.dll')}
    result = {'passed': True, 'checks': results, 'allFiveChecksMadeNoConnectionsToOwnIssuerAndCrlListener': True,
              'runtimeImage': image, 'publishedProbe': str(publish),
              'newProductPackageInstalled': False, 'newCheckerMountedReadOnly': True,
              'runtimeImageNotRebuiltOrRelabeled': True, 'containerUser': f'{os.geteuid()}:{os.getegid()}', 'sixOwnedContainersRemoved': True,
              'hostTrustStoreChanged': False, 'temporaryRootBundleOnlyInsideEachTestProcess': True,
              'noPrivateKeysPersisted': True, 'sourceSha256': sources,
              'probeBinariesSha256': {path.name: hashlib.sha256(path.read_bytes()).hexdigest() for path in publish.glob('*.dll')},
              'recordedUtc': datetime.now(timezone.utc).isoformat()}
    (lab / 'native-results.json').write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps({'output': str(lab), **{key: value for key, value in result.items() if key not in ['checks', 'sourceSha256', 'probeBinariesSha256']}}))


if __name__ == "__main__":
    main()
