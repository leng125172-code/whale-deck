#!/usr/bin/env python3
"""Opt-in public CA comparison. Uses only Let's Encrypt's designated X2 test sites.
Requires Python 3.13+, .NET 10 and OpenSSL. Saves public certificates and lists only.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import socket
import ssl
import subprocess
import tempfile


def digest(data):
    return hashlib.sha256(data).hexdigest()


def verify(directory, state, dll):
    host = state + '.x2.test-certs.letsencrypt.org'
    directory.mkdir(mode=0o700)
    # Authenticate the fixture host and chain. Revocation is the separate check below.
    with socket.create_connection((host, 443), timeout=10) as connection:
        with ssl.create_default_context().wrap_socket(connection, server_hostname=host) as tls:
            chain = tls.get_verified_chain()
    assert 3 <= len(chain) <= 16
    blocks = [ssl.DER_cert_to_PEM_cert(item) for item in chain]
    (directory / 'chain.pem').write_text(''.join(blocks[:-1]))
    (directory / 'leaf.pem').write_text(blocks[0])
    (directory / 'issuers.pem').write_text(''.join(blocks[1:-1]))
    (directory / 'anchor.pem').write_text(blocks[-1])
    result = subprocess.run(['dotnet', str(dll), str(directory)], capture_output=True, timeout=40)
    (directory / 'report.json').write_bytes(result.stdout)
    (directory / 'probe.stderr').write_bytes(result.stderr)
    result.check_returncode()
    report = json.loads(result.stdout)
    assert report['local']['systemChainTrusted']
    assert report['local']['builtChainSha256'] == [digest(item) for item in chain]
    assert len(report['entries']) == len(chain) - 1
    lists = []
    for i, entry in enumerate(report['entries']):
        file = directory / f'list-{i}.der'
        assert entry['certificateSha256'] == digest(chain[i])
        # A revoked leaf can stop verify before it examines the remaining lists.
        issuer = directory / f'issuer-{i}.pem'
        issuer.write_text(blocks[i + 1])
        signature = subprocess.run(['openssl', 'crl', '-in', str(file), '-inform', 'DER', '-noout',
                                    '-verify', '-CAfile', str(issuer), '-no-CApath', '-no-CAstore'],
                                   capture_output=True, timeout=10, env={**os.environ, 'LC_ALL': 'C'})
        (directory / f'signature-{i}.log').write_bytes(signature.stdout + signature.stderr)
        assert signature.returncode == 0 and b'verify OK' in signature.stderr
        lists.append(subprocess.check_output(['openssl', 'crl', '-in', str(file), '-inform', 'DER',
                                              '-outform', 'PEM'], timeout=10))
    (directory / 'all.crl').write_bytes(b''.join(lists))
    check = subprocess.run(['openssl', 'verify', '-purpose', 'sslserver', '-verify_hostname', host,
                            '-trusted', 'anchor.pem', '-untrusted', 'issuers.pem', '-crl_check_all',
                            '-CRLfile', 'all.crl', 'leaf.pem'], cwd=directory, capture_output=True,
                           timeout=15, env={**os.environ, 'LC_ALL': 'C'})
    (directory / 'openssl.log').write_bytes(check.stdout + check.stderr)
    revoked = state == 'revoked'
    if revoked:
        assert check.returncode == 2 and b'error 23 at 0 depth lookup: certificate revoked' in check.stderr
    else:
        assert check.returncode == 0 and b'leaf.pem: OK' in check.stdout
    expected = 'Revoked' if revoked else 'NotListed'
    assert report['status'] == expected, (state, report['status'])
    for i, entry in enumerate(report['entries']):
        item = entry['result']
        assert item['status'] == (expected if i == 0 else 'NotListed') and item['errorCode'] is None
        assert item['crlSha256'] == digest((directory / f'list-{i}.der').read_bytes())
    return {'host': host, 'status': expected, 'lists': len(lists), 'opensslExit': check.returncode}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--publish-dir', type=Path, required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    args = parser.parse_args()
    if not __debug__ or os.geteuid() == 0:
        raise RuntimeError('Use an unprivileged account with Python assertions enabled.')
    publish = args.publish_dir.resolve()
    lab = Path(tempfile.mkdtemp(prefix='public-crl.', dir=args.output_parent.resolve()))
    print(lab, flush=True)
    source = Path(__file__).resolve()
    repo = source.parents[2]
    sites = repo / 'src/WhaleDeck.Application/Sites'
    files = [*publish.glob('*.dll'), source, *source.parent.glob('PublicCrlProbe/*.cs*'),
             sites / 'WebsiteCertificateCrlCheck.cs', sites / 'WebsiteCrlDistributionPoint.cs',
             sites / 'WebsiteCrlPathCheck.cs', sites / 'WebsiteCertificateChainCheck.cs',
             repo / 'src/WhaleDeck.Infrastructure/Sites/WebsiteCertificateCrlSource.cs']
    before = {p.name: digest(p.read_bytes()) for p in files}
    (lab / 'manifest.json').write_text(json.dumps(before, indent=2))
    rows = [verify(lab / state, state, publish / 'PublicCrlProbe.dll') for state in ('valid', 'revoked')]
    assert before == {p.name: digest(p.read_bytes()) for p in files}
    (lab / 'result.json').write_text(json.dumps(rows, indent=2))
    print(json.dumps(rows))


if __name__ == '__main__':
    main()
