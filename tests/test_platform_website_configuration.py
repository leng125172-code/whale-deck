"""Render actual Compose and exercise fresh/replayed private environment writes, without installation."""
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class WebsiteConfigurationTests(unittest.TestCase):
    def clean_environment(self):
        return {key: value for key, value in os.environ.items() if not key.startswith('WHALEDECK_')}

    def test_actual_compose_shares_a_disabled_by_default_flag_without_widening_runtime_access(self):
        text = (ROOT / 'compose.yml').read_text()
        environment = self.clean_environment()
        environment.update({key: 'fixture' for key in re.findall(r'\$\{([A-Z][A-Z0-9_]*):\?', text)})
        environment['WHALEDECK_AGENT_GID'] = '12345'
        for value in (None, 'true', 'false'):
            with self.subTest(value=value):
                selected = environment if value is None else environment | {'WHALEDECK_WEBSITES_ENABLED': value}
                process = subprocess.run(['docker', 'compose', '--env-file', '/dev/null', '-f', str(ROOT / 'compose.yml'),
                    'config', '--no-env-resolution', '--format', 'json'], env=selected,
                    capture_output=True, text=True, timeout=20)
                self.assertEqual(0, process.returncode, process.stderr)
                services = json.loads(process.stdout)['services']
                for name in ('api', 'worker'):
                    service = services[name]
                    self.assertEqual(value or 'false', service['environment']['Websites__Enabled'])
                    self.assertFalse(service.get('ports'))
                    self.assertNotEqual('host', service.get('network_mode'))
                    for mount in service.get('volumes', []):
                        self.assertNotEqual('/var/run/docker.sock', mount['target'])
                        self.assertNotEqual('/var/run/docker.sock', mount.get('source'))

    def test_actual_environment_writer_persists_explicit_choice_and_keeps_replay_bytes(self):
        source = (ROOT / 'install.sh').read_text()
        def function(name):
            start = source.index(name + '() {')
            return source[start:source.index('\n}\n', start) + 3]
        script = '\n'.join(['set -Eeuo pipefail', *(function(name) for name in
            ['read_env_value', 'write_secret_setting', 'write_runtime_environment']),
            'log() { :; }', 'fail() { printf "%s\\n" "$*" >&2; exit 2; }',
            "getent() { printf 'whaledeck:x:12345:\\n'; }", 'install_owner=$(id -un)',
            'write_runtime_environment "$1" "$2"'])
        environment = self.clean_environment()
        keys = ['OIDC_INTERNAL_AUTHORITY', 'OIDC_INTERNAL_CLIENT_ID', 'OIDC_INTERNAL_CLIENT_SECRET',
            'OIDC_EXTERNAL_AUTHORITY', 'OIDC_EXTERNAL_CLIENT_ID', 'OIDC_EXTERNAL_CLIENT_SECRET',
            'AUTHENTIK_API_TOKEN', 'AUTHENTIK_ADMIN_GROUP_ID', 'PANEL_INTERNAL_ORIGIN', 'PANEL_EXTERNAL_ORIGIN',
            'ALLOWED_HOSTS', 'AUTHENTIK_URL', 'GITLAB_URL']
        environment.update({'WHALEDECK_' + name: 'fixture' for name in keys})
        with tempfile.TemporaryDirectory(prefix='wd-website-settings-') as directory:
            root = Path(directory); database = root / 'database'; database.mkdir()
            (database / '.env').write_text('WHALEDECK_POSTGRES_PASSWORD=synthetic-db\nWHALEDECK_VALKEY_PASSWORD=synthetic-cache\n')
            for index, value in enumerate((None, 'true', 'false', 'unexpected')):
                with self.subTest(value=value):
                    checkout = root / f'source-{index}'; checkout.mkdir()
                    selected = environment if value is None else environment | {'WHALEDECK_WEBSITES_ENABLED': value}
                    process = subprocess.run(['bash', '-c', script, 'website-settings-test', str(checkout), str(database)],
                        env=selected, capture_output=True, text=True, timeout=10)
                    self.assertEqual(2 if value == 'unexpected' else 0, process.returncode, process.stderr)
                    target = checkout / '.env'
                    if value == 'unexpected':
                        self.assertFalse(target.exists()); continue
                    original = target.read_bytes()
                    self.assertIn(('WHALEDECK_WEBSITES_ENABLED=' + (value or 'false') + '\n').encode(), original)
                    self.assertEqual(0o600, target.stat().st_mode & 0o777)
                    replay = subprocess.run(['bash', '-c', script, 'website-settings-replay', str(checkout), str(database)],
                        env=environment | {'WHALEDECK_WEBSITES_ENABLED': 'false'}, capture_output=True, text=True, timeout=10)
                    self.assertEqual(0, replay.returncode, replay.stderr)
                    self.assertEqual(original, target.read_bytes())


if __name__ == '__main__':
    unittest.main()
