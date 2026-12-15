#!/usr/bin/env python3
"""Run the real ACME HTTP-01 client against Pebble v2.10.3, entirely on container loopback."""
import argparse
from contextlib import contextmanager
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time
import uuid

PEBBLE = '8578a9b335afb8ead81b2b536116010b65f27fee2fb32dbf5288aa7e91e2d203'
SCRIPT = r'''
set -eu
umask 077
cd /tmp
openssl req -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -x509 -days 1 -subj /CN=localhost \
  -addext subjectAltName=DNS:localhost,IP:127.0.0.1 -keyout server.key -out server.pem 2>/dev/null
cat > pebble.json <<'JSON'
{"pebble":{"listenAddress":"127.0.0.1:14000","managementListenAddress":"127.0.0.1:15000",
 "certificate":"/tmp/server.pem","privateKey":"/tmp/server.key","httpPort":5002,"tlsPort":5001,
 "keyAlgorithm":"ecdsa","retryAfter":{"authz":1,"order":1}}}
JSON
# Never bypass challenge validation or send Pebble logs to Docker.
/pebble -config /tmp/pebble.json >/dev/null 2>&1 &
pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT
curl --silent --show-error --fail --retry 5 --retry-connrefused --max-time 5 \
  --cacert server.pem https://127.0.0.1:15000/roots/0 -o root.pem
openssl x509 -in root.pem -noout -checkend 60
cat server.pem root.pem > roots.pem
mkdir empty
export SSL_CERT_FILE=/tmp/roots.pem SSL_CERT_DIR=/tmp/empty
dotnet vstest /suite/WhaleDeck.IntegrationTests.dll --TestCaseFilter:FullyQualifiedName~NativeWebsiteAcmeTests --ResultsDirectory:/tmp/results
'''


STORAGE = r"""
for phase in submit interrupt issue recover
do
  if [ "$phase" = recover ]
  then
    kill "$pid"
    wait "$pid" || true
    trap - EXIT
  fi
  if [ "$phase" = interrupt ]
  then
    if WHALEDECK_ACME_PHASE=interrupt dotnet vstest /suite/WhaleDeck.IntegrationTests.dll \
      --TestCaseFilter:FullyQualifiedName~NativeWebsiteAcmeStorageTests --ResultsDirectory:/tmp/results-interrupt
    then
      exit 1
    fi
    test "$(cat /tmp/acme-interrupted)" = claimed
  else
  echo "Storage phase $phase"
  WHALEDECK_ACME_PHASE="$phase" dotnet vstest /suite/WhaleDeck.IntegrationTests.dll \
    --TestCaseFilter:FullyQualifiedName~NativeWebsiteAcmeStorageTests --ResultsDirectory:/tmp/results-"$phase"
  fi
done
"""


@contextmanager
def postgres(image, tag):
    if not image:
        yield []
        return
    assert re.fullmatch(r'sha256:[0-9a-f]{64}', image)
    with tempfile.TemporaryDirectory(prefix='wd-acme-') as parent:
        folder = Path(parent) / 'pg'
        folder.mkdir()
        folder.chmod(0o777)  # Private 0700 parent, shared only with the two test containers.
        cid = subprocess.check_output([
            'docker', 'create', '--network', 'none', '--read-only', '--user', '999:999',
            '--label', 'whaledeck.qa.acme=' + tag, '--security-opt', 'no-new-privileges', '--cap-drop', 'ALL',
            '--memory', '768m', '--cpus', '2', '--pids-limit', '128', '--log-driver', 'none',
            '--tmpfs', '/var/lib/postgresql:rw,noexec,nosuid,size=512m,uid=999,gid=999,mode=0700',
            '--tmpfs', '/tmp:rw,noexec,nosuid,size=16m,mode=1777',
            '--mount', f'type=bind,src={folder},dst=/var/run/postgresql',
            '-e', 'PGDATA=/var/lib/postgresql/18/docker', '-e', 'POSTGRES_HOST_AUTH_METHOD=trust',
            '-e', 'POSTGRES_INITDB_ARGS=--auth-local=trust', image,
            'postgres', '-c', 'listen_addresses=', '-c', 'unix_socket_permissions=0777'], text=True).strip()
        assert re.fullmatch(r'[0-9a-f]{64}', cid)
        try:
            subprocess.run(['docker', 'start', cid], check=True, capture_output=True)
            for _ in range(60):
                if subprocess.run(['docker', 'exec', cid, 'pg_isready', '-U', 'postgres'], capture_output=True).returncode == 0:
                    if subprocess.check_output(['docker', 'exec', cid, 'readlink', '/proc/1/exe']).strip().endswith(b'/postgres'):
                        break
                time.sleep(1)
            else:
                raise RuntimeError('ACME test database unavailable')
            subprocess.run(['docker', 'exec', '-i', cid, 'psql', '-X', '-v', 'ON_ERROR_STOP=1', '-U', 'postgres'],
                           input=b'CREATE ROLE wd_acme LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE;\nCREATE DATABASE wd_acme OWNER wd_acme;\n',
                           capture_output=True, check=True)
            yield ['--mount', f'type=bind,src={folder},dst=/run/acme-pg,readonly']
        finally:
            remove_owned(cid, tag)


def remove_owned(cid, tag):
    assert subprocess.check_output(['docker', 'inspect', '--format',
        '{{index .Config.Labels "whaledeck.qa.acme"}}', cid], text=True).strip() == tag
    subprocess.run(['docker', 'rm', '-f', cid], check=True, capture_output=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--pebble', type=Path, required=True)
    parser.add_argument('--postgres-image')
    parser.add_argument('--sdk-image', required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    args = parser.parse_args()
    if not __debug__ or os.geteuid() == 0:
        raise RuntimeError('Requires unprivileged Python with assertions enabled')
    assert re.fullmatch(r'sha256:[0-9a-f]{64}', args.sdk_image)
    pebble = args.pebble.resolve(strict=True)
    assert sha256(pebble.read_bytes()).hexdigest() == PEBBLE and os.access(pebble, os.X_OK)
    repo = Path(__file__).resolve().parents[2]
    suite = repo / 'tests/WhaleDeck.IntegrationTests/bin/Release/net10.0'
    binaries = [suite / f'WhaleDeck.{part}.dll' for part in ('IntegrationTests', 'Application', 'Infrastructure', 'Domain', 'Api')]
    files = [*binaries, Path(__file__).resolve(), *repo.glob('src/WhaleDeck.*/Sites/*Acme*.cs'),
             *repo.glob('src/WhaleDeck.Infrastructure/Persistence/**/*Acme*.cs'),
             repo / 'src/WhaleDeck.Domain/Entities/WebsiteAcmeRecords.cs',
             repo / 'src/WhaleDeck.Infrastructure/Persistence/WebsiteCertificateRepository.cs',
             repo / 'src/WhaleDeck.Infrastructure/Persistence/PlatformDbContext.WebsiteCertificates.cs',
             repo / 'src/WhaleDeck.Application/Sites/WebsiteCertificateManagement.cs',
             repo / 'src/WhaleDeck.Application/Sites/WebsiteHttp01.cs',
             repo / 'src/WhaleDeck.Application/Sites/WebsiteCertificateMaterial.cs',
             repo / 'src/WhaleDeck.Application/Sites/WebsiteCertificateChainCheck.cs',
             repo / 'src/WhaleDeck.Api/Controllers/WebsiteAcmeController.cs',
             repo / 'src/WhaleDeck.Infrastructure/WebsitePublicationRegistration.cs',
             *repo.glob('tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.*.cs'),
             *repo.glob('tests/WhaleDeck.IntegrationTests/*Acme*.cs')]
    lab = Path(tempfile.mkdtemp(prefix='website-acme.', dir=args.output_parent.resolve()))
    print(lab, flush=True)
    before = {str(p.relative_to(repo)): sha256(p.read_bytes()).hexdigest() for p in files}
    (lab / 'manifest.json').write_text(json.dumps(before, indent=2))
    tag = uuid.uuid4().hex
    with postgres(args.postgres_image, tag) as mounts:
        execute(args, tag, lab, mounts, files, before, repo, pebble, suite)


def execute(args, tag, lab, mounts, files, before, repo, pebble, suite):
    cid = subprocess.check_output([
        'docker', 'create', '--network', 'none', '--user', f'{os.getuid()}:{os.getgid()}', '--read-only',
        '--add-host', 'alpha.whaledeck.test:127.0.0.1', '--add-host', 'beta.whaledeck.test:127.0.0.1',
        '--label', 'whaledeck.qa.acme=' + tag, '--security-opt', 'no-new-privileges', '--cap-drop', 'ALL',
        '--memory', '1g', '--cpus', '2', '--pids-limit', '160', '--log-driver', 'none',
        '--tmpfs', '/tmp:rw,nosuid,nodev,size=256m,mode=1777',
        *mounts, '--mount', f'type=bind,src={pebble},dst=/pebble,readonly',
        '--mount', f'type=bind,src={suite},dst=/suite,readonly',
        '-e', 'HOME=/tmp', '-e', 'DOTNET_CLI_TELEMETRY_OPTOUT=1', '-e', 'DOTNET_NOLOGO=1',
        '-e', 'WHALEDECK_ISOLATED_PEBBLE=1', '-e', 'PEBBLE_VA_NOSLEEP=1', '-e', 'PEBBLE_WFE_NONCEREJECT=0',
        '-e', 'PEBBLE_AUTHZREUSE=0', args.sdk_image, 'sh', '-c', SCRIPT + (STORAGE if mounts else '')], text=True).strip()
    assert re.fullmatch(r'[0-9a-f]{64}', cid)
    try:
        state = json.loads(subprocess.check_output(['docker', 'inspect', cid]))[0]
        assert state['Config']['Labels']['whaledeck.qa.acme'] == tag
        assert state['HostConfig']['NetworkMode'] == 'none' and not state['HostConfig']['PortBindings']
        assert not any(v.startswith('PEBBLE_VA_ALWAYS_VALID=') for v in state['Config']['Env'])
        process = subprocess.run(['docker', 'start', '-a', cid], capture_output=True, timeout=800 if mounts else 230)
        (lab / 'test.log').write_bytes(process.stdout + process.stderr)
        process.check_returncode()
        passes = re.findall(rb'Failed:\s+0, Passed:\s+1, Skipped:\s+0, Total:\s+1\b', process.stdout)
        assert len(passes) == (4 if mounts else 1)
        if mounts:
            assert re.findall(rb'Storage phase (\w+)', process.stdout) == [b'submit', b'issue', b'recover']
        assert before == {str(p.relative_to(repo)): sha256(p.read_bytes()).hexdigest() for p in files}
        assert sha256(pebble.read_bytes()).hexdigest() == PEBBLE
    finally:
        remove_owned(cid, tag)
    evidence = dict(passed=True, sdk=args.sdk_image, pebble=PEBBLE, network='none', http01=True,
                    postgres=args.postgres_image, separateProcesses=bool(mounts),
                    archiveHttpConcurrentSave=bool(mounts), archiveRollbackAndKeyRemoval=bool(mounts), interruptedClaim=bool(mounts), interruption=True, resumed=True, replayed=True, secondOrder=True, wrongContentRejected=True, installed=False)
    (lab / 'result.json').write_text(json.dumps(evidence, indent=2))
    print(json.dumps(evidence))


if __name__ == '__main__':
    main()
