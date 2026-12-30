"""Immutable Git declarations and readonly layout preflight at real boundaries."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('layout_compatibility', ROOT / 'deploy/host/whaledeck-layout-compatibility.py')
M = importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(M)


class LayoutCompatibilityTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='wd-layout-compatibility-')
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)
        self.repo = self.folder / 'source'; self.repo.mkdir()
        self.git('init', '-q', '-b', 'master')
        self.git('-c', 'user.name=Layout QA', '-c', 'user.email=qa@example.invalid', 'commit', '--allow-empty', '-qm', 'legacy')
        self.legacy = self.git('rev-parse', 'HEAD').strip()
        self.path = self.repo / M.SOURCE_CONTRACT; self.path.parent.mkdir(parents=True)
        self.versions = {'schemaVersion': 1, 'managedDataLayoutVersions': [1]}
        self.current = self.commit(self.versions)
        self.profile = {'schemaVersion': 1, 'dataRoot': '/srv/managed/data'}

    def git(self, *args):
        return subprocess.check_output(['git', '-C', str(self.repo), *args], stderr=subprocess.DEVNULL, text=True)

    def commit(self, value):
        self.path.write_text(json.dumps(value) if not isinstance(value, str) else value)
        self.git('add', M.SOURCE_CONTRACT)
        self.git('-c', 'user.name=Layout QA', '-c', 'user.email=qa@example.invalid', 'commit', '-qm', 'contract')
        return self.git('rev-parse', 'HEAD').strip()

    def test_legacy_target_remains_supported_only_at_legacy_location(self):
        missing = M.source_contract(self.repo, self.legacy)
        self.assertIsNone(missing)
        M.require_compatible(dict(self.profile, dataRoot='/data/WhaleDeck'), missing)
        with self.assertRaisesRegex(M.Rejected, 'UNSUPPORTED'): M.require_compatible(self.profile, missing)

    def test_fresh_registered_storage_requires_every_consumer_before_registration_exists(self):
        installer = self.fixture_installer()
        command = ['python3', '-I', str(installer / 'deploy/host/whaledeck-layout-compatibility.py'),
                   'source', '--repository', str(self.repo), '--data-root', '/srv/managed/data',
                   '--require-registered-storage', '--revision']
        refused = subprocess.run([*command, self.current], capture_output=True, timeout=10)
        self.assertEqual(2, refused.returncode)
        capabilities = {**self.versions, 'fileBackupLayoutVersions': [1, 2], 'applicationBackupLayoutVersions': [1],
                        'runtimeImageCacheLayoutVersions': [1], 'developmentStorageLayoutVersions': [1, 2, 3, 4]}
        current = self.commit(capabilities)
        passed = subprocess.run([*command, current], capture_output=True, text=True, timeout=10)
        self.assertEqual(0, passed.returncode, passed.stderr)
        receipt = json.loads(passed.stdout)
        self.assertEqual((2, 1, 1, 4), tuple(receipt[k] for k in ['fileBackupLayoutVersion',
                         'applicationBackupLayoutVersion', 'runtimeImageCacheLayoutVersion', 'developmentStorageLayoutVersion']))

    def test_committed_declaration_controls_compatibility_and_dirty_worktree_does_not(self):
        index = (self.repo / '.git/index').read_bytes(); head = self.git('rev-parse', 'HEAD')
        self.path.write_text('{"schemaVersion":1,"managedDataLayoutVersions":[2]}')
        declaration = M.source_contract(self.repo, self.current)
        self.assertEqual(self.versions, declaration)
        M.require_compatible(self.profile, declaration)
        self.assertEqual(index, (self.repo / '.git/index').read_bytes())
        self.assertEqual(head, self.git('rev-parse', 'HEAD'))

    def test_supported_versions_are_checked_even_at_legacy_location(self):
        future = self.commit({'schemaVersion': 1, 'managedDataLayoutVersions': [2]})
        declaration = M.source_contract(self.repo, future)
        for profile in [self.profile, dict(self.profile, dataRoot='/data/WhaleDeck')]:
            with self.assertRaisesRegex(M.Rejected, 'UNSUPPORTED'): M.require_compatible(profile, declaration)

    def test_file_history_layout_requires_explicit_support_even_at_legacy_managed_root(self):
        for root in ['/data/WhaleDeck', '/srv/managed/data']:
            profile = dict(self.profile, dataRoot=root)
            with self.assertRaisesRegex(M.Rejected, 'UNSUPPORTED'):
                M.require_compatible(profile, self.versions, backup_version=2)
            M.require_compatible(profile, {**self.versions, 'fileBackupLayoutVersions': [1, 2]}, backup_version=2)
        with self.assertRaisesRegex(M.Rejected, 'UNSUPPORTED'):
            M.require_compatible(dict(self.profile, dataRoot='/data/WhaleDeck'), None, backup_version=2)
        for versions in [[True], [], [1, 1], [0]]:
            with self.assertRaises(M.Rejected):
                M.contract(json.dumps({**self.versions, 'fileBackupLayoutVersions': versions}).encode())

    def test_malformed_duplicate_boolean_unknown_fields_and_size_limits_reject(self):
        values = ['{"schemaVersion":1,"schemaVersion":1}', 'x' * 4097,
                  {'schemaVersion': True, 'managedDataLayoutVersions': [1]},
                  {'schemaVersion': 1, 'managedDataLayoutVersions': [True]},
                  {'schemaVersion': 1, 'managedDataLayoutVersions': [1, 1]},
                  {'schemaVersion': 1, 'managedDataLayoutVersions': []},
                  {'schemaVersion': 1, 'managedDataLayoutVersions': [0]},
                  {'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'extra': 1}]
        for value in values:
            with self.subTest(value=str(value)[:60]):
                target = self.commit(value)
                with self.assertRaises(M.Rejected): M.source_contract(self.repo, target)

    def test_symlink_contract_or_repository_alias_cannot_supply_a_declaration(self):
        self.path.unlink(); self.path.symlink_to('/unapproved/location')
        self.git('add', M.SOURCE_CONTRACT); self.git('-c', 'user.name=QA', '-c', 'user.email=qa@example.invalid', 'commit', '-qm', 'alias')
        with self.assertRaises(M.Rejected): M.source_contract(self.repo, self.git('rev-parse', 'HEAD').strip())
        alias = self.folder / 'alias'; alias.symlink_to(self.repo, target_is_directory=True)
        with self.assertRaises(M.Rejected): M.source_contract(alias, self.current)

    def test_release_contract_is_bound_to_revision_and_never_executes_payload(self):
        release = self.folder / 'release'; (release / 'capabilities').mkdir(parents=True)
        path = release / M.RELEASE_CONTRACT
        value = {**self.versions, 'sourceRevision': self.current}
        path.write_text(json.dumps(value)); path.chmod(0o600)
        before = (path.stat().st_ino, path.stat().st_mtime_ns, path.read_bytes())
        self.assertEqual(value, M.release_contract(release, self.current))
        self.assertEqual(before, (path.stat().st_ino, path.stat().st_mtime_ns, path.read_bytes()))
        with self.assertRaises(M.Rejected): M.release_contract(release, self.legacy)
        path.unlink(); os.mkfifo(path, 0o600)
        with self.assertRaises(M.Rejected): M.release_contract(release, self.current)

    def test_emitter_uses_selected_revision_and_does_not_create_bytecode_or_read_host_profile(self):
        result = subprocess.run(['python3', '-I', str(ROOT / 'deploy/host/whaledeck-layout-compatibility.py'),
                                 'emit-release', '--repository', str(self.repo), '--revision', self.current], capture_output=True, text=True, timeout=10)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual({**self.versions, 'sourceRevision': self.current}, json.loads(result.stdout))
        self.assertEqual([], list(self.repo.rglob('__pycache__')))

    def fixture_installer(self):
        installer = self.folder / 'installer'; host = installer / 'deploy/host'; host.mkdir(parents=True)
        for name in ['whaledeck-layout-compatibility.py', 'whaledeck-managed-paths.py']:
            text = (ROOT / 'deploy/host' / name).read_text()
            if name == 'whaledeck-layout-compatibility.py':
                text = text.replace("Path('/etc/database-platform/storage-layout.json')", 'Path(' + repr(str(self.folder / 'database-policy/storage-layout.json')) + ')')
                text = text.replace("Path('/usr/local/libexec/database-platform-storage-layout.py')", 'Path(' + repr(str(self.folder / 'database-boot-helper.py')) + ')')
                text = text.replace("Path('/etc/whaledeck/file-backups.json')", 'Path(' + repr(str(self.folder / 'file-backups.json')) + ')')
                text = text.replace("Path('/etc/whaledeck/application-backups.json')", 'Path(' + repr(str(self.folder / 'application-backups.json')) + ')')
                text = text.replace("Path('/usr/local/libexec/whaledeck-application-storage.py')", 'Path(' + repr(str(self.folder / 'application-storage-helper.py')) + ')')
                text = text.replace("Path('/etc/whaledeck/runtime-image-cache.json')", 'Path(' + repr(str(self.folder / 'runtime-image-cache.json')) + ')')
                text = text.replace("Path('/etc/whaledeck/development-storage.json')", 'Path(' + repr(str(self.folder / 'development-storage.json')) + ')')
                text = text.replace("Path('/var/lib/whaledeck-development-disks/layout.json')", 'Path(' + repr(str(self.folder / 'development-layout.json')) + ')')
                text = text.replace("Path('/etc/systemd/system')", 'Path(' + repr(str(self.folder / 'systemd')) + ')')
                text = text.replace('CONFIGURATION_OWNER = 0', 'CONFIGURATION_OWNER = ' + str(os.geteuid()))
            if name == 'whaledeck-managed-paths.py':
                for constant, filename in [('CONFIGURATION', 'managed-paths.json'), ('RESOURCES', 'resources.json'),
                                           ('FILE_ROOTS', 'file-roots.json'), ('REPOSITORIES', 'repositories.json')]:
                    text = text.replace(f"{constant} = Path('/etc/whaledeck/{filename}')",
                                        constant + ' = Path(' + repr(str(self.folder / filename)) + ')')
                text = text.replace('owner=0', f'owner={os.geteuid()}')
            (host / name).write_text(text)
        return installer

    def test_release_preflight_runs_before_upgrade_ledger_or_package_service_boundaries(self):
        installer = self.fixture_installer()
        release = self.folder / 'release'; release.mkdir()
        script = self.folder / 'preflight.sh'
        text = (ROOT / 'install.sh').read_text()
        begin = text.index('  validate_release_storage\n')
        end = text.index("\nelse\n  log 'Stage 2/7:", begin)
        # Only unrelated storage/verified-staging and external write boundaries
        # are replaced. The actual installer ordering and compatibility CLI run.
        script.write_text('''set -Eeuo pipefail
source "$1"
installer_root=$2; release_directory=$3; release_source_revision=$4
release_database_revision=$4
managed_data_root=/srv/managed/data; recover_release=false; upgrade_release=true
validate_release_storage() { :; }
stage_install_release() { :; }
validate_host_requirements() { :; } # Hardware admission has its own real guard suite.
check_resource_support() { :; } # Resource profile admission has its own real boundary suite.
resolve_instance_addresses() { :; }
log() { :; }
fail() { echo "$1" >&2; exit 2; }
check_running_mounts() { :; } # Covered by ContainerMountChecks with isolated Docker output.
begin_release_upgrade() { touch "$release_directory/ledger-write"; }
install_release_packages() { touch "$release_directory/service-write"; }
''' + text[begin:end] + '\n')
        def execute():
            return subprocess.run(['bash', str(script), str(ROOT / 'deploy/install/release-install.sh'), str(installer),
                                    str(release), self.current], capture_output=True, text=True, timeout=10)
        result = execute(); self.assertNotEqual(0, result.returncode)
        self.assertFalse((release / 'ledger-write').exists()); self.assertFalse((release / 'service-write').exists())
        (release / 'capabilities').mkdir()
        (release / M.RELEASE_CONTRACT).write_text(json.dumps({**self.versions, 'sourceRevision': self.current}))
        (release / M.RELEASE_CONTRACT).chmod(0o600)
        (release / M.DATABASE_RELEASE_CONTRACT).write_text(json.dumps({'schemaVersion': 1,
            'storageLayoutVersions': [1], 'serviceMountNamespaceVersions': [1], 'databaseRevision': self.current}))
        (release / M.DATABASE_RELEASE_CONTRACT).chmod(0o600)
        result = execute(); self.assertEqual(0, result.returncode, result.stderr)
        self.assertTrue((release / 'ledger-write').exists()); self.assertTrue((release / 'service-write').exists())
        self.assertEqual([], list(installer.rglob('__pycache__')))


    def test_source_fetch_rejects_incompatible_target_before_checkout_or_index_changes(self):
        installer = self.fixture_installer()
        destination = self.folder / 'checkout'
        subprocess.run(['git', 'clone', '-q', str(self.repo), str(destination)], check=True, capture_output=True)
        subprocess.run(['git', '-C', str(destination), 'reset', '--hard', self.legacy], check=True, capture_output=True)
        self.commit({'schemaVersion': 1, 'managedDataLayoutVersions': [2]})
        text = (ROOT / 'install.sh').read_text()
        function = text[text.index('clone_or_update() {'):text.index('\ndeploy_dependencies() {')]
        script = self.folder / 'source-check.sh'
        script.write_text('''set -Eeuo pipefail
source "$1"
installer_root=$2; managed_data_root=/srv/managed/data
check_resource_support() { :; } # Resource profile admission has its own real boundary suite.
as_owner() { "$@"; }
canonical_repository() { printf '%s' "$1"; }
fail() { echo "$1" >&2; exit 2; }
log() { :; }
''' + function + '\nclone_or_update "$3" master "$4" true\n')
        args = ['bash', str(script), str(ROOT / 'deploy/install/release-install.sh'), str(installer), str(self.repo), str(destination)]
        index = destination / '.git/index'
        before = (index.read_bytes(), index.stat().st_ino, index.stat().st_mtime_ns)
        result = subprocess.run(args, capture_output=True, text=True, timeout=15)
        self.assertNotEqual(0, result.returncode)
        self.assertIn('LAYOUT_COMPATIBILITY_REJECTED', result.stderr)
        self.assertEqual(self.legacy, subprocess.check_output(['git', '-C', str(destination), 'rev-parse', 'HEAD'], text=True).strip())
        self.assertEqual(before, (index.read_bytes(), index.stat().st_ino, index.stat().st_mtime_ns))
        self.git('update-ref', 'refs/heads/master', self.current)
        result = subprocess.run(args, capture_output=True, text=True, timeout=15)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(self.current, subprocess.check_output(['git', '-C', str(destination), 'rev-parse', 'HEAD'], text=True).strip())

    def test_cli_refuses_old_file_policy_reader_and_reads_new_capability_from_immutable_commit(self):
        installer = self.fixture_installer()
        policy = self.folder / 'file-backups.json'; policy.write_text('{"schemaVersion":2}'); policy.chmod(0o600)
        command = ['python3', '-I', str(installer / 'deploy/host/whaledeck-layout-compatibility.py'), 'source',
                   '--repository', str(self.repo), '--data-root', '/data/WhaleDeck', '--revision']
        index = self.repo / '.git/index'; before = (index.read_bytes(), index.stat().st_ino, index.stat().st_mtime_ns)
        old = subprocess.run([*command, self.current], capture_output=True, text=True, timeout=10)
        self.assertEqual(2, old.returncode); self.assertEqual(before, (index.read_bytes(), index.stat().st_ino, index.stat().st_mtime_ns))
        current = self.commit({**self.versions, 'fileBackupLayoutVersions': [1, 2]})
        self.path.write_text('uncommitted malformed capability')
        passed = subprocess.run([*command, current], capture_output=True, text=True, timeout=10)
        self.assertEqual(0, passed.returncode, passed.stderr); self.assertEqual(2, json.loads(passed.stdout)['fileBackupLayoutVersion'])
        policy.write_text('{"schemaVersion":3}')
        self.assertEqual(2, subprocess.run([*command, current], capture_output=True, text=True, timeout=10).returncode)

    def test_database_registration_requires_integrated_reader_before_first_file_policy(self):
        policy = self.folder / 'file-backups.json'
        database = self.folder / 'database-policy/storage-layout.json'; database.parent.mkdir(mode=0o700)
        with patch.object(M, 'FILE_BACKUP_CONFIGURATION', policy), patch.object(M, 'DATABASE_CONFIGURATION', database), \
                patch.object(M, 'DATABASE_BOOT_HELPER', self.folder / 'missing-helper'), patch.object(M, 'CONFIGURATION_OWNER', os.geteuid()):
            self.assertEqual(1, M.file_backup_layout_version())
            database.write_text('{"schemaVersion":1}'); database.chmod(0o644)
            self.assertEqual(2, M.file_backup_layout_version())
            policy.write_text('{"schemaVersion":1}'); policy.chmod(0o600)
            self.assertEqual(2, M.file_backup_layout_version())
            policy.write_text('{"schemaVersion":3}')
            self.assertEqual(3, M.file_backup_layout_version())

    def test_application_policy_requires_explicit_immutable_source_capability(self):
        installer = self.fixture_installer()
        policy = self.folder / 'application-backups.json'; policy.write_text('{"schemaVersion":1}'); policy.chmod(0o600)
        command = ['python3', '-I', str(installer / 'deploy/host/whaledeck-layout-compatibility.py'), 'source',
                   '--repository', str(self.repo), '--data-root', '/data/WhaleDeck', '--revision']
        index = self.repo / '.git/index'; before = index.read_bytes(), index.stat().st_ino, index.stat().st_mtime_ns
        self.assertEqual(2, subprocess.run([*command, self.current], capture_output=True, timeout=10).returncode)
        self.assertEqual(before, (index.read_bytes(), index.stat().st_ino, index.stat().st_mtime_ns))
        current = self.commit({**self.versions, 'applicationBackupLayoutVersions': [1]})
        self.path.write_text('uncommitted capability cannot override pinned source')
        passed = subprocess.run([*command, current], capture_output=True, text=True, timeout=10)
        self.assertEqual(0, passed.returncode, passed.stderr)
        self.assertEqual(1, json.loads(passed.stdout)['applicationBackupLayoutVersion'])
        policy.write_text('{"schemaVersion":2}')
        self.assertEqual(2, subprocess.run([*command, current], capture_output=True, timeout=10).returncode)

    def test_application_policy_loss_and_fresh_registered_database_cannot_choose_old_reader(self):
        policy = self.folder / 'application-backups.json'; helper = self.folder / 'application-storage-helper.py'
        with patch.object(M, 'APPLICATION_BACKUP_CONFIGURATION', policy), patch.object(M, 'APPLICATION_STORAGE_HELPER', helper), \
                patch.object(M, 'CONFIGURATION_OWNER', os.geteuid()), patch.object(M, 'database_layout_version', return_value=None):
            self.assertEqual(0, M.application_backup_layout_version())
            with patch.object(M, 'database_layout_version', return_value=1): self.assertEqual(1, M.application_backup_layout_version())
            helper.write_text('fixture-presence-only')
            with self.assertRaises(M.Rejected): M.application_backup_layout_version()
            policy.write_text('{"schemaVersion":1}'); policy.chmod(0o600)
            self.assertEqual(1, M.application_backup_layout_version())

    def test_application_capability_type_and_version_bounds_do_not_expand_database_contract(self):
        for versions in [[True], [], [0], [1, 1], [33], '1']:
            with self.assertRaises(M.Rejected): M.contract(json.dumps({**self.versions, 'applicationBackupLayoutVersions': versions}).encode())
        with self.assertRaises(M.Rejected): M.require_compatible(self.profile, self.versions, application_version=1)
        M.require_compatible(self.profile, {**self.versions, 'applicationBackupLayoutVersions': [1]}, application_version=1)
        with self.assertRaises(M.Rejected):
            M.contract(json.dumps({'schemaVersion': 1, 'storageLayoutVersions': [1], 'applicationBackupLayoutVersions': [1]}).encode(), database=True)

    def test_runtime_cache_policy_requires_immutable_source_and_release_support(self):
        installer = self.fixture_installer()
        policy = self.folder / 'runtime-image-cache.json'; policy.write_text('{"schemaVersion":1}'); policy.chmod(0o600)
        command = ['python3', '-I', str(installer / 'deploy/host/whaledeck-layout-compatibility.py'), 'source',
                   '--repository', str(self.repo), '--data-root', '/data/WhaleDeck', '--revision']
        before = (self.repo / '.git/index').read_bytes()
        self.assertEqual(2, subprocess.run([*command, self.current], capture_output=True, timeout=10).returncode)
        self.assertEqual(before, (self.repo / '.git/index').read_bytes())
        current = self.commit({**self.versions, 'runtimeImageCacheLayoutVersions': [1]})
        self.path.write_text('uncommitted declaration is not authoritative')
        passed = subprocess.run([*command, current], capture_output=True, text=True, timeout=10)
        self.assertEqual(0, passed.returncode, passed.stderr)
        self.assertEqual(1, json.loads(passed.stdout)['runtimeImageCacheLayoutVersion'])
        release = self.folder / 'release'; (release / 'capabilities').mkdir(parents=True)
        path = release / M.RELEASE_CONTRACT
        for versions in [[], [1]]:
            value = {**self.versions, 'sourceRevision': current}
            if versions: value['runtimeImageCacheLayoutVersions'] = versions
            path.write_text(json.dumps(value)); path.chmod(0o600)
            declaration = M.release_contract(release, current)
            if versions: M.require_compatible(self.profile, declaration, runtime_cache_version=1)
            else:
                with self.assertRaises(M.Rejected): M.require_compatible(self.profile, declaration, runtime_cache_version=1)
        policy.write_text('{"schemaVersion":2}')
        self.assertEqual(2, subprocess.run([*command, current], capture_output=True, timeout=10).returncode)

    def test_runtime_cache_registration_cannot_select_old_reader_when_policy_is_missing(self):
        with patch.object(M, 'RUNTIME_CACHE_CONFIGURATION', self.folder / 'missing-cache-policy'), \
                patch.object(M, 'database_layout_version', return_value=None):
            self.assertEqual(0, M.runtime_cache_layout_version())
            with patch.object(M, 'database_layout_version', return_value=1): self.assertEqual(1, M.runtime_cache_layout_version())
        for versions in [[True], [], [0], [1, 1], [33], '1']:
            with self.assertRaises(M.Rejected):
                M.contract(json.dumps({**self.versions, 'runtimeImageCacheLayoutVersions': versions}).encode())
        with self.assertRaises(M.Rejected):
            M.contract(json.dumps({'schemaVersion': 1, 'storageLayoutVersions': [1], 'runtimeImageCacheLayoutVersions': [1]}).encode(), database=True)

    def test_registered_development_requires_explicit_source_and_release_support(self):
        installer = self.fixture_installer(); policy = self.folder / 'development-storage.json'
        policy.write_text('{"schemaVersion":3}'); policy.chmod(0o600)
        command = ['python3', '-I', str(installer / 'deploy/host/whaledeck-layout-compatibility.py'), 'source',
                   '--repository', str(self.repo), '--data-root', '/data/WhaleDeck', '--revision']
        self.assertEqual(2, subprocess.run([*command, self.current], capture_output=True, timeout=10).returncode)
        current = self.commit({**self.versions, 'developmentStorageLayoutVersions': [1, 2, 3]})
        self.path.write_text('uncommitted declaration is ignored')
        result = subprocess.run([*command, current], capture_output=True, text=True, timeout=10)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(3, json.loads(result.stdout)['developmentStorageLayoutVersion'])
        with self.assertRaises(M.Rejected): M.require_compatible(self.profile, self.versions, development_version=3)
        for version in (1, 2): M.require_compatible(self.profile, self.versions, development_version=version)
        release = self.folder / 'release'; (release / 'capabilities').mkdir(parents=True)
        path = release / M.RELEASE_CONTRACT
        path.write_text(json.dumps({**self.versions, 'sourceRevision': current})); path.chmod(0o600)
        with self.assertRaises(M.Rejected): M.require_compatible(self.profile, M.release_contract(release, current), development_version=3)
        for versions in [[True], [], [0], [1, 1], [33], '3']:
            with self.assertRaises(M.Rejected): M.contract(json.dumps({**self.versions, 'developmentStorageLayoutVersions': versions}).encode())

    def test_registered_provision_journal_or_database_requires_new_reader_before_configuration(self):
        policy, journal = self.folder / 'absent-storage.json', self.folder / 'development-layout.json'
        with patch.object(M, 'DEVELOPMENT_CONFIGURATION', policy), patch.object(M, 'DEVELOPMENT_LAYOUT', journal), \
                patch.object(M, 'database_layout_version', return_value=None), patch.object(M, 'CONFIGURATION_OWNER', os.geteuid()):
            self.assertEqual(0, M.development_storage_layout_version())
            with patch.object(M, 'database_layout_version', return_value=1): self.assertEqual(4, M.development_storage_layout_version())
            journal.write_text('{"schemaVersion":2}'); journal.chmod(0o600)
            self.assertEqual(4, M.development_storage_layout_version())

    def test_ready_units_require_capability4_when_older_data_schema3_remains(self):
        installer = self.fixture_installer(); ready = self.folder/'systemd'; ready.mkdir()
        (ready/'whaledeck-development-runtime-ready.service').write_text('presence-only Root gate fixture')
        policy = self.folder/'development-storage.json'; policy.write_text('{"schemaVersion":3}'); policy.chmod(0o600)
        command = ['python3','-I',str(installer/'deploy/host/whaledeck-layout-compatibility.py'),'source',
                   '--repository',str(self.repo),'--data-root','/data/WhaleDeck','--revision']
        old = self.commit({**self.versions,'developmentStorageLayoutVersions':[1,2,3]})
        before = (self.repo/'.git/index').read_bytes()
        self.assertEqual(2,subprocess.run([*command,old],capture_output=True,timeout=10).returncode)
        self.assertEqual(before,(self.repo/'.git/index').read_bytes())
        current = self.commit({**self.versions,'developmentStorageLayoutVersions':[1,2,3,4]})
        result = subprocess.run([*command,current],capture_output=True,text=True,timeout=10)
        self.assertEqual(0,result.returncode,result.stderr)
        self.assertEqual(4,json.loads(result.stdout)['developmentStorageLayoutVersion'])
        policy.unlink()
        self.assertEqual(2,subprocess.run([*command,old],capture_output=True,timeout=10).returncode)


class DatabaseLayoutCompatibilityTests(unittest.TestCase):
    git = LayoutCompatibilityTests.git
    commit = LayoutCompatibilityTests.commit
    fixture_installer = LayoutCompatibilityTests.fixture_installer
    def setUp(self):
        LayoutCompatibilityTests.setUp(self)
        self.path = self.repo / M.DATABASE_SOURCE_CONTRACT; self.path.parent.mkdir(parents=True)
        self.versions = {'schemaVersion': 1, 'storageLayoutVersions': [1], 'serviceMountNamespaceVersions': [1]}
        self.current = self.database_commit(self.versions)
        self.config = self.folder / 'database-policy/storage-layout.json'; self.config.parent.mkdir(mode=0o700)
        self.boot = self.folder / 'database-boot-helper.py'
        for constant, value in [('DATABASE_CONFIGURATION', self.config), ('DATABASE_BOOT_HELPER', self.boot), ('CONFIGURATION_OWNER', os.geteuid())]:
            mocked = patch.object(M, constant, value); mocked.start(); self.addCleanup(mocked.stop)

    def database_commit(self, value):
        self.path.write_text(json.dumps(value) if not isinstance(value, str) else value)
        self.git('add', M.DATABASE_SOURCE_CONTRACT)
        self.git('-c', 'user.name=QA', '-c', 'user.email=qa@example.invalid', 'commit', '-qm', 'database contract')
        return self.git('rev-parse', 'HEAD').strip()

    def registered(self, version=1):
        self.config.write_text(json.dumps({'schemaVersion': version, 'runtimeRoot': '/dataNvme/DockerData', 'backupRoot': '/data/DockerData'}))
        self.config.chmod(0o644)

    def test_database_legacy_only_without_registration_or_explicit_fresh_layout(self):
        self.assertIsNone(M.database_layout_version())
        M.require_database_compatible(None, None)
        for version, required in [(None, True), (1, False), (2, False)]:
            with self.assertRaisesRegex(M.Rejected, 'UNSUPPORTED'):
                M.require_database_compatible(version, None, required=required)
        M.require_database_compatible(None, self.versions, required=True)
        self.registered(); self.assertEqual(1, M.database_layout_version())
        M.require_database_compatible(M.database_layout_version(), self.versions)
        with self.assertRaisesRegex(M.Rejected, 'UNSUPPORTED'):
            M.require_database_compatible(2, self.versions)
        self.config.unlink(); self.boot.write_text('not executed')
        with self.assertRaisesRegex(M.Rejected, 'MISSING'): M.database_layout_version()

    def test_service_namespace_capability_is_separate_from_unchanged_private_data_schema(self):
        old = {'schemaVersion': 1, 'storageLayoutVersions': [1]}
        M.require_database_compatible(None, old)  # Unregistered historical install.
        for version, required in [(None, True), (1, False)]:
            for declaration in [old, {**old, 'serviceMountNamespaceVersions': [2]}]:
                with self.subTest(version=version, declaration=declaration):
                    with self.assertRaisesRegex(M.Rejected, 'SERVICE_MOUNT_NAMESPACE_UNSUPPORTED'):
                        M.require_database_compatible(version, declaration, required=required)
            M.require_database_compatible(version, self.versions, required=required)
        for versions in [True, [True], [], [1, 1], [0], [33], list(range(1, 10)), '1']:
            with self.subTest(versions=versions), self.assertRaises(M.Rejected):
                M.contract(json.dumps({**old, 'serviceMountNamespaceVersions': versions}).encode(), database=True)
        with self.assertRaises(M.Rejected):
            M.contract(b'{"schemaVersion":1,"storageLayoutVersions":[1],"serviceMountNamespaceVersions":[1],"serviceMountNamespaceVersions":[1]}', database=True)
        with self.assertRaises(M.Rejected):
            M.contract(json.dumps({'schemaVersion': 1, 'managedDataLayoutVersions': [1],
                                   'serviceMountNamespaceVersions': [1]}).encode())

    def test_database_registration_is_bounded_readonly_and_rejects_unsafe_metadata(self):
        self.registered(); before = (self.config.read_bytes(), self.config.stat().st_ino, self.config.stat().st_mtime_ns)
        self.assertEqual(1, M.database_layout_version())
        self.assertEqual(before, (self.config.read_bytes(), self.config.stat().st_ino, self.config.stat().st_mtime_ns))
        for raw in ['{"schemaVersion":true}', '{"schemaVersion":0}', '{"schemaVersion":1,"schemaVersion":2}', '[]', 'x' * 8193]:
            self.config.write_text(raw)
            with self.assertRaises((M.Rejected, ValueError)): M.database_layout_version()
        self.registered(); self.config.chmod(0o666)
        with self.assertRaises(M.Rejected): M.database_layout_version()
        self.registered(); os.link(self.config, self.folder / 'linked-config')
        with self.assertRaises(M.Rejected): M.database_layout_version()
        self.config.unlink(); self.config.symlink_to(self.folder / 'missing')
        with self.assertRaises(OSError): M.database_layout_version()

    def test_database_source_reads_immutable_blob_and_rejects_other_contract_kind(self):
        self.path.write_text('uncommitted invalid declaration')
        self.assertEqual(self.versions, M.source_contract(self.repo, self.current, database=True))
        self.assertIsNone(M.source_contract(self.repo, self.legacy, database=True))
        for raw in ['{"schemaVersion":1,"storageLayoutVersions":[true]}', '{"schemaVersion":1,"storageLayoutVersions":[1,1]}', json.dumps({'schemaVersion': 1, 'managedDataLayoutVersions': [1]})]:
            revision = self.database_commit(raw)
            with self.assertRaises(M.Rejected): M.source_contract(self.repo, revision, database=True)
        with self.assertRaises(M.Rejected): M.contract(json.dumps(self.versions).encode())

    def test_database_release_revision_binding_and_emitter_do_not_read_host_registration(self):
        release = self.folder / 'database-release'; (release / 'capabilities').mkdir(parents=True)
        value = {**self.versions, 'databaseRevision': self.current}
        descriptor = release / M.DATABASE_RELEASE_CONTRACT; descriptor.write_text(json.dumps(value)); descriptor.chmod(0o600)
        self.assertEqual(value, M.release_contract(release, self.current, database=True))
        with self.assertRaises(M.Rejected): M.release_contract(release, self.legacy, database=True)
        self.assertIsNone(M.release_contract(release, self.current))
        installer = self.fixture_installer(); self.boot.write_text('must not execute')
        command = ['python3', '-I', str(installer / 'deploy/host/whaledeck-layout-compatibility.py')]
        emitted = subprocess.run([*command, 'emit-database-release', '--repository', str(self.repo), '--revision', self.current], capture_output=True, text=True, timeout=10)
        self.assertEqual(0, emitted.returncode, emitted.stderr); self.assertEqual(value, json.loads(emitted.stdout))
        refused = subprocess.run([*command, 'database-release', '--release-root', str(release), '--revision', self.current], capture_output=True, text=True, timeout=10)
        self.assertEqual(2, refused.returncode)  # Installed boot guard plus missing registration.

    def test_database_source_fetch_refuses_before_head_index_or_private_state_changes(self):
        installer = self.fixture_installer(); self.registered()
        destination = self.folder / 'database-checkout'
        subprocess.run(['git', 'clone', '-q', str(self.repo), str(destination)], check=True, capture_output=True)
        subprocess.run(['git', '-C', str(destination), 'reset', '--hard', self.legacy], check=True, capture_output=True)
        # Same private schema as the candidate, but the old reader cannot run
        # inside strict services. Reject before checkout/index/private writes.
        incompatible = self.database_commit({'schemaVersion': 1, 'storageLayoutVersions': [1]})
        text = (ROOT / 'install.sh').read_text(); function = text[text.index('clone_or_update() {'):text.index('\ndeploy_dependencies() {')]
        script = self.folder / 'database-source-check.sh'
        script.write_text('''set -Eeuo pipefail
source "$1"
installer_root=$2
export GIT_OPTIONAL_LOCKS=0
validate_host_requirements() { :; } # This harness isolates immutable layout admission.
check_resource_support() { :; } # Resource profile admission has its own real boundary suite.
as_owner() { "$@"; }
canonical_repository() { printf '%s' "$1"; }
fail() { echo "$1" >&2; exit 2; }
log() { :; }
''' + function + '\nclone_or_update "$3" master "$4" database\n')
        argv = ['bash', str(script), str(ROOT / 'deploy/install/release-install.sh'), str(installer), str(self.repo), str(destination)]
        index = destination / '.git/index'; before = (index.read_bytes(), index.stat().st_ino, index.stat().st_mtime_ns, self.config.read_bytes())
        refused = subprocess.run(argv, capture_output=True, text=True, timeout=15)
        self.assertEqual(2, refused.returncode, refused.stderr)
        self.assertEqual(self.legacy, subprocess.check_output(['git', '-C', str(destination), 'rev-parse', 'HEAD'], text=True).strip())
        self.assertEqual(before, (index.read_bytes(), index.stat().st_ino, index.stat().st_mtime_ns, self.config.read_bytes()))
        self.git('update-ref', 'refs/heads/master', self.current, incompatible)
        passed = subprocess.run(argv, capture_output=True, text=True, timeout=15)
        self.assertEqual(0, passed.returncode, passed.stderr)
        self.assertEqual(self.current, subprocess.check_output(['git', '-C', str(destination), 'rev-parse', 'HEAD'], text=True).strip())

    def test_registered_database_release_rejects_before_ledger_and_package_service_writes(self):
        self.release_preflight('upgrade')

    def test_registered_database_recovery_rejects_old_reader_before_recovery_writes(self):
        self.release_preflight('recover')

    def release_preflight(self, mode):
        installer = self.fixture_installer(); self.registered()
        release = self.folder / 'release'; (release / 'capabilities').mkdir(parents=True)
        (release / M.RELEASE_CONTRACT).write_text(json.dumps({'schemaVersion': 1, 'managedDataLayoutVersions': [1], 'fileBackupLayoutVersions': [1, 2], 'applicationBackupLayoutVersions': [1], 'runtimeImageCacheLayoutVersions': [1], 'developmentStorageLayoutVersions': [1, 2, 3, 4], 'sourceRevision': self.current}))
        (release / M.RELEASE_CONTRACT).chmod(0o600)
        text = (ROOT / 'install.sh').read_text()
        begin = text.index('  validate_release_storage\n')
        end = text.index("\nelse\n  log 'Stage 2/7:", begin)
        script = self.folder / 'database-release-check.sh'
        script.write_text('''set -Eeuo pipefail
source "$1"
installer_root=$2; release_directory=$3; release_source_revision=$4; release_database_revision=$4
managed_data_root=/srv/managed/data; recover_release=false; upgrade_release=true
if [[ $5 == recover ]]; then recover_release=true; upgrade_release=false; fi
validate_release_storage() { :; }
stage_install_release() { :; }
validate_host_requirements() { :; } # Hardware admission has its own real guard suite.
check_resource_support() { :; } # Resource profile admission has its own real boundary suite.
resolve_instance_addresses() { :; }
log() { :; }
fail() { echo "$1" >&2; exit 2; }
check_running_mounts() { :; } # Covered by ContainerMountChecks with isolated Docker output.
begin_release_upgrade() { touch "$release_directory/ledger-write"; }
install_release_packages() { touch "$release_directory/service-write"; }
recover_previous_release() { touch "$release_directory/recovery-write"; }
''' + text[begin:end] + '\n')
        argv = ['bash', str(script), str(ROOT / 'deploy/install/release-install.sh'), str(installer), str(release), self.current, mode]
        before = (self.config.read_bytes(), self.config.stat().st_ino, self.config.stat().st_mtime_ns)
        descriptor = release / M.DATABASE_RELEASE_CONTRACT
        for value in [None, {**self.versions, 'databaseRevision': self.legacy},
                      {'schemaVersion': 1, 'storageLayoutVersions': [1], 'databaseRevision': self.current},
                      {**self.versions, 'serviceMountNamespaceVersions': [2], 'databaseRevision': self.current},
                      {'schemaVersion': 1, 'storageLayoutVersions': [2], 'databaseRevision': self.current}]:
            if value is not None: descriptor.write_text(json.dumps(value)); descriptor.chmod(0o600)
            refused = subprocess.run(argv, capture_output=True, text=True, timeout=10)
            self.assertEqual(2, refused.returncode, refused.stderr)
            self.assertFalse((release / 'ledger-write').exists()); self.assertFalse((release / 'service-write').exists())
            self.assertFalse((release / 'recovery-write').exists())
            self.assertEqual(before, (self.config.read_bytes(), self.config.stat().st_ino, self.config.stat().st_mtime_ns))
        descriptor.write_text(json.dumps({**self.versions, 'databaseRevision': self.current})); descriptor.chmod(0o600)
        passed = subprocess.run(argv, capture_output=True, text=True, timeout=10)
        self.assertEqual(0, passed.returncode, passed.stderr)
        self.assertEqual(mode == 'upgrade', (release / 'ledger-write').exists())
        self.assertEqual(mode == 'upgrade', (release / 'service-write').exists())
        self.assertEqual(mode == 'recover', (release / 'recovery-write').exists())

if __name__ == '__main__': unittest.main()
