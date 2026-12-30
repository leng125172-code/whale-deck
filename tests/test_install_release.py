import copy
from datetime import date, datetime, timezone
import fcntl
import hashlib
import io
import json
import os
from pathlib import Path
from types import SimpleNamespace
import runpy
import subprocess
import sys
import tarfile
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
RUNTIME = 'runtimes/postgres.oci.tar'
RUNTIME_LOCK = 'runtimes/references.lock'
RUNTIME_REFERENCE = 'docker.io/library/postgres@sha256:' + 'c' * 64
FILES = {
    name: name.encode('ascii') + b'\n'
    for name in (
        'repositories/whaledeck.bundle', 'repositories/database-platform.bundle', 'images/containers.tar',
        'host/SHA256SUMS', 'host/agent/WhaleDeck.Agent', 'host/maintenance/WhaleDeck.MaintenanceHost',
        'host/runner/umoci', 'packages/docker-ce_1.0_amd64.deb', RUNTIME,
    )
}
FILES['repositories/whaledeck.bundle'] = f'# v2 git bundle\n{"a" * 40} refs/heads/master\n\nPACK'.encode('ascii')
FILES['repositories/database-platform.bundle'] = f'# v2 git bundle\n{"b" * 40} refs/heads/main\n\nPACK'.encode('ascii')
FILES[RUNTIME_LOCK] = json.dumps({RUNTIME: RUNTIME_REFERENCE}).encode('ascii')


def manifest():
    return {
        'schemaVersion': 1,
        'platform': {'distribution': 'ubuntu', 'version': '24.04', 'architecture': 'amd64'},
        'source': 'a' * 40,
        'database': 'b' * 40,
        'files': {
            name: {'sha256': hashlib.sha256(data).hexdigest(), 'bytes': len(data)}
            for name, data in FILES.items()
        },
    }


class ReleaseVerification(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.archive = Path(temporary.name) / 'whaledeck-release.tar'

    def write_archive(self, metadata=None, payload=None, *, append=(), special=None):
        metadata = manifest() if metadata is None else metadata
        payload = FILES.items() if payload is None else payload
        with tarfile.open(self.archive, 'w', format=tarfile.USTAR_FORMAT) as archive:
            data = json.dumps(metadata).encode('utf-8')
            self.add_file(archive, 'release.json', data)
            for name, data in (*payload, *append):
                self.add_file(archive, name, data)
            if special is not None:
                archive.addfile(special)
        return hashlib.sha256(self.archive.read_bytes()).hexdigest()

    @staticmethod
    def add_file(archive, name, data):
        entry = tarfile.TarInfo(name)
        entry.size = len(data)
        archive.addfile(entry, io.BytesIO(data))

    def cli(self, checksum):
        return subprocess.run(
            ['bash', str(ROOT / 'install.sh'), '--verify-release', str(self.archive), '--release-sha256', checksum],
            check=False, text=True, capture_output=True, timeout=10,
        )

    def test_install_entry_verifies_a_release_without_installing(self):
        outcome = self.cli(self.write_archive())
        self.assertEqual(0, outcome.returncode, outcome.stderr)
        self.assertEqual({'source': 'a' * 40, 'database': 'b' * 40, 'platform': manifest()['platform'],
                          'verifiedFiles': len(FILES)}, json.loads(outcome.stdout))

    def test_portable_installer_verifies_a_release_outside_the_checkout(self):
        launcher = self.archive.parent / 'whaledeck-install.sh'
        builder = ROOT / 'deploy/install/make-installer.py'
        with launcher.open('wb') as output:
            subprocess.run(['python3', '-I', str(builder)], check=True, stdout=output, timeout=10)
        checksum = self.write_archive()
        result = subprocess.run(
            ['bash', str(launcher), '--verify-release', str(self.archive), '--release-sha256', checksum],
            check=False, text=True, capture_output=True, timeout=10, cwd=self.archive.parent,
        )
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(len(FILES), json.loads(result.stdout)['verifiedFiles'])

    def test_checksum_file_for_each_release_mode(self):
        digest = self.write_archive()
        path = self.archive.parent / 'release checksum.sha256'
        for ending in ('', '\n', '\r\n'):
            path.write_bytes((digest + ending).encode())
            for args in (['--verify-release', str(self.archive)],
                         ['--dry-run', '--online', 'https://example.test/release.tar'],
                         ['--dry-run', '--offline', str(self.archive)]):
                with self.subTest(ending=ending, mode=args):
                    result = subprocess.run(['bash', str(ROOT / 'install.sh'), *args,
                                             '--release-sha256-file', path.name],
                                            cwd=path.parent, capture_output=True, timeout=10)
                    self.assertEqual(0, result.returncode, result.stderr)
                    if args[0] == '--verify-release':
                        self.assertEqual(len(FILES), json.loads(result.stdout)['verifiedFiles'])

    def test_checksum_file_refuses_bad_input_and_ambiguous_options(self):
        digest = self.write_archive()
        path = self.archive.parent / 'release.sha256'
        file_args = ['--release-sha256-file', str(path)]
        release = ['--verify-release', str(self.archive)]

        def refuse(args):
            outcome = subprocess.run(['bash', str(ROOT / 'install.sh'), *args],
                                     capture_output=True, timeout=10)
            self.assertEqual(2, outcome.returncode)
            self.assertNotIn(digest.encode(), outcome.stderr)

        refuse(release + file_args)
        for value in ['', digest.upper(), digest[:-1], digest + '0', digest + '\0',
                      digest + '\n\n', digest + '  release.tar', digest + '\n' + digest, '0' * 64]:
            with self.subTest(length=len(value)):
                path.write_bytes(value.encode())
                refuse(release + file_args)
        path.write_text(digest)
        direct = ['--release-sha256', digest]
        for options in (direct + file_args, file_args + direct, file_args * 2, direct * 2):
            refuse(release + options)
        refuse(['--dry-run', *file_args])
        link = path.with_suffix('.link')
        link.symlink_to(path)
        fifo = path.with_suffix('.fifo')
        os.mkfifo(fifo)
        for invalid in (path.parent, link, fifo):
            refuse(release + ['--release-sha256-file', str(invalid)])

    def test_portable_installer_with_three_capabilities_leaves_no_bytecode_or_temporary_tree(self):
        payload = dict(FILES); metadata = manifest()
        values = {'capabilities/managed-layout.json': {'schemaVersion': 1, 'managedDataLayoutVersions': [1],
                   'fileBackupLayoutVersions': [1, 2], 'applicationBackupLayoutVersions': [1],
                   'runtimeImageCacheLayoutVersions': [1], 'developmentStorageLayoutVersions': [1, 2, 3, 4],
                   'sourceRevision': 'a' * 40},
                  'capabilities/database-storage-layout.json': {'schemaVersion': 1, 'storageLayoutVersions': [1],
                   'serviceMountNamespaceVersions': [1], 'databaseRevision': 'b' * 40},
                  'capabilities/resource-profiles.json': self.resource_contract()}
        for name, value in values.items():
            payload[name] = json.dumps(value).encode()
            metadata['files'][name] = {'bytes': len(payload[name]), 'sha256': hashlib.sha256(payload[name]).hexdigest()}
        checksum = self.write_archive(metadata, payload=payload.items())
        root = self.archive.parent / 'launcher-trees'; root.mkdir()
        raw = subprocess.check_output(['python3', '-B', '-I', str(ROOT / 'deploy/install/make-installer.py')])
        # Relocate only the QA temporary prefix; the generated files, real
        # capability import and actual launcher cleanup execute unchanged.
        self.assertEqual(1, raw.count(b'/var/tmp/whaledeck-launcher.XXXXXXXX'))
        launcher = self.archive.parent / 'capability-install.sh'
        launcher.write_bytes(raw.replace(b'/var/tmp/whaledeck-launcher.XXXXXXXX', str(root / 'launch.XXXXXXXX').encode()))
        result = subprocess.run(['bash', str(launcher), '--verify-release', str(self.archive),
                                 '--release-sha256', checksum], capture_output=True, text=True, timeout=10,
                                cwd=self.archive.parent)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(len(payload), json.loads(result.stdout)['verifiedFiles'])
        self.assertEqual([], list(root.iterdir()))

    def resource_contract(self):
        data = json.loads((ROOT / 'deploy/install/resource-profiles.json').read_text())
        return {'schemaVersion':1,'resourceProfileVersions':[1], 'sourceRevision':'a'*40, 'databaseRevision':'b'*40,
                'databaseContractSha256':hashlib.sha256(json.dumps(data['databaseFiles'],sort_keys=True,separators=(',',':')).encode()).hexdigest()}

    def test_resource_contract_is_checked_after_valid_hash_before_any_archive_extraction(self):
        for change in [{'sourceRevision':'c'*40},{'databaseRevision':'c'*40},{'databaseContractSha256':'d'*64},
                       {'resourceProfileVersions':[True]},{'schemaVersion':True},{'extra':1}]:
            with self.subTest(change=change):
                name = 'capabilities/resource-profiles.json'; payload = dict(FILES); metadata = manifest()
                payload[name] = json.dumps(self.resource_contract() | change).encode()
                metadata['files'][name] = {'bytes':len(payload[name]),'sha256':hashlib.sha256(payload[name]).hexdigest()}
                result = self.cli(self.write_archive(metadata,payload=payload.items()))
                self.assertNotEqual(0,result.returncode)
                self.assertIn('Invalid release resource contract',result.stderr)

    def test_oversized_resource_contract_refuses_before_loading_the_reader(self):
        name = 'capabilities/resource-profiles.json'; payload = dict(FILES); metadata = manifest()
        payload[name] = b' ' * 4097
        metadata['files'][name] = {'bytes':len(payload[name]),'sha256':hashlib.sha256(payload[name]).hexdigest()}
        result = self.cli(self.write_archive(metadata,payload=payload.items()))
        self.assertNotEqual(0,result.returncode)
        self.assertIn('Resource contract exceeds the size limit',result.stderr)

    def test_missing_and_duplicate_members_are_refused(self):
        incomplete = [(name, value) for name, value in FILES.items() if name != 'images/containers.tar']
        self.assertIn('missing a declared file', self.cli(self.write_archive(payload=incomplete)).stderr)
        duplicate = (('images/containers.tar', FILES['images/containers.tar']),)
        self.assertIn('Duplicate release archive member', self.cli(self.write_archive(append=duplicate)).stderr)

    def test_both_outer_and_payload_checksums_are_required(self):
        self.write_archive()
        self.assertIn('archive checksum mismatch', self.cli('e' * 64).stderr)
        changed = dict(FILES)
        changed['images/containers.tar'] = b'x' * len(changed['images/containers.tar'])
        self.assertIn('file checksum mismatch', self.cli(self.write_archive(payload=changed.items())).stderr)

    def test_runtime_archives_and_lock_must_be_supplied_together(self):
        for missing in (RUNTIME, RUNTIME_LOCK):
            with self.subTest(missing=missing):
                payload = dict(FILES)
                metadata = manifest()
                del payload[missing]
                del metadata['files'][missing]
                outcome = self.cli(self.write_archive(metadata, payload=payload.items()))
                self.assertEqual(2, outcome.returncode)
                self.assertIn('Runtime archives and their reference lock must be supplied together', outcome.stderr)

    def test_runtime_lock_requires_the_exact_pinned_archive_set(self):
        for references in (
            {RUNTIME: 'docker.io/library/postgres:latest'},
            {'runtimes/other.oci.tar': RUNTIME_REFERENCE},
            {RUNTIME: RUNTIME_REFERENCE, 'runtimes/other.oci.tar': RUNTIME_REFERENCE},
        ):
            with self.subTest(references=references):
                payload = dict(FILES)
                metadata = manifest()
                value = json.dumps(references).encode('ascii')
                payload[RUNTIME_LOCK] = value
                metadata['files'][RUNTIME_LOCK] = {'bytes': len(value), 'sha256': hashlib.sha256(value).hexdigest()}
                outcome = self.cli(self.write_archive(metadata, payload=payload.items()))
                self.assertEqual(2, outcome.returncode)
                self.assertIn('Runtime reference lock must pin each bundled OCI archive', outcome.stderr)

    def test_manifest_refuses_unknown_file_destinations_and_invalid_versions(self):
        for invalid in ('../.env', '/private/local.conf', 'repositories/.gitconfig', 'host/agent/../outside'):
            with self.subTest(name=invalid):
                metadata = manifest()
                metadata['files'][invalid] = copy.deepcopy(metadata['files']['host/SHA256SUMS'])
                self.assertIn('Invalid release file metadata', self.cli(self.write_archive(metadata)).stderr)
        metadata = manifest()
        metadata['platform']['distribution'] = 'example'
        self.assertIn('Invalid release platform', self.cli(self.write_archive(metadata)).stderr)
        metadata = manifest()
        metadata['files']['images/dependencies.lock'] = {'bytes': 4097, 'sha256': 'a' * 64}
        self.assertIn('image lock exceeds the size limit', self.cli(self.write_archive(metadata)).stderr)

    def test_links_are_never_read_as_files(self):
        payload = [(name, data) for name, data in FILES.items() if name != 'images/containers.tar']
        symlink = tarfile.TarInfo('images/containers.tar')
        symlink.type = tarfile.SYMTYPE
        symlink.linkname = '../host/SHA256SUMS'
        self.assertEqual(2, self.cli(self.write_archive(payload=payload, special=symlink)).returncode)

    def test_trailing_content_is_refused_even_with_an_exact_archive_checksum(self):
        self.write_archive()
        with self.archive.open('ab') as output:
            output.write(b'unexpected extra bytes')
        checksum = hashlib.sha256(self.archive.read_bytes()).hexdigest()
        self.assertIn('Invalid release archive terminator', self.cli(checksum).stderr)

    def test_standard_tar_padding_can_span_the_last_record_block(self):
        payload = dict(FILES)
        metadata = manifest()
        name = 'host/agent/WhaleDeck.Agent'
        for blocks in range(1, tarfile.RECORDSIZE // tarfile.BLOCKSIZE + 1):
            data = b'a' * (blocks * tarfile.BLOCKSIZE)
            payload[name] = data
            metadata['files'][name] = {'bytes': len(data), 'sha256': hashlib.sha256(data).hexdigest()}
            checksum = self.write_archive(metadata, payload=payload.items())
            with tarfile.open(self.archive) as archive:
                archive.getmembers()
                padding = self.archive.stat().st_size - archive.offset
            if padding > tarfile.RECORDSIZE:
                break
        self.assertEqual(tarfile.RECORDSIZE + tarfile.BLOCKSIZE, padding)
        verified = self.cli(checksum)
        self.assertEqual(0, verified.returncode, verified.stderr)
        with self.archive.open('ab') as output:
            output.write(bytes(tarfile.BLOCKSIZE))
        appended = hashlib.sha256(self.archive.read_bytes()).hexdigest()
        self.assertIn('Invalid release archive terminator', self.cli(appended).stderr)

    def test_manifest_revision_must_match_the_bundle_reference(self):
        metadata = manifest()
        metadata['source'] = 'f' * 40
        outcome = self.cli(self.write_archive(metadata))
        self.assertEqual(2, outcome.returncode)
        self.assertIn('Repository bundle does not match', outcome.stderr)

    def test_upgrade_history_is_bound_to_the_target_revision(self):
        path = 'repositories/whaledeck-history.bundle'
        metadata = manifest()
        payload = dict(FILES)
        for revision, count in (('a' * 40, 0), ('f' * 40, 2)):
            with self.subTest(revision=revision):
                value = f'# v2 git bundle\n{revision} refs/heads/master\n\nPACK'.encode('ascii')
                metadata['files'][path] = {'bytes': len(value), 'sha256': hashlib.sha256(value).hexdigest()}
                payload[path] = value
                outcome = self.cli(self.write_archive(metadata, payload=payload.items()))
                self.assertEqual(count, outcome.returncode, outcome.stderr)

    def test_create_release_is_reproducible_and_does_not_replace_output(self):
        staging = self.archive.parent / 'staging'
        for name, content in FILES.items():
            path = staging / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
        arguments = [
            '--distribution', 'ubuntu', '--version', '24.04', '--architecture', 'amd64',
            '--source', 'a' * 40, '--database', 'b' * 40,
        ]

        def create(destination):
            return subprocess.run(
                ['python3', '-I', str(ROOT / 'deploy/install/verify-release.py'), 'create', str(staging),
                 str(destination), *arguments], check=False, text=True, capture_output=True, timeout=10,
            )

        first = create(self.archive)
        second = create(self.archive.with_name('same-release.tar'))
        self.assertEqual(0, first.returncode, first.stderr)
        self.assertEqual(0, second.returncode, second.stderr)
        self.assertEqual(first.stdout, second.stdout)
        self.assertEqual(0, self.cli(first.stdout.strip()).returncode)
        self.assertIn('Release destination already exists', create(self.archive).stderr)

    def test_optional_layout_contract_is_versioned_revision_bound_and_checksumming_is_preserved(self):
        name = 'capabilities/managed-layout.json'
        for value, valid in [({'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'sourceRevision': 'a' * 40}, True),
                             ({'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'fileBackupLayoutVersions': [1, 2], 'sourceRevision': 'a' * 40}, True),
                             ({'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'fileBackupLayoutVersions': [True], 'sourceRevision': 'a' * 40}, False),
                             ({'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'fileBackupLayoutVersions': [1, 2], 'applicationBackupLayoutVersions': [1], 'sourceRevision': 'a' * 40}, True),
                             ({'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'applicationBackupLayoutVersions': [True], 'sourceRevision': 'a' * 40}, False),
                             ({'schemaVersion': 1, 'managedDataLayoutVersions': [True], 'sourceRevision': 'a' * 40}, False),
                             ({'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'sourceRevision': 'c' * 40}, False)]:
            payload = dict(FILES); payload[name] = json.dumps(value).encode()
            metadata = manifest(); metadata['files'][name] = {'bytes': len(payload[name]), 'sha256': hashlib.sha256(payload[name]).hexdigest()}
            result = self.cli(self.write_archive(metadata, payload=payload.items()))
            self.assertEqual(0 if valid else 2, result.returncode, result.stderr)

    def test_packager_generates_layout_capability_from_actual_immutable_source(self):
        repository = self.archive.parent / 'source'; repository.mkdir()
        subprocess.run(['git', '-C', str(repository), 'init', '-q', '-b', 'master'], check=True)
        descriptor = repository / 'deploy/host/managed-layout.json'; descriptor.parent.mkdir(parents=True)
        descriptor.write_text(json.dumps({'schemaVersion': 1, 'managedDataLayoutVersions': [1]}))
        subprocess.run(['git', '-C', str(repository), 'add', '.'], check=True)
        subprocess.run(['git', '-C', str(repository), '-c', 'user.name=QA', '-c', 'user.email=qa@example.invalid', 'commit', '-qm', 'contract'], check=True)
        revision = subprocess.check_output(['git', '-C', str(repository), 'rev-parse', 'HEAD'], text=True).strip()
        bundle = self.archive.parent / 'source.bundle'
        subprocess.run(['git', '-C', str(repository), 'bundle', 'create', str(bundle), 'master'], check=True)
        staging = self.archive.parent / 'layout-staging'
        payload = dict(FILES); payload['repositories/whaledeck.bundle'] = bundle.read_bytes()
        for name, data in payload.items():
            path = staging / name; path.parent.mkdir(parents=True, exist_ok=True); path.write_bytes(data)
        descriptor.write_text('not a committed contract')
        result = subprocess.run(['python3', '-I', str(ROOT / 'deploy/install/verify-release.py'), 'create', str(staging), str(self.archive),
                                 '--distribution', 'ubuntu', '--version', '24.04', '--architecture', 'amd64', '--source', revision,
                                 '--database', 'b' * 40, '--source-repository', str(repository)], capture_output=True, text=True, timeout=15)
        self.assertEqual(0, result.returncode, result.stderr)
        with tarfile.open(self.archive) as archive:
            value = json.load(archive.extractfile('capabilities/managed-layout.json'))
            self.assertEqual({'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'sourceRevision': revision}, value)
        self.assertFalse((staging / 'capabilities').exists())
        self.assertEqual(0, self.cli(result.stdout.strip()).returncode)

    def test_optional_database_storage_contract_requires_database_revision_and_strict_versions(self):
        name = 'capabilities/database-storage-layout.json'
        for value, valid in [({'schemaVersion': 1, 'storageLayoutVersions': [1], 'databaseRevision': 'b' * 40}, True),
                             ({'schemaVersion': 1, 'storageLayoutVersions': [1], 'serviceMountNamespaceVersions': [1], 'databaseRevision': 'b' * 40}, True),
                             ({'schemaVersion': 1, 'storageLayoutVersions': [1], 'serviceMountNamespaceVersions': [True], 'databaseRevision': 'b' * 40}, False),
                             ({'schemaVersion': 1, 'storageLayoutVersions': [1], 'serviceMountNamespaceVersions': [], 'databaseRevision': 'b' * 40}, False),
                             ({'schemaVersion': 1, 'storageLayoutVersions': [True], 'databaseRevision': 'b' * 40}, False),
                             ({'schemaVersion': 1, 'storageLayoutVersions': [1], 'databaseRevision': 'a' * 40}, False),
                             ({'schemaVersion': 1, 'storageLayoutVersions': [1], 'sourceRevision': 'b' * 40}, False)]:
            with self.subTest(value=value):
                payload = dict(FILES); payload[name] = json.dumps(value).encode()
                metadata = manifest(); metadata['files'][name] = {'bytes': len(payload[name]), 'sha256': hashlib.sha256(payload[name]).hexdigest()}
                result = self.cli(self.write_archive(metadata, payload=payload.items()))
                self.assertEqual(0 if valid else 2, result.returncode, result.stderr)

    def test_packager_binds_database_capability_to_immutable_database_bundle_revision(self):
        repository = self.archive.parent / 'database-source'; repository.mkdir()
        subprocess.run(['git', '-C', str(repository), 'init', '-q', '-b', 'main'], check=True)
        descriptor = repository / 'bootstrap/storage-layout-support.json'; descriptor.parent.mkdir()
        descriptor.write_text(json.dumps({'schemaVersion': 1, 'storageLayoutVersions': [1], 'serviceMountNamespaceVersions': [1]}))
        subprocess.run(['git', '-C', str(repository), 'add', '.'], check=True)
        subprocess.run(['git', '-C', str(repository), '-c', 'user.name=QA', '-c', 'user.email=qa@example.invalid', 'commit', '-qm', 'database contract'], check=True)
        revision = subprocess.check_output(['git', '-C', str(repository), 'rev-parse', 'HEAD'], text=True).strip()
        bundle = self.archive.parent / 'database.bundle'
        subprocess.run(['git', '-C', str(repository), 'bundle', 'create', str(bundle), 'main'], check=True)
        staging = self.archive.parent / 'database-layout-staging'
        payload = dict(FILES); payload['repositories/database-platform.bundle'] = bundle.read_bytes()
        for name, data in payload.items():
            path = staging / name; path.parent.mkdir(parents=True, exist_ok=True); path.write_bytes(data)
        descriptor.write_text('uncommitted invalid declaration')
        argv = ['python3', '-I', str(ROOT / 'deploy/install/verify-release.py'), 'create', str(staging), str(self.archive),
                '--distribution', 'ubuntu', '--version', '24.04', '--architecture', 'amd64', '--source', 'a' * 40,
                '--database', revision, '--database-repository', str(repository)]
        result = subprocess.run(argv, capture_output=True, text=True, timeout=15)
        self.assertEqual(0, result.returncode, result.stderr)
        with tarfile.open(self.archive) as archive:
            value = json.load(archive.extractfile('capabilities/database-storage-layout.json'))
            self.assertEqual({'schemaVersion': 1, 'storageLayoutVersions': [1], 'serviceMountNamespaceVersions': [1], 'databaseRevision': revision}, value)
        self.assertFalse((staging / 'capabilities').exists())
        self.assertEqual(0, self.cli(result.stdout.strip()).returncode)
        duplicate = staging / 'capabilities/database-storage-layout.json'; duplicate.parent.mkdir()
        duplicate.write_text(json.dumps(value))
        duplicate_result = subprocess.run(argv, capture_output=True, text=True, timeout=15)
        self.assertEqual(2, duplicate_result.returncode)
        self.assertIn('exactly one database layout contract source', duplicate_result.stderr)

    def test_stage_validates_all_files_before_returning_and_cleans_failed_extraction(self):
        directory = self.archive.parent / 'prepared'
        directory.mkdir()

        def stage(checksum):
            return subprocess.run(
                ['python3', '-I', str(ROOT / 'deploy/install/verify-release.py'), 'stage', str(self.archive),
                 '--sha256', checksum, '--directory', str(directory)],
                check=False, text=True, capture_output=True, timeout=10,
            )

        changed = dict(FILES)
        changed['images/containers.tar'] = b'x' * len(changed['images/containers.tar'])
        self.assertEqual(2, stage(self.write_archive(payload=changed.items())).returncode)
        self.assertEqual([], list(directory.iterdir()))
        checksum = self.write_archive()
        mismatch = subprocess.run(
            ['python3', '-I', str(ROOT / 'deploy/install/verify-release.py'), 'stage', str(self.archive),
             '--sha256', checksum, '--directory', str(directory), '--platform', 'ubuntu', '24.04', 'arm64'],
            check=False, text=True, capture_output=True, timeout=10,
        )
        self.assertEqual(2, mismatch.returncode, mismatch.stderr)
        self.assertIn('platform does not match', mismatch.stderr)
        self.assertEqual([], list(directory.iterdir()))
        result = stage(checksum)
        self.assertEqual(0, result.returncode, result.stderr)
        prepared = Path(json.loads(result.stdout)['directory'])
        self.assertEqual(directory, prepared.parent)
        self.assertEqual(0o700, prepared.stat().st_mode & 0o777)
        for name, content in FILES.items():
            self.assertEqual(content, (prepared / name).read_bytes())

    def test_stage_checks_available_blocks_before_extracting_any_files(self):
        module = runpy.run_path(str(ROOT / 'deploy/install/verify-release.py'))
        directory = self.archive.parent / 'prepared'
        directory.mkdir()
        checksum = self.write_archive()
        observed_entries = []

        def inspect_space(staging):
            observed_entries.extend(staging.iterdir())
            return SimpleNamespace(f_frsize=4096, f_bavail=3, f_bfree=1000)

        with patch.object(module['os'], 'statvfs', side_effect=inspect_space) as statvfs:
            module['verify'](self.archive, checksum)
            statvfs.assert_not_called()
            with self.assertRaisesRegex(module['InvalidRelease'], r'Release staging needs \d+ bytes but only 12288 bytes are available'):
                module['stage_release'](self.archive, checksum, directory)

        statvfs.assert_called_once()
        self.assertEqual([], observed_entries)
        self.assertEqual([], list(directory.iterdir()))


class ReleaseDownload(unittest.TestCase):
    def test_online_download_bounds_unannounced_bodies_and_reports_transfer_failures(self):
        command = r'''
source "$1"
release_work=$2
body_bytes=$3
curl_exit=$4
df() {
  printf 'Filesystem 1B-blocks Used Available Capacity Mounted\nqa 128 64 64 50%% /qa\n'
}
curl() {
  [[ $* == *'--max-filesize 32 '* ]] || return 99
  if ((body_bytes > 0)); then printf '%*s' "$body_bytes" ''; fi
  return "$curl_exit"
}
fail() { printf '%s\n' "$*" >&2; exit 1; }
download_install_release https://example.test/release.tar "$release_work/download.tar"
'''
        cases = (
            (32, 0, 0, 32, ''),
            (4096, 0, 1, 33, 'exceeds the 32-byte download budget'),
            (0, 63, 1, 0, 'exceeds the 32-byte download budget'),
            (17, 18, 1, 17, 'The HTTPS release download failed.'),
        )
        for body, curl_exit, exit_code, written, message in cases:
            with self.subTest(body=body, curl_exit=curl_exit), tempfile.TemporaryDirectory() as directory:
                result = subprocess.run(
                    ['bash', '-Eeuo', 'pipefail', '-c', command, 'test-download',
                     str(ROOT / 'deploy/install/release-install.sh'), directory, str(body), str(curl_exit)],
                    check=False, text=True, capture_output=True, timeout=10,
                )
                self.assertEqual(exit_code, result.returncode, result.stderr)
                self.assertIn(message, result.stderr)
                self.assertEqual(written, (Path(directory) / 'download.tar').stat().st_size)


class BundledDependencies(unittest.TestCase):
    def test_package_selection_and_ledger_order(self):
        subprocess.run(['bash', ROOT / 'deploy/validation/test_bundled_debs.sh'], check=True, timeout=20)


class ReleaseUpgrade(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.source = self.root / 'source'
        self.checkout = self.root / 'checkout'
        self.history = self.root / 'repositories' / 'whaledeck-history.bundle'
        self.history.parent.mkdir()
        self.source.mkdir()
        self.git(self.source, 'init', '--quiet', '--initial-branch=master')
        self.git(self.source, 'config', 'user.name', 'Installer QA')
        self.git(self.source, 'config', 'user.email', 'qa@example.test')
        (self.source / '.gitignore').write_text('.env\n', encoding='utf-8')
        self.commit('first revision')
        self.previous = self.git(self.source, 'rev-parse', 'HEAD')
        self.git(self.root, 'clone', '--quiet', '--depth=1', self.source.as_uri(), str(self.checkout))
        (self.checkout / '.env').write_bytes(b'private runtime config\n')

    @staticmethod
    def git(path, *arguments):
        return subprocess.run(['git', '-C', str(path), *arguments], check=True,
                              text=True, capture_output=True, timeout=10).stdout.strip()

    def commit(self, message):
        self.git(self.source, 'add', '--all')
        self.git(self.source, 'commit', '--quiet', '--allow-empty', '-m', message)

    def pack(self):
        self.git(self.source, 'bundle', 'create', '--version=2', str(self.history), 'master')
        return self.git(self.source, 'rev-parse', 'HEAD')

    def execute(self, target):
        return subprocess.run(
            ['bash', '-ec', r'''
source "$1"
as_owner() { "$@"; }
fail() { echo "$1" >&2; exit 1; }
canonical_repository() { printf '%s\n' "$1"; }
release_directory=$2
prepare_release_upgrade_checkout "$3" master "$4" whaledeck-history.bundle "$5"
advance_release_checkout "$3" master "$4" "$5"
''', 'release-upgrade', str(ROOT / 'deploy/install/release-install.sh'), str(self.root),
             self.source.as_uri(), str(self.checkout), target],
            check=False, text=True, capture_output=True, timeout=10,
        )

    def test_offline_fast_forward_preserves_configuration_and_can_be_replayed(self):
        (self.source / 'revision.txt').write_text('updated\n', encoding='utf-8')
        self.commit('next revision')
        target = self.pack()
        for _ in range(2):
            result = self.execute(target)
            self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(target, self.git(self.checkout, 'rev-parse', 'HEAD'))
        self.assertEqual('updated\n', (self.checkout / 'revision.txt').read_text(encoding='utf-8'))
        self.assertEqual(b'private runtime config\n', (self.checkout / '.env').read_bytes())

    def test_non_ancestor_release_is_rejected_without_moving_the_checkout(self):
        self.git(self.source, 'switch', '--quiet', '--orphan', 'divergent')
        self.commit('unrelated version')
        self.git(self.source, 'branch', '--force', 'master', 'HEAD')
        result = self.execute(self.pack())
        self.assertNotEqual(0, result.returncode)
        self.assertIn('is not an ancestor', result.stderr)
        self.assertEqual(self.previous, self.git(self.checkout, 'rev-parse', 'HEAD'))
        self.assertEqual(b'private runtime config\n', (self.checkout / '.env').read_bytes())

    def test_upgrade_cannot_overwrite_ignored_private_configuration(self):
        (self.source / '.gitignore').write_text('', encoding='utf-8')
        (self.source / '.env').write_text('tracked fixture\n', encoding='utf-8')
        self.commit('track a conflicting file')
        result = self.execute(self.pack())
        self.assertNotEqual(0, result.returncode)
        self.assertEqual(self.previous, self.git(self.checkout, 'rev-parse', 'HEAD'))
        self.assertEqual(b'private runtime config\n', (self.checkout / '.env').read_bytes())


class ReleaseStorage(unittest.TestCase):
    def validate(self, response):
        with tempfile.TemporaryDirectory(prefix='release-storage-') as folder:
            root = Path(folder); helper = root / 'deploy/install/storage-plan.py'; helper.parent.mkdir(parents=True)
            helper.write_text('import sys\nprint(' + repr(response) + ')\n')
            return subprocess.run(['bash', '-ec', r'''
source "$1"
installer_root=$2; database_dir=/srv/repos/database-platform; source_dir=/srv/repos/whale-deck
managed_data_root=/srv/managed/data; initialize_existing_storage=true
fail() { echo "$1" >&2; exit 1; }
log() { :; }
validate_release_storage
printf '%s\n' "${database_storage_arguments[@]}"
''', 'release-storage', str(ROOT / 'deploy/install/release-install.sh'), str(root)],
                check=False, text=True, capture_output=True, timeout=10)

    def test_release_uses_the_same_resolved_namespaces_and_explicit_initialization_arguments(self):
        result = self.validate('NVME_DATA_ROOT\t/srv/runtime\nHDD_DATA_ROOT\t/srv/persistent\nDATABASE_PLATFORM_STORAGE_MODE\tlocal-retention')
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(['--runtime-root', '/srv/runtime', '--backup-root', '/srv/persistent', '--storage-mode',
                          'local-retention', '--initialize-existing'], result.stdout.splitlines())

    def test_incomplete_duplicate_unknown_and_empty_storage_responses_are_rejected(self):
        for response in ['NVME_DATA_ROOT\t/srv/runtime', 'NVME_DATA_ROOT\t/srv/a\nNVME_DATA_ROOT\t/srv/b',
                         'OTHER\t/srv/runtime', 'NVME_DATA_ROOT\t']:
            with self.subTest(response=response):
                self.assertNotEqual(0, self.validate(response).returncode)


class InstallationLock(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.directory = self.root / 'lock'
        self.directory.mkdir()
        self.directory.chmod(0o1777)
        self.path = self.directory / 'whaledeck-install.lock'

    def acquire(self):
        return subprocess.run(
            ['bash', '-ec', '''
umask 077
source "$1"
fail() { echo "$1" >&2; exit 1; }
acquire_install_lock "$2"
''', 'installation-lock', str(ROOT / 'deploy/install/release-install.sh'), str(self.directory)],
            check=False, text=True, capture_output=True, timeout=5,
        )

    def test_new_and_existing_locks_use_the_same_file_without_truncation(self):
        created = self.acquire()
        self.assertEqual(0, created.returncode, created.stderr)
        self.assertEqual(0o600, self.path.stat().st_mode & 0o777)
        self.path.write_bytes(b'installer lock\n')
        inode = self.path.stat().st_ino
        with self.path.open('r+b') as stream:
            fcntl.flock(stream, fcntl.LOCK_EX)
            busy = self.acquire()
            self.assertEqual(1, busy.returncode)
            self.assertIn('Another Whale Deck installation is running', busy.stderr)
        self.assertEqual(0, self.acquire().returncode)
        self.assertEqual(inode, self.path.stat().st_ino)
        self.assertEqual(b'installer lock\n', self.path.read_bytes())

    def test_wrong_file_type_and_unprotected_directory_are_refused(self):
        sentinel = self.root / 'sentinel'
        sentinel.write_bytes(b'untouched\n')
        sentinel.chmod(0o600)
        self.path.symlink_to(sentinel)
        invalid = self.acquire()
        self.assertEqual(1, invalid.returncode)
        self.assertIn('unsafe installer lock', invalid.stderr)
        self.assertTrue(self.path.is_symlink())
        self.assertEqual(b'untouched\n', sentinel.read_bytes())
        self.directory.chmod(0o777)
        invalid = self.acquire()
        self.assertEqual(1, invalid.returncode)
        self.assertIn('writable without sticky protection', invalid.stderr)


class ReleaseRecovery(unittest.TestCase):
    current = 'a' * 40
    previous = 'b' * 40
    new = 'c' * 40

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.helper = self.root / 'installed-revisions.py'
        self.state = self.root / 'deployment-revisions.json'
        self.control = ROOT / 'deploy/host/whaledeck-platform-revisions.py'

    def preflight(self, selection, pending=None, last=None, running=None):
        self.helper.write_text(f"""
from functools import partial
from os import geteuid
from pathlib import Path
from runpy import run_path

STATE = Path({str(self.root)!r})
Ledger = partial(run_path({str(self.control)!r})['Ledger'], owner=geteuid())
def commit_exists(revision):
    return revision in {tuple([self.current, self.previous, self.new])!r}
def RunningRevision():
    return lambda: {running!r}
""", encoding='utf-8')
        self.helper.chmod(0o750)
        receipt = json.dumps(dict(schemaVersion=1, currentRevision=self.current,
                                  previousRevision=self.previous, pending=pending, lastCompleted=last))
        self.state.write_text(receipt, encoding='utf-8')
        self.state.chmod(0o600)
        result = subprocess.run(
            ['bash', '-ec', '''
source "$1"
fail() { echo "$1" >&2; exit 1; }
release_source_revision=$3
check_release_recovery_target "$2"
''', 'release-recovery', str(ROOT / 'deploy/install/release-install.sh'), str(self.helper), selection],
            check=False, text=True, capture_output=True, timeout=10,
        )
        self.assertEqual(receipt, self.state.read_text(encoding='utf-8'))
        return result

    @staticmethod
    def operation(action, revision):
        return dict(action=action, revision=revision, token='e' * 32)

    def test_only_the_recorded_previous_release_can_recover_a_completed_upgrade(self):
        self.assertEqual('recover\n', self.preflight(self.previous).stdout)
        self.assertEqual(1, self.preflight(self.new).returncode)

    def test_interrupted_upgrade_recovers_its_last_successful_release(self):
        update = self.operation('update', self.new)
        self.assertEqual('recover\n', self.preflight(self.current, pending=update).stdout)
        self.assertEqual(1, self.preflight(self.previous, pending=update).returncode)

    def test_retry_honors_pending_recovery_and_replay_requires_live_proof(self):
        pending = self.operation('rollback', self.previous)
        self.assertEqual('recover\n', self.preflight(self.previous, pending=pending).stdout)
        self.assertEqual(1, self.preflight(self.current, pending=pending).returncode)
        completed = self.operation('rollback', self.current)
        self.assertEqual('already-running\n',
                         self.preflight(self.current, last=completed, running=self.current).stdout)
        self.assertEqual(1, self.preflight(self.current, last=completed, running=self.new).returncode)

    def test_recovery_cli_requires_a_single_full_release_mode(self):
        launcher = ['bash', str(ROOT / 'install.sh'), '--recover-previous', '--dry-run']
        package = ['--offline', 'previous.tar', '--release-sha256', '1' * 64]
        planned = subprocess.run(launcher + package, check=False, text=True, capture_output=True, timeout=10)
        self.assertEqual(0, planned.returncode, planned.stderr)
        self.assertLess(planned.stdout.index('check the workstation storage'),
                        planned.stdout.index('Verify and stage the release archive'))
        self.assertIn('complete the rollback ledger', planned.stdout)
        self.assertNotIn('prerequisite packages', planned.stdout)
        custom = subprocess.run(launcher + package + ['--install-root', '/opt/whaledeck'], check=False, text=True, capture_output=True, timeout=10)
        self.assertEqual(0, custom.returncode, custom.stderr)
        self.assertEqual(planned.stdout, custom.stdout)
        # Actual execution validates root-owned repository registration before
        # package/service changes; dry-run remains entirely side-effect free.
        for arguments in ([], package + ['--upgrade'], package + ['--prepare-only'],
                          package + ['--dependencies-only']):
            with self.subTest(arguments=arguments):
                result = subprocess.run(launcher + arguments, check=False, text=True, capture_output=True, timeout=10)
                self.assertEqual(2, result.returncode)


class ReleaseDependencyLock(unittest.TestCase):
    def test_packager_carries_native_site_image_and_refuses_its_absence(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); binaries = root / 'bin'; binaries.mkdir()
            stub = binaries / 'docker'
            stub.write_text('''#!/usr/bin/env python3
import json,os,sys
from pathlib import Path
args=sys.argv[1:]
with open(os.environ['SITE_PACKAGER_QA_LOG'],'a') as log: log.write(json.dumps(args)+'\\n')
if args[:2]==['image','inspect']:
    if args[-1].startswith('nginx:') and os.environ.get('SITE_PACKAGER_QA_MISSING')=='1': sys.exit(3)
    print(os.environ['SITE_PACKAGER_QA_REVISION'] if 'org.opencontainers.image.revision' in args[args.index('--format')+1] else 'sha256:'+'b'*64)
elif args[:2]==['image','save']:
    Path(args[args.index('--output')+1]).write_bytes(b'controlled image archive fixture')
elif args[:2]!=['image','tag']:
    sys.exit(4)
''')
            stub.chmod(0o700)
            image_file = root / 'database.env'
            names = ('POSTGRES_IMAGE', 'MARIADB_IMAGE', 'MONGODB_IMAGE', 'MSSQL_IMAGE', 'VALKEY_IMAGE', 'VALKEY72_IMAGE', 'AUTHENTIK_IMAGE')
            image_file.write_text(''.join(f'{name}=registry.example/{name.lower()}@sha256:{"a" * 64}\n' for name in names))
            log = root / 'calls.jsonl'; revision = 'e' * 40
            environment = {**os.environ, 'PATH': str(binaries) + os.pathsep + os.environ['PATH'],
                'SITE_PACKAGER_QA_LOG': str(log), 'SITE_PACKAGER_QA_REVISION': revision}
            for missing in (False, True):
                with self.subTest(missing=missing):
                    log.write_text(''); output = root / ('missing' if missing else 'images')
                    process = subprocess.run(['bash', str(ROOT / 'deploy/install/prepare-release-images.sh'), str(output),
                        str(image_file), revision, 'amd64'], env={**environment, 'SITE_PACKAGER_QA_MISSING': '1' if missing else '0'},
                        capture_output=True, text=True, timeout=10)
                    self.assertEqual(3 if missing else 0, process.returncode, process.stderr)
                    calls = [json.loads(line) for line in log.read_text().splitlines()]
                    self.assertFalse(list(root.glob('.release-images.*')))
                    if missing:
                        self.assertFalse(output.exists()); self.assertFalse(any(call[:2] == ['image', 'save'] for call in calls))
                    else:
                        lock = (output / 'dependencies.lock').read_text().splitlines()
                        self.assertEqual(8, len(lock)); self.assertTrue(lock[-1].startswith('SITE_RUNTIME_IMAGE nginx:'))
                        self.assertEqual('b' * 64, lock[-1].split()[2])
                        saved = next(call for call in calls if call[:2] == ['image', 'save'])
                        self.assertEqual(12, sum(item.startswith('whaledeck-release/') for item in saved))
                        self.assertIn('whaledeck-release/site_runtime_image:' + 'b' * 64, saved)
                        for call in calls:
                            if call[:2] in (['image', 'inspect'], ['image', 'save']):
                                self.assertEqual('linux/amd64', call[call.index('--platform') + 1])

    def test_database_and_site_locks_remain_separate_and_legacy_recovery_is_readable(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); (root / 'images').mkdir()
            names = ('POSTGRES_IMAGE', 'MARIADB_IMAGE', 'MONGODB_IMAGE', 'MSSQL_IMAGE', 'VALKEY_IMAGE', 'VALKEY72_IMAGE', 'AUTHENTIK_IMAGE')
            environment = root / 'database.env'
            environment.write_text(''.join(f'{name}=registry.example/{name.lower()}@sha256:{"a" * 64}\n' for name in names))
            database = ''.join(f'{name} registry.example/{name.lower()}@sha256:{"a" * 64} {"b" * 64}\n' for name in names)
            site = f'SITE_RUNTIME_IMAGE nginx:1.29-alpine@sha256:{"c" * 64} {"d" * 64}\n'
            command = r'''
source "$1"
fail() { printf '%s\n' "$*" >&2; exit 2; }
read_env_value() { awk -v key="$1" 'index($0,key "=")==1 {print substr($0,length(key)+2); exit}' "$2"; }
release_directory=$2
read_release_database_images "$3"
printf '%s\n' "${release_database_images[@]}"
printf 'SITE_COUNT=%s\n' "${#release_site_images[@]}"
if ((${#release_site_images[@]})); then printf '%s\n' "${release_site_images[@]}"; fi
'''
            for label, text, success in (
                    ('qualified-legacy-seven', database, True), ('new-site-runtime', database + site, True),
                    ('missing-database', database.split('\n', 1)[1], False),
                    ('floating-site', database + site.replace('@sha256:' + 'c' * 64, ''), False),
                    ('wrong-site-key', database + site.replace('SITE_RUNTIME_IMAGE ', 'NGINX_IMAGE '), False),
                    ('duplicate-site', database + site + site, False),
                    ('bad-manifest', database + site.replace('d' * 64, 'e' * 63), False)):
                with self.subTest(label=label):
                    (root / 'images/dependencies.lock').write_text(text)
                    result = subprocess.run(['bash', '-Eeuo', 'pipefail', '-c', command, 'lock-test',
                        str(ROOT / 'deploy/install/release-install.sh'), str(root), str(environment)], capture_output=True, text=True, timeout=10)
                    self.assertEqual(0 if success else 2, result.returncode, result.stderr)
                    if success:
                        self.assertEqual(7, sum(line.startswith(name + '=') for line in result.stdout.splitlines() for name in names))
                        self.assertIn('SITE_COUNT=' + ('1' if text == database + site else '0'), result.stdout)
                        if text == database + site:
                            self.assertIn('SITE_RUNTIME_IMAGE=whaledeck-release/site_runtime_image:' + 'd' * 64, result.stdout)


class ReleaseImageInventory(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.inventory = runpy.run_path(str(ROOT / 'deploy/security/release-sbom.py'))

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.blobs = self.root / 'blobs/sha256'
        self.blobs.mkdir(parents=True)
        self.release = {'source': '1' * 40, 'platform': {'architecture': 'amd64'}}
        self.tag = f"docker.io/whaledeck-release/api:{self.release['source']}"

    def blob(self, content):
        data = json.dumps(content, sort_keys=True).encode('utf-8')
        checksum = hashlib.sha256(data).hexdigest()
        (self.blobs / checksum).write_bytes(data)
        return {'size': len(data), 'digest': f'sha256:{checksum}'}

    def image(self, architecture='amd64', revision=None):
        config = self.blob({'architecture': architecture, 'os': 'linux',
                            'config': {'Labels': {'org.opencontainers.image.revision': revision or self.release['source']}}})
        descriptor = self.blob({'config': config, 'layers': []})
        return {**descriptor, 'mediaType': self.inventory['MANIFEST_TYPES'][0],
                'annotations': {'io.containerd.image.name': self.tag}}

    def select(self, descriptors, expected=None):
        (self.root / 'index.json').write_text(json.dumps({'schemaVersion': 2, 'manifests': descriptors}), encoding='utf-8')
        return self.inventory['select_images'](self.release, self.root, expected or {self.tag: ('app-api', None)})

    def test_associated_attestation_does_not_become_a_second_image(self):
        target = self.image()
        attestation = {**self.blob({'subject': target['digest']}), 'mediaType': target['mediaType'],
                       'annotations': {'io.containerd.manifest.subject': target['digest']}}
        self.assertEqual([('app-api', target)], self.select([target, attestation]))
        attestation['annotations']['io.containerd.manifest.subject'] = 'sha256:' + '2' * 64
        with self.assertRaisesRegex(self.inventory['InvalidInventory'], 'attestations'):
            self.select([target, attestation])

    def test_image_inventory_refuses_wrong_revision_platform_and_duplicate_targets(self):
        target = self.image()
        for invalid, reason in (([self.image(architecture='arm64')], 'platform'),
                                ([self.image(revision='2' * 40)], 'revision'),
                                ([target, target], 'image set')):
            with self.subTest(reason=reason), self.assertRaisesRegex(self.inventory['InvalidInventory'], reason):
                self.select(invalid)
        with self.assertRaisesRegex(self.inventory['InvalidInventory'], 'digest'):
            self.select([target], {self.tag: ('app-api', 'sha256:' + '3' * 64)})

    def test_checksum_refusal_leaves_unverified_tool_unextracted(self):
        archive = self.root / 'unverified-tool.tar.gz'
        archive.write_bytes(b'invalid tool archive\n')
        output = self.root / 'syft'
        with self.assertRaisesRegex(self.inventory['InvalidInventory'], 'checksum'):
            self.inventory['install_scanner'](archive, output, self.inventory['SYFT_ARCHIVES'])
        self.assertFalse(output.exists())

    def test_dependency_image_inventory_keeps_pinned_tagged_repository_references(self):
        images = self.root / 'images'
        images.mkdir()
        lock = images / 'dependencies.lock'
        names = self.inventory['DEPENDENCIES']
        lock.write_text(''.join(f'{name} registry.example:5000/project/{name.lower()}:18@sha256:{"e" * 64} {"f" * 64}\n'
                                for name in names), encoding='utf-8')
        targets = self.inventory['expected_images'](self.root, self.release['source'])
        self.assertEqual(11, len(targets))
        self.assertEqual(('database-postgres', 'sha256:' + 'f' * 64),
                         targets['docker.io/whaledeck-release/postgres_image:' + 'f' * 64])

    def test_optional_site_runtime_is_inventoried_as_a_separate_pinned_image(self):
        images = self.root / 'images'; images.mkdir()
        lock = images / 'dependencies.lock'
        database = ''.join(f'{name} registry.example/{name.lower()}@sha256:{"a" * 64} {"b" * 64}\n' for name in self.inventory['DEPENDENCIES'])
        site = f'SITE_RUNTIME_IMAGE nginx:1.29-alpine@sha256:{"c" * 64} {"d" * 64}\n'
        lock.write_text(database + site)
        targets = self.inventory['expected_images'](self.root, self.release['source'])
        self.assertEqual(12, len(targets))
        self.assertEqual(('site-runtime-nginx', 'sha256:' + 'd' * 64), targets['docker.io/whaledeck-release/site_runtime_image:' + 'd' * 64])
        for invalid in (database + site + site, database + site.replace('@sha256:' + 'c' * 64, ''), site):
            with self.subTest(invalid=invalid), self.assertRaises(self.inventory['InvalidInventory']):
                lock.write_text(invalid)
                self.inventory['expected_images'](self.root, self.release['source'])

    def test_image_scan_failure_exposes_process_status_without_scanner_text(self):
        run = self.inventory['run_image_scan']
        command = [sys.executable, '-c', 'import sys; sys.stderr.write("private scanner details"); sys.exit(7)']
        parameters = {'work': self.root, 'environment': {}, 'output': subprocess.DEVNULL,
                      'failure': 'Syft could not catalog database-mssql'}
        log_path = self.root / 'tool.log'
        with log_path.open('wb') as log:
            with self.assertRaises(self.inventory['InvalidInventory']) as failure:
                run(command, errors=log, **parameters)
        self.assertEqual('Syft could not catalog database-mssql (exit code 7)', str(failure.exception))
        self.assertEqual('private scanner details', log_path.read_text())

        for outcome, expected in (
            (subprocess.CompletedProcess(command, -9), 'signal 9'),
            (subprocess.TimeoutExpired(command, 900, stderr=b'private scanner details'), 'timeout after 900 seconds'),
        ):
            with self.subTest(expected=expected), patch.object(subprocess, 'run', side_effect=[outcome]):
                with self.assertRaises(self.inventory['InvalidInventory']) as failure:
                    run(command, errors=subprocess.DEVNULL, **parameters)
            self.assertEqual(f'Syft could not catalog database-mssql ({expected})', str(failure.exception))

    def test_vulnerability_database_must_be_current_and_from_the_approved_source(self):
        status = {
            'valid': True, 'schemaVersion': 'v6.1.10', 'built': '2026-12-08T06:00:00Z',
            'from': 'https://grype.anchore.io/databases/v6/database.tar.zst?checksum=sha256%3A' + 'e' * 64,
        }
        now = datetime(2026, 12, 8, 10, tzinfo=timezone.utc)
        self.assertEqual('e' * 64, self.inventory['scanner_database'](status, now)['archiveSha256'])
        for field, value, reason, exit_status in (
            ('built', '2026-11-30T06:00:00Z', 'current', 4),
            ('built', '2026-12-08T06:00:00', 'build time', 3),
            ('built', '2026-12-08T10:05:01Z', 'build time', 3),
            ('from', status['from'].replace('grype.anchore.io', 'unapproved.example'), 'approved feed', 3),
            ('valid', False, 'approved feed', 3),
            ('schemaVersion', None, 'incomplete database metadata', 3),
        ):
            with self.subTest(field=field):
                with self.assertRaisesRegex(self.inventory['GrypeDatabaseFailure'], reason) as failure:
                    self.inventory['scanner_database']({**status, field: value}, now)
                self.assertEqual(exit_status, failure.exception.exit_status)

    def test_vulnerability_exception_is_limited_to_the_exact_image_and_expires(self):
        target = {'target': 'app-api', 'manifestDigest': 'sha256:' + '1' * 64}
        match = {'vulnerability': {'id': 'CVE-2099-0001', 'severity': 'High',
                                   'fix': {'state': 'fixed', 'versions': ['2.0']}},
                 'artifact': {'name': 'fixture', 'version': '1.0', 'purl': 'pkg:npm/fixture@1.0'}}
        approved = {'manifestDigest': target['manifestDigest'], 'vulnerability': 'CVE-2099-0001',
                    'packageUrl': 'pkg:npm/fixture@1.0', 'expires': '2026-12-08', 'reason': 'QA exception'}
        path = self.root / 'exceptions.json'
        path.write_text(json.dumps({'exceptions': [approved]}), encoding='utf-8')
        exceptions, policy = self.inventory['read_exceptions'](path)
        self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), policy)
        report = self.inventory['remediation_findings']
        self.assertEqual('exception', report(target, [match], exceptions, date(2026, 12, 8))[0]['status'])
        expired = report(target, [match], exceptions, date(2026, 12, 9))[0]
        self.assertEqual(('open', ['2.0'], approved), (expired['status'], expired['fixedIn'], expired['exception']))
        another = {**target, 'manifestDigest': 'sha256:' + '2' * 64}
        self.assertEqual('open', report(another, [match], exceptions, date(2026, 12, 8))[0]['status'])
        path.write_text(json.dumps({'exceptions': [approved, approved]}), encoding='utf-8')
        with self.assertRaises(self.inventory['InvalidExceptionPolicy']):
            self.inventory['read_exceptions'](path)


class ReleaseImportProgress(unittest.TestCase):
    def test_import_stops_before_writes_or_the_next_archive_on_capacity_failure(self):
        script = r'''
set -eu
source "$1"
release_directory='/private fixture'
installer_root='/private fixture'
log() { printf '%s\n' "$*"; }
fail() { log "$*"; exit 1; }
count=0
report_image_space() {
  count=$((count+1))
  [[ $count != "$stop" ]]
}
validate_release_storage() { [[ $stop != reserve ]] || exit 1; }
docker() { echo write; [[ $stop != image ]]; }
stop=$2
load_release_archive containers.tar
load_release_archive purchase-list-generator.tar
'''
        for stage, writes in [('1', 0), ('2', 1), ('reserve', 1), ('image', 1), ('ok', 2)]:
            with self.subTest(stage=stage):
                result = subprocess.run(['bash', '-c', script, 'check', ROOT/'deploy/install/release-install.sh', stage],
                                        capture_output=True, text=True, timeout=5)
                self.assertEqual(0 if stage == 'ok' else 1, result.returncode, result.stderr)
                self.assertEqual(writes, result.stdout.splitlines().count('write'))
                self.assertNotIn('/private fixture', result.stdout + result.stderr)

    def test_import_logging_preserves_arguments_and_stops_on_error(self):
        script = r'''
set -eu
source "$1"
release_directory='/private fixture'
log() { printf '%s\n' "$*"; }
fail() { log "$*"; exit 1; }
report_image_space() { log "storage $1"; }
validate_release_storage() { log "selected storage checked"; }
docker() {
  [[ $# == 4 && $1 == image && $2 == load && $3 == --input && $4 == "$release_directory/images/$archive" ]] || return 42
  return "$exit_code"
}
exit_code=$2
archive=$3
load_release_archive "$archive"
echo complete
'''
        for filename in ('containers.tar', 'purchase-list-generator.tar', 'site-examples/node.oci.tar'):
            for code in (0, 1):
                with self.subTest(filename=filename, code=code):
                    run = subprocess.run(['bash', '-c', script, 'image-progress',
                        ROOT / 'deploy/install/release-install.sh', str(code), filename],
                        capture_output=True, text=True, timeout=5)
                    self.assertEqual(run.returncode, code, run.stderr)
                    self.assertIn('Importing ' + filename + ' into Docker.', run.stdout)
                    self.assertNotIn('/private fixture', run.stdout)
                    self.assertEqual('Docker imported ' in run.stdout, code == 0)
                    self.assertEqual('complete' in run.stdout, code == 0)
                    self.assertTrue(run.stdout.startswith('storage before ' + filename + '\n'))
                    self.assertIn('storage after ' + ('failed ' if code else '') + filename, run.stdout)
                    self.assertEqual('selected storage checked' in run.stdout, code == 0)
                    self.assertEqual('Docker could not import ' in run.stdout, code != 0)
                    self.assertRegex(run.stdout, r' (?:in|after) [0-9]+s\.')

    def test_shallow_bundle_checkout_checks_integrity_without_listing_history(self):
        with tempfile.TemporaryDirectory() as root:
            repo = Path(root) / 'source'
            out = Path(root) / 'restored'
            out.mkdir()
            def git(*args):
                return subprocess.check_output(['git', '-c', 'user.name=QA', '-c', 'user.email=qa@example.invalid',
                    '-c', 'commit.gpgsign=false', '-c', 'core.hooksPath=/dev/null', *args], cwd=root, text=True).strip()
            git('init', '-q', '-b', 'main', str(repo))
            for value in ('first', 'second'):
                (repo / 'entry').write_text(value)
                git('-C', str(repo), 'add', 'entry')
                git('-C', str(repo), 'commit', '-qm', value)
            revision = git('-C', str(repo), 'rev-parse', 'HEAD')
            bundle = Path(root) / 'repositories/test.bundle'
            bundle.parent.mkdir()
            git('-C', str(repo), 'bundle', 'create', str(bundle), 'main')
            def checkout(destination):
                return subprocess.run(['bash', '-ec',
                    'source "$1"; release_directory=$2; materialize_release_checkout main "$3" test.bundle "$4"',
                    'verify', ROOT / 'deploy/install/release-install.sh', root, destination, revision],
                    timeout=10, capture_output=True, text=True)
            result = checkout(out)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertNotIn('dangling', result.stdout + result.stderr)
            self.assertEqual((out / 'entry').read_text(), 'second')
            self.assertEqual(git('-C', str(out), 'rev-parse', 'HEAD'), revision)
            broken = Path(root) / 'broken'
            broken.mkdir()
            bundle.write_bytes(bundle.read_bytes()[:-10])
            self.assertNotEqual(checkout(broken).returncode, 0)


class DependencyFailureDiagnostics(unittest.TestCase):
    def run_stage(self, release, exit_code):
        installer = (ROOT / 'install.sh').read_text()
        functions = installer[installer.index('report_dependency_failure() {'):installer.index('read_env_value() {')]
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp) / 'bootstrap'
            folder.mkdir()
            for name, script in {
                'install-dependencies.sh': f'exit {exit_code}',
                'install-workstation-update-systemd.sh': 'echo update-started',
            }.items():
                path = folder / name
                path.write_text('#!/bin/bash\n' + script + '\n')
                path.chmod(0o700)
            docker = Path(tmp) / 'docker'
            docker.write_text('''#!/bin/bash
[[ $1 == container && $2 == inspect && $3 == --format ]] || exit 2
[[ $4 == *'.State.OOMKilled'* && $4 != *'.Log'* && $4 != *'.Env'* ]] || exit 3
echo '/database-platform-postgres running healthy 0 0 false'
echo '/database-platform-sqlserver restarting unhealthy 1 137 true'
echo '/database-platform-valkey running healthy 0 0 false unwanted'
echo '/database-platform-unknown running healthy 0 0 false'
echo 'unwanted' >&2
exit 1
''')
            docker.chmod(0o700)
            return subprocess.run(['bash', '-Eeuo', 'pipefail', '-c', functions + '''
log() { echo "$1"; }
release_mode=$1
database_storage_arguments=()
release_database_images=()
prepare_release_authentik() { :; }
deploy_dependencies "$2"
echo next-stage
''', 'test', release, tmp], env={'PATH': tmp + ':/usr/bin:/bin'},
                                  capture_output=True, text=True, timeout=12)

    def test_dependency_exit_survives_partial_inspection_and_redacts_unexpected_output(self):
        for mode in ('true', 'false'):
            with self.subTest(mode=mode):
                result = self.run_stage(mode, 43)
                self.assertEqual(result.returncode, 43, result.stderr)
                self.assertEqual(result.stdout.splitlines(), [
                    'Stage 6/7 dependency setup failed (exit 43). Container state at failure:',
                    'postgres status=running health=healthy restarts=0 exit=0 oomKilled=false',
                    'sqlserver status=restarting health=unhealthy restarts=1 exit=137 oomKilled=true',
                ])
                self.assertEqual(result.stderr, '')

    def test_success_never_runs_failure_inspection(self):
        for mode in ('true', 'false'):
            result = self.run_stage(mode, 0)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(result.stdout, ('update-started\n' if mode == 'false' else '') + 'next-stage\n')


if __name__ == '__main__':
    unittest.main()
