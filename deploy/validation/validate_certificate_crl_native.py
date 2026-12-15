#!/usr/bin/env python3
"""Compare the bounded CRL checker with OpenSSL using fresh public-only fixtures.

No URL is fetched, private key written or host trust store changed. This does not
accept online revocation, an installed release or a full certificate path check.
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


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--publish-dir', type=Path, required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    args = parser.parse_args()
    assert os.geteuid() != 0 and args.output_parent.is_dir()
    publish = args.publish_dir.resolve()
    assert (publish / 'CertificateCrlCheckProbe.dll').is_file()
    for executable in ['dotnet', 'openssl', 'strace']:
        assert shutil.which(executable), executable
    repo = Path(__file__).resolve().parents[2]
    sites = repo / 'src/WhaleDeck.Application/Sites'
    sources = [sites / 'WebsiteCertificateCrlCheck.cs', sites / 'WebsiteCrlDistributionPoint.cs',
               sites / 'WebsiteCrlPathCheck.cs', Path(__file__).resolve(),
               *sorted((repo / 'deploy/validation/CertificateCrlCheckProbe').glob('*.cs')),
               *sorted((repo / 'deploy/validation/CertificateCrlCheckProbe').glob('*.csproj'))]
    before = {str(path.relative_to(repo)): digest(path) for path in sources}
    binaries = {path.name: digest(path) for path in publish.glob('*') if path.is_file()}
    lab = Path(tempfile.mkdtemp(prefix='certificate-crl-native.', dir=args.output_parent.resolve()))
    fixtures = lab / 'fixtures'; fixtures.mkdir(mode=0o700)

    def run(command, name):
        trace = lab / (name + '.network.trace')
        environment = os.environ.copy()
        if name == 'probe':
            environment['SSL_CERT_FILE'] = str(fixtures / 'isolated-root.pem')
            environment['SSL_CERT_DIR'] = str(lab / 'empty-ca')
            (lab / 'empty-ca').mkdir()
        result = subprocess.run(['strace', '-f', '-e', 'trace=network', '-o', str(trace), '--', *command],
                                env=environment, capture_output=True, timeout=30, check=False)
        assert len(result.stdout) + len(result.stderr) <= 128 * 1024
        (lab / (name + '.stdout')).write_bytes(result.stdout)
        (lab / (name + '.stderr')).write_bytes(result.stderr)
        text = trace.read_text()
        # No internet sockets, including UDP or IPv6; netlink and local Unix sockets are separate.
        assert not re.search(r'\bAF_INET6?\b', text), name
        return result

    generated = run(['dotnet', str(publish / 'CertificateCrlCheckProbe.dll'), str(fixtures)], 'probe')
    assert generated.returncode == 0
    result = json.loads(generated.stdout)
    assert result['pathCases'] == 6 and result['publicFilesOnly'] and not result['privateKeysPersisted'] and not result['networkChecksPerformed'] and not result['trustStoreChanged']
    cases = result['cases']; assert len(cases) == 12 and len({case['name'] for case in cases}) == 12
    expected_names = {key + '-' + suffix for key in ['rsa', 'ecdsa'] for suffix in
                      ['not-listed', 'revoked', 'bad-signature', 'expired', 'wrong-key', 'bad-certificate']}
    assert {case['name'] for case in cases} == expected_names
    independent = []
    for case in cases:
        for key in ['issuer', 'certificate', 'crl']:
            assert re.fullmatch(r'[a-z-]+\.(?:pem|crl)', case[key]) and (fixtures / case[key]).is_file()
        checked = run(['openssl', 'verify', '-no-CApath', '-no-CAstore', '-CAfile', str(fixtures / case['issuer']),
                       '-CRLfile', str(fixtures / case['crl']), '-crl_check', '-purpose', 'sslserver',
                       str(fixtures / case['certificate'])], case['name'])
        expected = 0 if case['expected'] == 'NotListed' else 2
        assert checked.returncode == expected, (case['name'], checked.returncode)
        if case['expected'] == 'Revoked':
            assert b'certificate revoked' in checked.stderr.lower()
        independent.append({'name': case['name'], 'checker': case['report'], 'opensslExitCode': checked.returncode})
    assert all(b'PRIVATE KEY' not in path.read_bytes() for path in fixtures.iterdir())
    assert before == {str(path.relative_to(repo)): digest(path) for path in sources}
    assert binaries == {path.name: digest(path) for path in publish.glob('*') if path.is_file()}
    report = {'passed': True, 'pathCases': result['pathCases'], 'cases': independent, 'sourceSha256': before, 'binariesSha256': binaries,
              'fixtureSha256': {path.name: digest(path) for path in fixtures.iterdir()}, 'networkSyscallsHadNoInternetSockets': True,
              'privateKeysPersisted': False, 'hostTrustStoreChanged': False, 'newReleaseInstalled': False,
              'opensslVersion': subprocess.check_output(['openssl', 'version'], text=True).strip()}
    (lab / 'native-results.json').write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps({'lab': str(lab), 'passed': True, 'cases': len(independent)}))


if __name__ == '__main__':
    main()
