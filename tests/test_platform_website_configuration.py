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
    def test_actual_environment_replay_rejects_aliases_before_changing_any_target_permission(self):
        text=(ROOT/'install.sh').read_text();start=text.index('write_runtime_environment() {');function=text[start:text.index('\n}\n',start)+3]
        script='\n'.join(['set -Eeuo pipefail',function,'log() { :; }','fail() { printf "%s\\n" "$*" >&2; exit 2; }','install_owner=$(id -un)','write_runtime_environment "$1" "$2"'])
        with tempfile.TemporaryDirectory(prefix='wd-site-settings-alias-') as directory:
            root=Path(directory);target=root/'outside';target.write_bytes(b'owned-fixture-retained\n');target.chmod(0o640)
            for kind in ('symlink','hardlink','fifo'):
                with self.subTest(kind=kind):
                    source=root/kind;source.mkdir();setting=source/'.env'
                    if kind=='symlink':setting.symlink_to(target)
                    elif kind=='hardlink':os.link(target,setting)
                    else:os.mkfifo(setting)
                    result=subprocess.run(['bash','-c',script,'settings-alias-test',str(source),str(root/'unused-database')],env=self.clean_environment(),capture_output=True,text=True,timeout=10)
                    self.assertEqual(2,result.returncode,result.stderr)
                    self.assertEqual(0o640,target.stat().st_mode&0o777);self.assertEqual(b'owned-fixture-retained\n',target.read_bytes())
                    setting.unlink()

    def test_actual_website_install_preflight_requires_explicit_flag_and_uses_the_verified_release_reference(self):
        text=(ROOT/'install.sh').read_text();start=text.index('prepare_website_runtime_installation() {');function=text[start:text.index('\n}\n',start)+3]
        script='\n'.join(['set -Eeuo pipefail',function,
            'fail() { printf "%s\\n" "$*" >&2; exit 2; }',
            'python3() { printf "PREFLIGHT %s\\n" "$*"; }',
            'docker() { printf "DOCKER %s\\n" "$*"; }',
            'source_dir=$1;release_mode=$2;WHALEDECK_WEBSITES_ENABLED=$3;WHALEDECK_SITE_ALLOCATION_JSON=$4',
            'release_site_images=(); if [[ -n $5 ]]; then release_site_images=("SITE_RUNTIME_IMAGE=$5"); fi',
            'prepare_website_runtime_installation', 'printf "REFERENCE=%s\\n" "${WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE:-}"'])
        environment=self.clean_environment()
        reference='whaledeck-release/site_runtime_image:'+'a'*64
        for mode,flag,allocation,image,success in [('true','false','[]',reference,False),('true','true','[]','',False),
                ('true','true','[]',reference,True),('false','true','[]','',True),('true','false','','',True)]:
            with self.subTest(mode=mode,flag=flag,allocation=allocation,image=image):
                result=subprocess.run(['bash','-c',script,'website-preflight-test',str(ROOT),mode,flag,allocation,image],env=environment,capture_output=True,text=True,timeout=10)
                self.assertEqual(0 if success else 2,result.returncode,result.stderr)
                if success and allocation:
                    self.assertIn('PREFLIGHT -B -I ',result.stdout);self.assertIn(' preflight --image-reference ',result.stdout)
                    self.assertIn(reference if mode=='true' else 'nginx:1.29-alpine@sha256:',result.stdout)
                if success and not allocation:self.assertNotIn('PREFLIGHT ',result.stdout)

    def test_source_website_image_is_obtained_only_when_missing_and_never_pulled_from_a_release(self):
        text=(ROOT/'install.sh').read_text();start=text.index('prepare_website_runtime_installation() {');function=text[start:text.index('\n}\n',start)+3]
        script='\n'.join(['set -Eeuo pipefail',function,
            'fail() { printf "%s\\n" "$*" >&2; exit 2; }',
            'python3() { printf "PREFLIGHT %s\\n" "$*"; }',
            'uname() { printf "%s\\n" "$qa_arch"; }',
            'docker() { if [[ $1 == image ]]; then return "$qa_inspect"; fi; printf "PULL %s\\n" "$*"; return "$qa_pull"; }',
            'source_dir=$1;release_mode=$2;qa_inspect=$3;qa_pull=$4;qa_arch=$5',
            'WHALEDECK_WEBSITES_ENABLED=true;WHALEDECK_SITE_ALLOCATION_JSON="[]"',
            'release_site_images=("SITE_RUNTIME_IMAGE=whaledeck-release/site_runtime_image:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")',
            'prepare_website_runtime_installation'])
        for mode,inspect,pull,arch,success,expected_pull in [
                ('false','0','0','x86_64',True,False),('false','1','0','x86_64',True,True),
                ('false','1','0','aarch64',True,True),('false','1','1','x86_64',False,True),
                ('false','1','0','unsupported',False,False),('true','1','1','x86_64',True,False)]:
            with self.subTest(mode=mode,inspect=inspect,pull=pull,arch=arch):
                result=subprocess.run(['bash','-c',script,'website-image-test',str(ROOT),mode,inspect,pull,arch],env=self.clean_environment(),capture_output=True,text=True,timeout=10)
                self.assertEqual(0 if success else 2,result.returncode,result.stderr)
                self.assertEqual(expected_pull,'PULL pull --platform ' in result.stdout)
                self.assertEqual(success,'PREFLIGHT ' in result.stdout)
                if expected_pull:self.assertIn('linux/'+('arm64' if arch=='aarch64' else 'amd64')+' nginx:1.29-alpine@sha256:',result.stdout)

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
