"""Immutable Git declarations and readonly layout preflight at real boundaries."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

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
        begin = text.index('  validate_release_storage /data /dataNvme\n')
        end = text.index("\nelse\n  log 'Stage 2/7:", begin)
        # Only unrelated storage/verified-staging and external write boundaries
        # are replaced. The actual installer ordering and compatibility CLI run.
        script.write_text('''set -Eeuo pipefail
source "$1"
installer_root=$2; release_directory=$3; release_source_revision=$4
managed_data_root=/srv/managed/data; recover_release=false; upgrade_release=true
validate_release_storage() { :; }
stage_install_release() { :; }
resolve_instance_addresses() { :; }
log() { :; }
fail() { echo "$1" >&2; exit 2; }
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

if __name__ == '__main__': unittest.main()
