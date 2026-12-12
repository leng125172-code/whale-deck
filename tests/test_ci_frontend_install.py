"""Offline process tests; no dependency downloads or registry access."""
import os
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
import sys
import importlib.util
import shlex
from unittest.mock import patch

SCRIPT = Path(__file__).resolve().parents[1] / 'deploy/ci/install-frontend-dependencies.sh'


class FrontendWorkflowTests(unittest.TestCase):
    def test_setup_does_not_resolve_an_unpinned_root_package_manager(self):
        root = SCRIPT.parents[2]
        workflow = (root/'.github/workflows/ci.yml').read_text(encoding='utf-8')
        frontend = workflow.split('  frontend_checks:\n', 1)[1].split('  frontend:\n', 1)[0]
        self.assertNotIn('cache: pnpm', frontend)
        self.assertIn('package-manager-cache: false', frontend)
        self.assertLess(frontend.index('uses: actions/setup-node@v5'), frontend.index('run: corepack enable'))
        self.assertIn('working-directory: web', frontend)
        self.assertIn('run: bash ../deploy/ci/install-frontend-dependencies.sh', frontend)
        self.assertEqual('pnpm@12.10.1', json.loads((root/'web/package.json').read_text(encoding='utf-8'))['packageManager'])


@unittest.skipUnless(os.name == 'posix', 'Linux CI shell process test')
class FrontendDependencyInstallTests(unittest.TestCase):
    def execute(self, mode):
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            corepack = folder / 'corepack'
            corepack.write_text('''#!/bin/sh
test "$*" = "pnpm install --frozen-lockfile" || exit 99
count=0
if test -f "$QA_STATE"; then count=$(cat "$QA_STATE"); fi
count=$((count+1))
printf '%s' "$count" > "$QA_STATE"
case "$QA_MODE" in
  success) exit 0 ;;
  timeout-then-success) if test "$count" -ge 2; then exit 0; fi ;;
  permanent) printf '%s\\n' 'ERR_PNPM_OUTDATED_LOCKFILE'; exit 17 ;;
  audit) printf '%s\\n' 'Security audit failed'; exit 18 ;;
esac
printf '%s\\n' 'Could not download the pnpm 12.10.1 binary: Could not reach https://registry.npmjs.org/@pnpm/exe.linux-x64/12.10.1: timed out after 30s'
exit 23
''', encoding='utf-8'); corepack.chmod(0o700)
            sleeper = folder / 'sleep'
            sleeper.write_text('#!/bin/sh\nprintf "%s\\n" "$*" >> "$QA_SLEEPS"\n', encoding='utf-8'); sleeper.chmod(0o700)
            result = subprocess.run(['bash', str(SCRIPT)], cwd=folder,
                env={**os.environ, 'PATH': str(folder)+os.pathsep+os.environ['PATH'],
                    'QA_MODE': mode, 'QA_STATE': str(folder/'count'), 'QA_SLEEPS': str(folder/'sleeps')},
                capture_output=True, text=True, timeout=10)
            count = int((folder/'count').read_text())
            sleeps = (folder/'sleeps').read_text().splitlines() if (folder/'sleeps').exists() else []
            return result, count, sleeps

    def test_success_runs_once_without_delay(self):
        result, count, sleeps = self.execute('success')
        self.assertEqual((0, 1, []), (result.returncode, count, sleeps))

    def test_observed_download_timeout_retries_but_success_stops(self):
        result, count, sleeps = self.execute('timeout-then-success')
        self.assertEqual((0, 2, ['5']), (result.returncode, count, sleeps))

    def test_download_timeout_has_three_attempts_and_preserves_failure_status(self):
        result, count, sleeps = self.execute('timeout')
        self.assertEqual((23, 3, ['5', '10']), (result.returncode, count, sleeps))

    def test_lockfile_and_audit_failures_are_not_retried_or_weakened(self):
        for mode, status in (('permanent', 17), ('audit', 18)):
            with self.subTest(mode=mode):
                result, count, sleeps = self.execute(mode)
                self.assertEqual((status, 1, []), (result.returncode, count, sleeps))


class BrowserAptPreparationTests(unittest.TestCase):
    script = SCRIPT.with_name('prepare-browser-apt.sh')

    def execute(self, mode='success', *, hosted=True):
        with tempfile.TemporaryDirectory() as temporary:
            folder=Path(temporary); state=folder/'calls'; keyring=folder/'keyring'; keyring.touch()
            text=self.script.read_text().replace('source /etc/os-release','ID=ubuntu\nVERSION_ID=26.04')
            text=text.replace('[[ -r /usr/share/keyrings/ubuntu-archive-keyring.gpg ]]','[[ -r '+str(keyring)+' ]]')
            retained='Types: deb\nURIs: https://archive.ubuntu.com/ubuntu\nSuites: resolute\nComponents: main universe\nArchitectures: amd64v3\nSigned-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg\n'
            collector='python3 -B -I "$script_root/prepare-browser-apt.py" > "$retained_sources"'
            self.assertIn(collector,text)
            text=text.replace(collector,'printf %s '+shlex.quote(retained)+' > "$retained_sources"')
            script=folder/'prepare.sh';script.write_text(text)
            sudo=folder/'sudo';sudo.write_text('#!'+sys.executable+'''\nimport json,os,sys
from pathlib import Path
args=sys.argv[1:];value=dict(args=args)
if args[:2]==['-n','install'] and '--' in args:value['contents']=Path(args[args.index('--')+1]).read_text()
with Path(os.environ['QA_CALLS']).open('a') as stream:stream.write(json.dumps(value)+'\\n')
if args[:2]==['-n','apt-get'] and os.environ['QA_MODE']=='update-failure':sys.exit(100)
''');sudo.chmod(0o700)
            for name,body in [('dpkg','printf "amd64\\n"'),('apt-cache','if [ "$QA_MODE" = missing ]; then printf "Candidate: (none)\\n"; else printf "Candidate: 1\\n"; fi')]:
                p=folder/name;p.write_text('#!/bin/sh\n'+body+'\n');p.chmod(0o700)
            env={**os.environ,'PATH':str(folder)+os.pathsep+os.environ['PATH'],'QA_CALLS':str(state),'QA_MODE':mode,
                 'GITHUB_ACTIONS':'true' if hosted else 'false','RUNNER_ENVIRONMENT':'github-hosted','RUNNER_OS':'Linux'}
            result=subprocess.run(['bash',str(script)],capture_output=True,text=True,env=env,timeout=10)
            calls=[json.loads(line) for line in state.read_text().splitlines()] if state.exists() else []
            return result,calls

    def test_sources_are_signed_official_and_followup_apt_keeps_the_same_selection(self):
        result,calls=self.execute();self.assertEqual(0,result.returncode,result.stderr)
        self.assertEqual(5,len(calls));source,retained,configuration=calls[1],calls[2],calls[3]
        self.assertEqual('/etc/apt/whaledeck-ci-browser.sources.d/ubuntu.sources',source['args'][-1])
        self.assertIn('Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg',source['contents'])
        self.assertEqual(2,source['contents'].count('Signed-By:'))
        self.assertNotIn('trusted=yes',source['contents']);self.assertNotIn('microsoft',source['contents'])
        self.assertEqual('/etc/apt/whaledeck-ci-browser.sources.d/runner-ubuntu.sources',retained['args'][-1])
        self.assertIn('Architectures: amd64v3',retained['contents'])
        self.assertIn('Dir::Etc::sourcelist "/dev/null";',configuration['contents'])
        self.assertIn('Dir::Etc::sourceparts "/etc/apt/whaledeck-ci-browser.sources.d";',configuration['contents'])
        self.assertEqual('/etc/apt/apt.conf.d/99zz-whaledeck-ci-browser-sources',configuration['args'][-1])
        self.assertIn('APT::Update::Error-Mode=any',calls[4]['args'])
        self.assertEqual('update',calls[4]['args'][-1])

    def test_guard_rejects_workstation_before_any_privileged_command(self):
        result,calls=self.execute(hosted=False);self.assertEqual(64,result.returncode);self.assertEqual([],calls)

    def test_update_failure_remains_failure_and_missing_fonts_remain_failure(self):
        for mode,status in [('update-failure',100),('missing',1)]:
            result,calls=self.execute(mode);self.assertEqual(status,result.returncode,result.stderr)
            self.assertEqual(5,len(calls));self.assertEqual(1,sum(c['args'][:2]==['-n','apt-get'] for c in calls))

    def test_print_modes_do_not_run_privileged_commands(self):
        for flag,expected in [('--print-sources','Signed-By:'),('--print-configuration','Dir::Etc::sourceparts')]:
            result=subprocess.run(['bash',str(self.script),flag],capture_output=True,text=True,env={'PATH':os.environ['PATH']},timeout=5)
            self.assertEqual(0,result.returncode,result.stderr);self.assertIn(expected,result.stdout)


class SignedRunnerSourceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        path=SCRIPT.with_name('prepare-browser-apt.py');spec=importlib.util.spec_from_file_location('runner_sources',path)
        cls.module=importlib.util.module_from_spec(spec);spec.loader.exec_module(cls.module)

    def source(self,uri=None):
        return ('Types: deb\nURIs: '+(uri or self.module.MIRROR)+'\nSuites: resolute resolute-updates\nComponents: main universe\n'
                'Architectures: amd64v3\nTargets: Packages\nSigned-By: '+self.module.KEYRING)

    def test_architecture_and_target_fields_are_preserved_while_microsoft_is_excluded(self):
        original=self.source();foreign=self.source('https://packages.microsoft.com/ubuntu/26.04/prod')
        result=self.module.deb822(original+'\n\n'+foreign,lambda:'http://us-west-2.ec2.archive.ubuntu.com/ubuntu\n')
        self.assertEqual([original],result)

    def test_mixed_foreign_uris_credentials_and_wrong_keyring_are_not_retained(self):
        for uri in ['https://archive.ubuntu.com/ubuntu https://foreign.invalid/ubuntu',
                    'https://archive.ubuntu.com.evil.invalid/ubuntu','https://user:pass@archive.ubuntu.com/ubuntu']:
            self.assertEqual([],self.module.deb822(self.source(uri),lambda:''))
        self.assertEqual([],self.module.deb822(self.source().replace(self.module.KEYRING,'/unapproved/key.gpg'),lambda:'https://archive.ubuntu.com/ubuntu'))

    def test_mirrorlist_is_checked_and_continuation_fields_are_retained(self):
        self.assertEqual([],self.module.deb822(self.source(),lambda:'https://internal.invalid/ubuntu'))
        source=self.source('https://archive.ubuntu.com/ubuntu\n https://security.ubuntu.com/ubuntu')
        self.assertEqual([source],self.module.deb822(source,lambda:''))

    def test_legacy_signed_source_preserves_optimized_architecture(self):
        line='deb [arch=amd64v3 signed-by='+self.module.KEYRING+'] https://archive.ubuntu.com/ubuntu resolute main universe'
        result=self.module.legacy(line,lambda:'');self.assertEqual(1,len(result));self.assertIn('Architectures: amd64v3',result[0])
        self.assertIn('Signed-By: '+self.module.KEYRING,result[0])

    def test_collect_preserves_original_files_and_rejects_unsafe_metadata(self):
        with tempfile.TemporaryDirectory() as temporary,patch.object(self.module,'OWNER',os.geteuid()):
            root=Path(temporary);directory=root/'sources.list.d';directory.mkdir(mode=0o755);directory.chmod(0o755);source=directory/'ubuntu.sources'
            source.write_text(self.source());source.chmod(0o644);mirror=root/'apt-mirrors.txt';mirror.write_text('https://archive.ubuntu.com/ubuntu\n');mirror.chmod(0o644)
            before=source.read_bytes(),source.stat().st_ino,source.stat().st_mtime_ns
            self.assertEqual(self.source()+'\n',self.module.collect(root));self.assertEqual(before,(source.read_bytes(),source.stat().st_ino,source.stat().st_mtime_ns))
            source.chmod(0o666)
            with self.assertRaises(ValueError):self.module.collect(root)

    def test_runtime_collector_guard_rejects_non_runner_without_reading_sources(self):
        result=subprocess.run(['python3','-B','-I',str(SCRIPT.with_name('prepare-browser-apt.py'))],capture_output=True,text=True,
                              env={'PATH':os.environ['PATH']},timeout=5)
        self.assertEqual(2,result.returncode);self.assertEqual('',result.stdout)


if __name__ == '__main__': unittest.main()
