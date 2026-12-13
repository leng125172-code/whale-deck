#!/usr/bin/env python3
"""Generate software inventories for the images in a verified release archive."""

import argparse
from datetime import date, datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import runpy
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
from urllib.parse import parse_qs, urlsplit
import zipfile


DEPLOY = Path(__file__).resolve().parents[1]
RELEASE = runpy.run_path(str(DEPLOY / 'install/verify-release.py'))
OCI = runpy.run_path(str(DEPLOY / 'host/whaledeck-development-images.py'))
SYFT_VERSION = '1.57.2'
SYFT_ARCHIVES = {
    'x86_64': 'ad92bd3ec1b94a3df01d4d0aec199afa9c42b72e86da436ff5f837914d32706b',
    'aarch64': '8efe605309c98798e1ee0cffdcf8c05ca26819b4cd44c0b03650f1e963e9bdb6',
}
GRYPE_VERSION = '0.122.1'
GRYPE_ARCHIVES = {
    'x86_64': 'f1ba7e2917ee1395618de20a98da0aa7c0fb1788927797651047c50502a37538',
    'aarch64': '819e5be3d9516432fedb7b6b56df7306c3a16607606dfc05826eefbb00e471da',
}
GRYPE_FEED = 'https://grype.anchore.io/databases'
GRYPE_DATABASE_INVALID_EXIT = 3
GRYPE_DATABASE_STALE_EXIT = 4
EXCEPTION_POLICY_INVALID_EXIT = 5
IMAGE_SCAN_TIMEOUT_SECONDS = 900
IMAGE_PREFIX = 'docker.io/whaledeck-release/'
APPLICATIONS = ('api', 'worker', 'gateway', 'migrator')
DEPENDENCIES = ('POSTGRES_IMAGE', 'MARIADB_IMAGE', 'MONGODB_IMAGE', 'MSSQL_IMAGE',
                'VALKEY_IMAGE', 'VALKEY72_IMAGE', 'AUTHENTIK_IMAGE')
SITE_RUNTIME_IMAGE = 'SITE_RUNTIME_IMAGE'
MANIFEST_TYPES = ('application/vnd.oci.image.manifest.v1+json',
                  'application/vnd.docker.distribution.manifest.v2+json')
DIGEST = re.compile(r'sha256:[a-f0-9]{64}\Z')
DEPENDENCY_REFERENCE = re.compile(r'[a-zA-Z0-9][a-zA-Z0-9._:/-]*@sha256:[a-f0-9]{64}\Z')
METADATA_LIMIT = 1024 * 1024


class InvalidInventory(Exception):
    pass


class GrypeDatabaseFailure(InvalidInventory):
    def __init__(self, reason, exit_status=GRYPE_DATABASE_INVALID_EXIT):
        super().__init__(reason)
        self.exit_status = exit_status


class InvalidExceptionPolicy(InvalidInventory):
    pass


def require(condition, reason):
    if not condition:
        raise InvalidInventory(reason)


def write_json(path, data):
    path.write_text(json.dumps(data, sort_keys=True, indent=2) + '\n', encoding='utf-8')


def file_digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def read_metadata(path):
    with path.open('rb') as source:
        data = source.read(METADATA_LIMIT + 1)
    require(len(data) <= METADATA_LIMIT, 'OCI image metadata exceeds the size limit')
    value = json.loads(data, object_pairs_hook=RELEASE['unique_object'])
    require(isinstance(value, dict), 'OCI image metadata must be a JSON object')
    return value


def install_scanner(archive, destination, checksums):
    name = destination.name
    expected = checksums.get(platform.machine())
    require(sys.platform == 'linux' and expected, f'Unsupported host for the locked {name} executable')
    descriptor = os.open(archive, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    with os.fdopen(descriptor, 'rb') as source:
        info = os.fstat(source.fileno())
        require(stat.S_ISREG(info.st_mode) and 0 < info.st_size <= 200_000_000,
                f'Expected a regular {name} release archive')
        require(RELEASE['digest'](source) == expected, f'{name} release archive does not match its pinned checksum')
        source.seek(0)
        with tarfile.open(fileobj=source, mode='r:gz') as package:
            tools = [item for item in package if item.name == name]
            require(len(tools) == 1 and tools[0].isreg(), f'The verified {name} release archive is incomplete')
            with package.extractfile(tools[0]) as binary, destination.open('xb') as output:
                shutil.copyfileobj(binary, output)
        after = os.fstat(source.fileno())
        require((after.st_size, after.st_mtime_ns, after.st_ctime_ns) ==
                (info.st_size, info.st_mtime_ns, info.st_ctime_ns), f'{name} release archive changed during extraction')
    destination.chmod(0o700)
    return expected


def expected_images(release_directory, source_revision):
    targets = {
        f'{IMAGE_PREFIX}{service}:{source_revision}': (f'app-{service}', None)
        for service in APPLICATIONS
    }
    lock = (release_directory / 'images/dependencies.lock').read_text(encoding='utf-8')
    dependencies = {}
    for line in lock.splitlines():
        key, reference, image = line.split()
        require(key in (*DEPENDENCIES, SITE_RUNTIME_IMAGE) and key not in dependencies and
                DEPENDENCY_REFERENCE.fullmatch(reference) and RELEASE['SHA256'].fullmatch(image),
                'Invalid release dependency image lock')
        dependencies[key] = image
        target = 'site-runtime-nginx' if key == SITE_RUNTIME_IMAGE else f'database-{key[:-6].lower()}'
        targets[f'{IMAGE_PREFIX}{key.lower()}:{image}'] = (target, f'sha256:{image}')
    require(set(dependencies) in (set(DEPENDENCIES), {*DEPENDENCIES, SITE_RUNTIME_IMAGE}), 'Release dependency image lock is incomplete')
    return targets


def blob_path(layout, descriptor):
    digest = descriptor['digest']
    require(isinstance(digest, str) and DIGEST.fullmatch(digest), 'Invalid OCI descriptor digest')
    path = layout / 'blobs/sha256' / digest[7:]
    size = descriptor['size']
    require(type(size) is int and size > 0 and path.stat().st_size == size,
            'OCI descriptor size does not match the verified blob')
    return path


def select_images(release, layout, expected, *, runtime=False):
    index = read_metadata(layout / 'index.json')
    require(index.get('schemaVersion') == 2 and isinstance(index.get('manifests'), list),
            'Invalid OCI image index')
    targets = []
    attestations = []
    selected = set()
    subjects = set()
    for descriptor in index['manifests']:
        require(isinstance(descriptor, dict) and descriptor.get('mediaType') in MANIFEST_TYPES,
                'Release archives must supply native image manifests')
        annotations = descriptor.get('annotations', {})
        require(isinstance(annotations, dict), 'Invalid OCI annotation map')
        subject = annotations.get('io.containerd.manifest.subject')
        if subject is not None:
            require(isinstance(subject, str) and DIGEST.fullmatch(subject) and
                    'io.containerd.image.name' not in annotations, 'Invalid OCI attestation subject')
            blob_path(layout, descriptor)
            attestations.append(subject)
            continue
        image = descriptor['digest']
        tag = annotations.get('io.containerd.image.name')
        key = image if runtime else tag
        require(isinstance(key, str) and key in expected and key not in selected,
                'Release OCI image set does not match its locks')
        name, image_lock = expected[key]
        require(image_lock is None or image_lock == image, 'Release OCI image digest does not match its lock')
        manifest = read_metadata(blob_path(layout, descriptor))
        config = read_metadata(blob_path(layout, manifest['config']))
        require(config.get('os') == 'linux' and config.get('architecture') == release['platform']['architecture'],
                'Release OCI image has the wrong platform')
        if name.startswith('app-'):
            labels = config['config']['Labels']
            require(isinstance(labels, dict) and labels.get('org.opencontainers.image.revision') == release['source'],
                    'Release OCI image has the wrong application revision')
        require(isinstance(manifest.get('layers'), list), 'Invalid OCI image layer list')
        for layer in manifest['layers']:
            blob_path(layout, layer)
        selected.add(key)
        subjects.add(image)
        targets.append((name, descriptor))
    require(selected == expected.keys() and all(subject in subjects for subject in attestations),
            'Release OCI image set or attached attestations do not match its locks')
    return targets


def run_image_scan(command, *, work, environment, output, errors, failure):
    # Only report fixed context and process metadata when the scratch logs are
    # removed. Scanner output may contain paths or metadata from the image.
    try:
        result = subprocess.run(command, cwd=work, env=environment, stdout=output,
                                stderr=errors, check=False, timeout=IMAGE_SCAN_TIMEOUT_SECONDS)
    except subprocess.TimeoutExpired as error:
        raise InvalidInventory(f'{failure} (timeout after {IMAGE_SCAN_TIMEOUT_SECONDS} seconds)') from error
    if result.returncode < 0:
        raise InvalidInventory(f'{failure} (signal {-result.returncode})')
    require(result.returncode == 0, f'{failure} (exit code {result.returncode})')


def catalog_image(syft, work, layout, name, descriptor, reports):
    selected = work / 'selected-image'
    selected.mkdir(exist_ok=True)
    blobs = selected / 'blobs'
    if blobs.is_symlink():
        blobs.unlink()
    blobs.symlink_to(layout / 'blobs', target_is_directory=True)
    write_json(selected / 'oci-layout', {'imageLayoutVersion': '1.0.0'})
    write_json(selected / 'index.json', {'schemaVersion': 2, 'manifests': [descriptor]})
    native = reports / f'{name}.syft.json'
    standard = reports / f'{name}.cdx.json'
    diagnostics = reports / f'{name}.syft.log'
    environment = {
        'PATH': '/usr/bin:/bin',
        'HOME': str(work),
        'TMPDIR': str(work),
        'SYFT_CHECK_FOR_APP_UPDATE': 'false',
        'SYFT_PARALLELISM': '2',
    }
    with diagnostics.open('xb') as log:
        run_image_scan([
            str(syft), '--config', str(work / 'syft.yaml'), 'scan', f'oci-dir:{selected}',
            '-o', f'syft-json={native}', '-o', f'cyclonedx-json={standard}',
        ], work=work, environment=environment, output=log, errors=subprocess.STDOUT,
            failure=f'Syft could not catalog {name}')
    document = json.loads(native.read_text(encoding='utf-8'))
    cdx = json.loads(standard.read_text(encoding='utf-8'))
    require(document['source']['metadata']['manifestDigest'] == descriptor['digest'] and
            document['descriptor']['version'] == SYFT_VERSION and cdx['bomFormat'] == 'CycloneDX',
            f'Syft output could not prove the expected scanner and image identity for {name}')
    return {
        'target': name,
        'manifestDigest': descriptor['digest'],
        'packages': len(document['artifacts']),
        'files': {item.name: file_digest(item) for item in (native, standard, diagnostics)},
    }


def scanner_database(status, now):
    if not isinstance(status, dict) or not all(isinstance(status.get(field), str)
                                               for field in ('from', 'schemaVersion', 'built')):
        raise GrypeDatabaseFailure('Grype returned incomplete database metadata')
    try:
        source = urlsplit(status['from'])
        checksums = parse_qs(source.query).get('checksum', [])
        built = datetime.fromisoformat(status['built'])
    except ValueError as error:
        raise GrypeDatabaseFailure('Grype returned invalid database metadata') from error
    if not (status.get('valid') is True and status['schemaVersion'].startswith('v6.') and
            source.scheme == 'https' and source.netloc == 'grype.anchore.io' and
            source.path.startswith('/databases/v6/') and len(checksums) == 1 and DIGEST.fullmatch(checksums[0])):
        raise GrypeDatabaseFailure('Grype requires a valid schema v6 database from the approved feed')
    check_database_age(built, now)
    return {'schemaVersion': status['schemaVersion'], 'built': status['built'], 'archiveSha256': checksums[0][7:]}


def check_database_age(built, now):
    if built.tzinfo is None or built > now + timedelta(minutes=5):
        raise GrypeDatabaseFailure('Grype returned an invalid database build time')
    if built < now - timedelta(days=5):
        raise GrypeDatabaseFailure('The Grype vulnerability database must be current', GRYPE_DATABASE_STALE_EXIT)


def exception_key(data):
    return data['manifestDigest'], data['vulnerability'], data['packageUrl']


def read_exceptions(path):
    if path is None:
        return {}, None
    try:
        with path.open('rb') as source:
            content = source.read(METADATA_LIMIT + 1)
        require(len(content) <= METADATA_LIMIT, 'Vulnerability exception policy exceeds the size limit')
        data = json.loads(content, object_pairs_hook=RELEASE['unique_object'])
        require(isinstance(data, dict) and isinstance(data.get('exceptions'), list), 'Expected an exceptions list')
        result = {}
        for item in data['exceptions']:
            require(isinstance(item, dict) and set(item) == {'manifestDigest', 'vulnerability', 'packageUrl', 'expires', 'reason'}
                    and all(isinstance(value, str) for value in item.values()) and DIGEST.fullmatch(item['manifestDigest'])
                    and item['vulnerability'] and item['packageUrl'].startswith('pkg:') and item['reason'].strip(),
                    'Invalid vulnerability exception')
            expiration = date.fromisoformat(item['expires'])
            require(expiration.isoformat() == item['expires'], 'Invalid vulnerability exception expiration')
            key = exception_key(item)
            require(key not in result, 'Duplicate vulnerability exception')
            result[key] = item
    except InvalidInventory as error:
        raise InvalidExceptionPolicy(str(error)) from error
    except (OSError, ValueError, RELEASE['InvalidRelease']) as error:
        raise InvalidExceptionPolicy('Could not read the approved vulnerability exception policy') from error
    return result, hashlib.sha256(content).hexdigest()


def remediation_findings(target, matches, exceptions, today):
    findings = []
    for match in matches:
        vulnerability = match['vulnerability']
        artifact = match['artifact']
        fix = vulnerability.get('fix') or {}
        finding = {
            'target': target['target'],
            'manifestDigest': target['manifestDigest'],
            'package': artifact['name'],
            'version': artifact['version'],
            'packageUrl': artifact.get('purl') or '',
            'vulnerability': vulnerability['id'],
            'severity': vulnerability['severity'],
            'fixState': fix.get('state') or 'unknown',
            'fixedIn': fix.get('versions') or [],
            'status': 'open',
        }
        approved = exceptions.get(exception_key(finding))
        if approved is not None:
            finding['exception'] = approved
            if date.fromisoformat(approved['expires']) >= today:
                finding['status'] = 'exception'
        findings.append(finding)
    return findings


def prepare_grype(work, grype_archive, cache):
    grype = work / 'grype'
    tool_digest = install_scanner(grype_archive, grype, GRYPE_ARCHIVES)
    config = work / 'grype.yaml'
    config.write_text('{}\n', encoding='utf-8')
    environment = {
        'PATH': '/usr/bin:/bin', 'HOME': str(work), 'TMPDIR': str(work), 'TZ': 'UTC',
        'GRYPE_CHECK_FOR_APP_UPDATE': 'false', 'GRYPE_DB_AUTO_UPDATE': 'false',
        'GRYPE_DB_VALIDATE_AGE': 'true', 'GRYPE_DB_UPDATE_URL': GRYPE_FEED,
        'GRYPE_DB_CACHE_DIR': str(cache.resolve(strict=True)), 'GRYPE_EXTERNAL_SOURCES_ENABLE': 'false',
    }
    command = [str(grype), '--config', str(config)]
    # Read provenance independently of Grype's age check so a stale, otherwise
    # valid cache can be reported explicitly. Actual scans still validate age.
    try:
        status = subprocess.run(command + ['db', 'status', '-o', 'json'], cwd=work,
                                env={**environment, 'GRYPE_DB_VALIDATE_AGE': 'false'},
                                capture_output=True, check=False, timeout=180)
        if status.returncode != 0:
            raise GrypeDatabaseFailure('The local Grype database could not be validated')
        data = json.loads(status.stdout)
        now = datetime.now(timezone.utc)
        database = scanner_database(data, now)
        db_path = Path(data['path']).resolve(strict=True)
        if not db_path.is_relative_to(cache.resolve(strict=True)):
            raise GrypeDatabaseFailure('Unexpected Grype database path')
        original = db_path.stat()
        database['fileSha256'] = file_digest(db_path)
    except (OSError, ValueError, KeyError, TypeError, subprocess.TimeoutExpired) as error:
        raise GrypeDatabaseFailure('The local Grype database could not be read') from error
    return command, environment, database, db_path, original, tool_digest


def scan_reports(work, reports, inventory, prepared, exceptions, policy_sha256):
    command, environment, database, db_path, original, tool_digest = prepared
    now = datetime.now(timezone.utc)
    check_database_age(datetime.fromisoformat(database['built']), now)
    findings = []
    for target in inventory:
        role = target['target']
        source = reports / f'{role}.syft.json'
        destination = reports / f'{role}.grype.json'
        diagnostics = reports / f'{role}.grype.log'
        with destination.open('xb') as stream, diagnostics.open('xb') as log:
            run_image_scan(command + [f'sbom:{source}', '-o', 'json'], work=work,
                           environment=environment, output=stream, errors=log,
                           failure=f'Grype could not scan {role}')
        document = json.loads(destination.read_text(encoding='utf-8'))
        require(document['descriptor']['version'] == GRYPE_VERSION and isinstance(document['matches'], list)
                and not document.get('ignoredMatches'), f'Incomplete Grype findings for {role}')
        findings.extend(remediation_findings(target, document['matches'], exceptions, now.date()))
        target['files'].update({item.name: file_digest(item) for item in (destination, diagnostics)})
    final = db_path.stat()
    require((original.st_dev, original.st_ino, original.st_size, original.st_mtime_ns, original.st_ctime_ns) ==
            (final.st_dev, final.st_ino, final.st_size, final.st_mtime_ns, final.st_ctime_ns),
            'The vulnerability database changed during scanning')
    remediation = reports / 'remediation.json'
    write_json(remediation, {
        'schemaVersion': 1, 'scannedAt': now.isoformat(), 'findings': findings,
        'exceptions': [{**item, 'expired': date.fromisoformat(item['expires']) < now.date()} for item in exceptions.values()],
    })
    proof = {
        'name': 'grype', 'version': GRYPE_VERSION, 'archiveSha256': tool_digest, 'database': database,
        'remediationSha256': file_digest(remediation),
    }
    if policy_sha256 is not None:
        proof['exceptionPolicySha256'] = policy_sha256
    return proof


def extract_oci(source, layout):
    with source.open('rb') as stream:
        OCI['extract'](stream, layout)
    require(read_metadata(layout / 'oci-layout') == {'imageLayoutVersion': '1.0.0'},
            'Unsupported OCI image layout')


def generate(archive, expected, syft_archive, output, *, grype_archive=None, grype_db=None, exceptions=None):
    require(not output.exists() and not output.is_symlink(), 'The report destination already exists')
    approved_exceptions, policy_sha256 = read_exceptions(exceptions)
    with tempfile.TemporaryDirectory(prefix='.whaledeck-sbom-', dir=output.parent) as directory:
        work = Path(directory)
        syft = work / 'syft'
        tool_digest = install_scanner(syft_archive, syft, SYFT_ARCHIVES)
        (work / 'syft.yaml').write_text('{}\n', encoding='utf-8')
        grype = prepare_grype(work, grype_archive, grype_db) if grype_archive is not None else None
        release_dir, release = RELEASE['stage_release'](archive, expected, work)
        reports = work / 'reports'
        reports.mkdir()
        layout = work / 'release-images'
        extract_oci(release_dir / 'images/containers.tar', layout)
        images = select_images(release, layout, expected_images(release_dir, release['source']))
        inventory = [catalog_image(syft, work, layout, name, descriptor, reports)
                     for name, descriptor in images]
        lock = release_dir / 'runtimes/references.lock'
        if lock.exists():
            references = read_metadata(lock)
            for archive_name, reference in sorted(references.items()):
                name = 'runner-' + Path(archive_name).name.removesuffix('.oci.tar')
                digest = reference.rsplit('@', 1)[-1]
                layout = work / name
                extract_oci(release_dir / archive_name, layout)
                target, descriptor = select_images(release, layout, {digest: (name, digest)}, runtime=True)[0]
                inventory.append(catalog_image(syft, work, layout, target, descriptor, reports))
        receipt = {
            'schemaVersion': 1,
            'releaseSha256': expected,
            'sourceRevision': release['source'],
            'databaseRevision': release['database'],
            'platform': release['platform'],
            'generator': {'name': 'syft', 'version': SYFT_VERSION, 'archiveSha256': tool_digest},
            'images': sorted(inventory, key=lambda item: item['target']),
        }
        if grype is not None:
            receipt['scanner'] = scan_reports(work, reports, inventory, grype, approved_exceptions, policy_sha256)
        write_json(reports / 'inventory.json', receipt)
        bundle = work / 'inventory.zip'
        with zipfile.ZipFile(bundle, 'w', compression=zipfile.ZIP_DEFLATED) as output_archive:
            for report in sorted(reports.iterdir()):
                output_archive.write(report, report.name)
        os.link(bundle, output)
    return len(inventory)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('release', type=Path)
    parser.add_argument('--release-sha256', required=True)
    parser.add_argument('--syft-archive', type=Path, required=True, help='The pinned Linux Syft release tar.gz')
    parser.add_argument('--grype-archive', type=Path, help='The pinned Linux Grype release tar.gz')
    parser.add_argument('--grype-db', type=Path, help='The local cache of the approved Grype database')
    parser.add_argument('--exceptions', type=Path, help='Optional JSON file with scoped and dated vulnerability exceptions')
    parser.add_argument('--host-exit-codes', action='store_true', help=argparse.SUPPRESS)
    parser.add_argument('--output', type=Path, required=True, help='New ZIP file for the image inventories')
    args = parser.parse_args()
    if (args.grype_archive is None) != (args.grype_db is None) or (args.exceptions and args.grype_archive is None):
        parser.error('Scans require both --grype-archive and --grype-db. Exceptions require a scan.')
    os.umask(0o077)
    try:
        count = generate(args.release, args.release_sha256, args.syft_archive, args.output.absolute(),
                         grype_archive=args.grype_archive, grype_db=args.grype_db, exceptions=args.exceptions)
    except (InvalidInventory, RELEASE['InvalidRelease'], OCI['ImageError']) as error:
        print(f'Whale Deck inventory failed: {error}.', file=sys.stderr)
        if args.host_exit_codes and isinstance(error, GrypeDatabaseFailure):
            return error.exit_status
        if args.host_exit_codes and isinstance(error, InvalidExceptionPolicy):
            return EXCEPTION_POLICY_INVALID_EXIT
        return 1
    except (OSError, ValueError, KeyError, TypeError, tarfile.TarError, subprocess.TimeoutExpired):
        print('Whale Deck inventory failed: unreadable input, invalid image metadata, or incomplete scanner output.',
              file=sys.stderr)
        return 1
    print(f'Generated software inventories for {count} verified release images.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
