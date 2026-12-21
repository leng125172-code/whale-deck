"""Real private-file registration, rejected relocation and installer embedding."""
import importlib.util
import json
import os
from pathlib import Path
import pwd
import stat
import subprocess
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('repository_paths', ROOT/'deploy/host/whaledeck-repository-paths.py')
M = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(M)


class RepositoryPathTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='wd-repository-paths-')
        self.addCleanup(self.temporary.cleanup)
        self.directory = Path(self.temporary.name)
        self.configuration = self.directory/'repositories.json'
        self.registry = self.directory/'resources.json'
        self.options = dict(configuration=self.configuration, registry=self.registry, owner=os.getuid())
        self.profile = {'schemaVersion': 1, 'sourceRepository': '/srv/whaledeck/repos/whale-deck',
                        'databaseRepository': '/srv/whaledeck/repos/database-platform'}

    def test_upgrade_preserves_restrictions_on_existing_application_directory(self):
        template = json.loads((ROOT/'deploy/host/resources.json').read_text())
        apps = next(row for row in template if row['id'] == 'whaledeck.apps')
        self.assertIn('rehearse-restore', apps['allowedActions'])
        self.assertIs(template, M.preserve_app_actions(template, None))
        old = dict(apps, allowedActions=['backup', 'obsolete'])
        for invalid in ([], [old, old], [dict(old, allowedActions=[])], [dict(old, allowedActions=['obsolete'])],
                        [dict(old, protectionLevel='Protected')], [dict(old, allowedActions='backup')]):
            with self.assertRaises(M.Rejected):
                M.preserve_app_actions(template, invalid)
        M.preserve_app_actions(template, [old])
        self.assertEqual(apps['allowedActions'], ['backup'])
        M.preserve_app_actions(template, [apps])
        self.assertEqual(apps['allowedActions'], ['backup'])

    def publish(self, profile=None):
        return M.install(profile or self.profile, service_gid=os.getgid(), **self.options)

    def test_fresh_custom_registration_is_atomic_public_private_group_readable_and_idempotent(self):
        self.assertTrue(self.publish())
        info = self.configuration.stat()
        self.assertEqual(0o640, stat.S_IMODE(info.st_mode))
        self.assertEqual((os.getuid(), os.getgid(), 1), (info.st_uid, info.st_gid, info.st_nlink))
        self.assertEqual(self.profile, M.load(self.configuration, registry=self.registry, owner=os.getuid()))
        self.assertFalse(self.publish())
        self.assertEqual(info.st_ino, self.configuration.stat().st_ino)
        self.assertEqual(['repositories.json'], [p.name for p in self.directory.iterdir()])

    def test_missing_configuration_uses_legacy_locations_without_creating_anything(self):
        self.assertEqual(M.legacy(), M.load(self.configuration, registry=self.registry, owner=os.getuid()))
        self.assertEqual([], list(self.directory.iterdir()))

    def test_installed_registration_rejects_relocation_and_keeps_original_bytes(self):
        self.publish()
        original = self.configuration.read_bytes()
        changed = dict(self.profile, sourceRepository='/opt/repos/whale-deck', databaseRepository='/opt/repos/database-platform')
        with self.assertRaises(M.Rejected):
            self.publish(changed)
        self.assertEqual(original, self.configuration.read_bytes())

    def test_existing_legacy_resource_registry_prevents_retargeting_before_publication(self):
        self.registry.write_text(json.dumps([{'id': 'database-platform.repository', 'type': 'GitRepository',
                                             'path': M.legacy()['databaseRepository']}]))
        self.registry.chmod(0o640)
        with self.assertRaises(M.Rejected):
            self.publish()
        self.assertFalse(self.configuration.exists())
        self.assertTrue(self.publish(M.legacy()))

    def test_matching_registered_custom_repository_can_be_adopted_without_changing_it(self):
        self.registry.write_text(json.dumps([{'id': 'database-platform.repository', 'type': 'GitRepository',
                                             'path': self.profile['databaseRepository']}]))
        self.registry.chmod(0o640)
        before = self.registry.read_bytes()
        self.assertTrue(self.publish())
        self.assertEqual(before, self.registry.read_bytes())

    def test_all_invalid_paths_and_schema_are_rejected_without_a_file(self):
        for value in ['relative/whale-deck', '/srv/../whale-deck', '/srv//whale-deck', '/srv/./whale-deck',
                      '/srv/other', '/srv/$HOME/whale-deck', '/srv/a b/whale-deck', '/srv/%n/whale-deck', '/srv/whale-deck/']:
            with self.subTest(value=value), self.assertRaises(M.Rejected):
                self.publish(dict(self.profile, sourceRepository=value))
        for extra in [dict(self.profile, schemaVersion=True), dict(self.profile, extra=1),
                      dict(self.profile, databaseRepository='/other/database-platform')]:
            with self.assertRaises(M.Rejected):
                self.publish(extra)
        self.assertFalse(self.configuration.exists())

    def test_unapproved_owner_directory_mode_and_fifo_are_rejected_without_following(self):
        self.publish()
        with self.assertRaises(M.Rejected):
            M.load(self.configuration, registry=self.registry, owner=os.getuid()+1)
        self.directory.chmod(0o777)
        try:
            with self.assertRaises(M.Rejected):
                M.load(self.configuration, registry=self.registry, owner=os.getuid())
        finally:
            self.directory.chmod(0o700)
        self.configuration.unlink()
        os.mkfifo(self.configuration, 0o600)
        with self.assertRaises(M.Rejected):
            M.load(self.configuration, registry=self.registry, owner=os.getuid())

    def test_symlink_hardlink_oversize_and_unsafe_mode_are_rejected(self):
        self.publish()
        target = self.directory/'other.json'
        self.configuration.rename(target)
        self.configuration.symlink_to(target)
        with self.assertRaises(OSError):
            M.load(self.configuration, registry=self.registry, owner=os.getuid())
        self.configuration.unlink()
        os.link(target, self.configuration)
        with self.assertRaises(M.Rejected):
            M.load(self.configuration, registry=self.registry, owner=os.getuid())
        target.unlink()
        self.configuration.chmod(0o666)
        with self.assertRaises(M.Rejected):
            M.load(self.configuration, registry=self.registry, owner=os.getuid())
        self.configuration.chmod(0o600)
        self.configuration.write_bytes(b' '*16385)
        with self.assertRaises(M.Rejected):
            M.load(self.configuration, registry=self.registry, owner=os.getuid())

    def test_duplicate_metadata_fields_fail_closed(self):
        self.configuration.write_text('{"schemaVersion":1,"schemaVersion":1}')
        self.configuration.chmod(0o600)
        with self.assertRaises(M.Rejected):
            M.load(self.configuration, registry=self.registry, owner=os.getuid())

    def test_flush_failure_does_not_publish_or_leave_temporary_metadata(self):
        with patch.object(M.os, 'fsync', side_effect=OSError('fixture-full')):
            with self.assertRaises(OSError):
                self.publish()
        self.assertEqual([], list(self.directory.iterdir()))

    def test_registration_race_cannot_accept_a_different_winner(self):
        changed = dict(self.profile, sourceRepository='/opt/repos/whale-deck', databaseRepository='/opt/repos/database-platform')
        original = M.read_owned
        reads = 0
        def competing_read(path, **kw):
            nonlocal reads
            if path == self.configuration:
                reads += 1
                if reads == 2:
                    self.configuration.write_text(json.dumps(changed))
                    self.configuration.chmod(0o640)
            return original(path, **kw)
        with patch.object(M, 'read_owned', side_effect=competing_read), self.assertRaises(M.Rejected):
            self.publish()
        self.assertEqual(changed, M.load(self.configuration, registry=self.registry, owner=os.getuid()))

    def test_registry_render_changes_only_the_approved_path(self):
        template = json.loads((ROOT/'deploy/host/resources.json').read_text())
        unchanged = json.loads(json.dumps(template))
        result = M.resource_entries(self.profile, template)
        self.assertEqual(unchanged, template)
        target = next(i for i in unchanged if i['id']=='database-platform.repository')
        target['path'] = self.profile['databaseRepository']
        self.assertEqual(unchanged, result)

    def test_lost_custom_metadata_does_not_fall_back_to_a_different_legacy_repository(self):
        self.publish()
        self.registry.write_text(json.dumps([{'id': 'database-platform.repository', 'type': 'GitRepository',
                                             'path': self.profile['databaseRepository']}]))
        self.registry.chmod(0o640)
        self.configuration.unlink()
        with self.assertRaises(M.Rejected):
            M.load(self.configuration, registry=self.registry, owner=os.getuid())
        # The same explicit installer registration can repair the missing file,
        # retaining the path already pinned in the resource registry.
        self.assertTrue(self.publish())

    def test_repository_alias_is_rejected_before_any_registration(self):
        actual = self.directory / 'actual'
        actual.mkdir()
        alias = self.directory / 'alias'
        alias.symlink_to(actual, target_is_directory=True)
        profile = dict(self.profile, sourceRepository=str(alias/'whale-deck'), databaseRepository=str(alias/'database-platform'))
        with self.assertRaises(M.Rejected):
            self.publish(profile)
        self.assertFalse(self.configuration.exists())

    def test_unrelated_privileged_action_does_not_require_repository_configuration(self):
        text = (ROOT/'deploy/host/whaledeck-privileged').read_text()
        guard = '[[ $EUID -eq 0 ]]'
        self.assertIn(guard, text)
        text = text.replace(guard, f'[[ $EUID -eq {os.geteuid()} ]]', 1)
        script = self.directory/'privileged-fixture'
        script.write_text(text)
        result = subprocess.run(['bash', str(script), 'unsupported-test-action'], capture_output=True, text=True, timeout=5)
        self.assertEqual(2, result.returncode)
        self.assertIn('Unsupported privileged action.', result.stderr)
        self.assertNotIn('repository-paths.py', result.stderr)

    def test_host_preflight_uses_live_private_configuration_for_recovery_and_fresh_custom_root(self):
        published = self.directory/'published'
        for directory, application in [('agent', 'WhaleDeck.Agent'), ('maintenance', 'WhaleDeck.MaintenanceHost')]:
            output = published/directory
            output.mkdir(parents=True)
            (output/(application+'.runtimeconfig.json')).write_text(json.dumps({'runtimeOptions': {'includedFrameworks': [
                {'name': name, 'version': '10.0.13'} for name in ['Microsoft.NETCore.App', 'Microsoft.AspNetCore.App']]}}))
            (output/'System.Security.Cryptography.Pkcs.dll').write_bytes(b'MZ10.0.13+'+b'a'*40)
        prefix = (ROOT/'deploy/host/install.sh').read_text().split('# The full host installation shares the maintenance lock.', 1)[0]
        self.assertNotIn('groupadd', prefix)
        prefix = prefix.replace('[[ $EUID -eq 0 ]]', f'[[ $EUID -eq {os.geteuid()} ]]')
        prefix = prefix.replace('/etc/whaledeck/repositories.json', str(self.configuration))
        prefix += 'printf \'%s\\n\' "$runtime_environment" "$WHALEDECK_INSTANCE_ADDRESS_PROFILE"\n'
        live = self.directory/'live/whale-deck'
        live.mkdir(parents=True)
        private = "WHALEDECK_OIDC_INTERNAL_AUTHORITY='http://10.32.4.7:8081/application/o/whaledeck-internal/'\nWHALEDECK_OIDC_EXTERNAL_AUTHORITY='http://10.32.4.8:8081/application/o/whaledeck-external/'\nIGNORED=$(touch "+str(self.directory/'must-not-execute')+")\n"
        (live/'.env').write_text(private)
        (live/'.env').chmod(0o600)
        for registered in [False, True]:
            with self.subTest(registered=registered):
                checkout = self.directory/('recovery/rollback-src' if registered else 'fresh/whale-deck')
                host = checkout/'deploy/host'
                host.mkdir(parents=True)
                (checkout/'deploy/install').mkdir()
                for name in ['validate-runtime.py', 'whaledeck-repository-paths.py', 'whaledeck-managed-paths.py']:
                    text = (ROOT/'deploy/host'/name).read_text()
                    if name=='whaledeck-repository-paths.py':
                        text = text.replace("CONFIGURATION = Path('/etc/whaledeck/repositories.json')", 'CONFIGURATION = Path('+repr(str(self.configuration))+')')
                        text = text.replace("REGISTRY = Path('/etc/whaledeck/resources.json')", 'REGISTRY = Path('+repr(str(self.registry))+')').replace('owner=0', f'owner={os.geteuid()}')
                    if name=='whaledeck-managed-paths.py':
                        for constant, filename in [('CONFIGURATION', 'managed-paths.json'), ('RESOURCES', 'managed-resources.json'),
                                                   ('FILE_ROOTS', 'file-roots.json'), ('REPOSITORIES', 'repositories.json')]:
                            text = text.replace(f"{constant} = Path('/etc/whaledeck/{filename if constant != 'RESOURCES' else 'resources.json'}')",
                                                constant + ' = Path(' + repr(str(self.directory / filename)) + ')')
                        text = text.replace('owner=0', f'owner={os.geteuid()}')
                    (host/name).write_text(text)
                (checkout/'deploy/install/instance-addresses.py').write_bytes((ROOT/'deploy/install/instance-addresses.py').read_bytes())
                if registered:
                    self.configuration.write_text(json.dumps(dict(self.profile, sourceRepository=str(live), databaseRepository=str(live.parent/'database-platform'))))
                    self.configuration.chmod(0o640)
                else:
                    (checkout/'.env').write_text(private)
                    (checkout/'.env').chmod(0o600)
                script = host/'preflight.sh'
                script.write_text(prefix)
                result = subprocess.run(['bash', str(script), str(published)], capture_output=True, text=True, timeout=10,
                                        env={'PATH': os.environ['PATH']})
                self.assertEqual(0, result.returncode, result.stderr)
                lines = result.stdout.splitlines()
                self.assertEqual(str((live if registered else checkout)/'.env'), lines[-2])
                self.assertEqual('http://10.32.4.7:8080', json.loads(lines[-1])['internalPanelOrigin'])
                self.assertFalse(self.directory.joinpath('must-not-execute').exists())

    def test_installer_default_follows_registration_while_explicit_root_still_needs_validation(self):
        self.publish()
        host = self.directory/'deploy/host'
        host.mkdir(parents=True)
        text = (ROOT/'deploy/host/whaledeck-repository-paths.py').read_text()
        text = text.replace("CONFIGURATION = Path('/etc/whaledeck/repositories.json')", 'CONFIGURATION = Path('+repr(str(self.configuration))+')')
        text = text.replace("REGISTRY = Path('/etc/whaledeck/resources.json')", 'REGISTRY = Path('+repr(str(self.registry))+')').replace('owner=0', f'owner={os.geteuid()}')
        (host/'whaledeck-repository-paths.py').write_text(text)
        source = (ROOT/'install.sh').read_text()
        body = 'select_registered_repository_root() {'+source.split('select_registered_repository_root() {', 1)[1].split('\n}\n', 1)[0]+'\n}\n'
        for explicit, expected in [('false', '/srv/whaledeck/repos'), ('true', '/explicit/repos')]:
            script = self.directory/('select-'+explicit+'.sh')
            script.write_text('\n'.join([
                'set -euo pipefail', body, 'fail() { exit 9; }',
                'installer_root='+str(self.directory),
                'install_root=/explicit/repos', 'install_root_explicit='+explicit,
                'select_registered_repository_root', 'printf \'%s\\n\' "$install_root"', '',
            ]))
            result = subprocess.run(['bash', str(script)], capture_output=True, text=True, timeout=5)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(expected, result.stdout.strip())
        with self.assertRaises(M.Rejected):
            M.resolve('/explicit/repos/whale-deck', '/explicit/repos/database-platform', **self.options)

    def test_git_identity_uses_the_actual_registered_directory_owner_and_ignores_environment(self):
        parent = self.directory/'git'
        parent.mkdir()
        profile = dict(self.profile, sourceRepository=str(parent/'whale-deck'), databaseRepository=str(parent/'database-platform'))
        for key in ['sourceRepository', 'databaseRepository']:
            Path(profile[key]).mkdir(mode=0o700)
        account = pwd.getpwuid(os.getuid())
        with patch.dict(os.environ, {'WHALEDECK_GIT_USER': 'unapproved', 'WHALEDECK_GIT_HOME': '/unapproved'}):
            for selector in ['source', 'database']:
                self.assertEqual({'WHALEDECK_GIT_USER': account.pw_name, 'WHALEDECK_GIT_HOME': account.pw_dir,
                                  'WHALEDECK_GIT_UID': str(account.pw_uid), 'WHALEDECK_GIT_GID': str(account.pw_gid)},
                                 M.git_environment(profile, selector))
        with self.assertRaises(M.Rejected):
            M.git_environment(profile, '../unapproved')

    def test_git_identity_rejects_unknown_account_and_directory_change(self):
        parent = self.directory/'git'
        parent.mkdir()
        profile = dict(self.profile, sourceRepository=str(parent/'whale-deck'), databaseRepository=str(parent/'database-platform'))
        Path(profile['databaseRepository']).mkdir()
        with patch.object(M.pwd, 'getpwuid', side_effect=KeyError('synthetic-unknown')):
            with self.assertRaises(KeyError):
                M.git_environment(profile, 'database')
        account = pwd.getpwuid(os.getuid())
        def replace_directory(uid):
            path = Path(profile['databaseRepository'])
            path.rename(path.with_name('old-database'))
            path.mkdir()
            return account
        with patch.object(M.pwd, 'getpwuid', side_effect=replace_directory):
            with self.assertRaises(M.Rejected):
                M.git_environment(profile, 'database')

    def test_git_identity_rejects_unsafe_account_values(self):
        parent = self.directory/'git'
        parent.mkdir()
        profile = dict(self.profile, sourceRepository=str(parent/'whale-deck'), databaseRepository=str(parent/'database-platform'))
        Path(profile['databaseRepository']).mkdir()
        from types import SimpleNamespace
        for name, home, uid in [('bad\tname', '/home/test', os.getuid()), ('safe', '/home/test\nother', os.getuid()),
                                ('safe', 'relative-home', os.getuid()), ('safe', '/home/test', os.getuid()+1)]:
            account = SimpleNamespace(pw_name=name, pw_dir=home, pw_uid=uid, pw_gid=os.getgid())
            with self.subTest(name=name, home=home), patch.object(M.pwd, 'getpwuid', return_value=account):
                with self.assertRaises(M.Rejected):
                    M.git_environment(profile, 'database')

    def test_runtime_cli_cannot_use_path_arguments_to_override_registration(self):
        result = subprocess.run(['python3', '-I', str(ROOT/'deploy/host/whaledeck-repository-paths.py'), 'environment',
                                 '--source', self.profile['sourceRepository'], '--database', self.profile['databaseRepository']],
                                capture_output=True, text=True, timeout=5)
        self.assertEqual(2, result.returncode)
        self.assertEqual('', result.stdout)
        self.assertNotIn('/srv/', result.stderr)


if __name__ == '__main__':
    unittest.main()
