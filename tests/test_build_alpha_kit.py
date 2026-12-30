"""Exercise generated launchers without touching the local installer or Docker."""
import hashlib
import json
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest

KIT = runpy.run_path(str(Path(__file__).resolve().parents[1] / 'deploy/install/make-alpha-kit.py'))


class AlphaKitTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / 'bundle with spaces'
        self.root.mkdir()
        self.installer = self.root/'whaledeck-install.sh'
        self.installer.write_text('printf "%s\\n" "$@"\n')
        self.archive = self.root/'release.tar'
        self.archive.write_bytes(b'fixture')
        self.sha = hashlib.sha256(self.archive.read_bytes()).hexdigest()
        self.check = hashlib.sha256(self.installer.read_bytes()).hexdigest()

    def invoke(self, mode, *args):
        path = self.root/'entry.sh'
        path.write_text(KIT['launcher'](mode, self.sha, self.check))
        return subprocess.run(['bash', path, *args], capture_output=True, text=True)

    def test_offline_path_and_host(self):
        result = self.invoke('offline', 'panel.example')
        self.assertEqual(result.stdout.splitlines(), [
            '--offline', str(self.archive), '--release-sha256', self.sha, '--non-interactive',
            '--resource-profile', 'compact', '--host', 'panel.example'])

    def test_online_no_local_archive(self):
        self.archive.unlink()
        url = 'https://example.org/alpha/release.tar'
        result = self.invoke('online', url, '127.0.0.1', '127.0.0.2')
        self.assertEqual(result.stdout.splitlines(), [
            '--online', url, '--release-sha256', self.sha, '--non-interactive',
            '--resource-profile', 'compact', '--host', '127.0.0.1', '--external-host', '127.0.0.2'])

    def test_review_is_explicit_and_registration_is_upgrade_only(self):
        review = '--review-parent-mounts'
        register = '--initialize-existing-storage'
        for mode, args in [('online', ['https://example.org/alpha.tar', 'host']),
                           ('offline', ['host']), ('upgrade', []), ('upgrade', [register])]:
            with self.subTest(mode=mode, args=args):
                result = self.invoke(mode, review, *args)
                self.assertEqual(0, result.returncode, result.stderr)
                options = result.stdout.splitlines()
                self.assertEqual(1, options.count(review))
                self.assertNotIn('--non-interactive', options)
                self.assertEqual(register in args, register in options)
                self.assertIn(self.sha, options)
        self.assertEqual(2, self.invoke('offline', register, 'host').returncode)
        self.assertEqual(2, self.invoke('upgrade', review, review).returncode)

    def test_unsafe_input(self):
        for args in [('online', 'http://example.org/a', 'host'), ('online','https://u@host/a','host'),
                     ('offline', '--upgrade'), ('offline','host','--mirror-url','extra'),
                     ('offline',), ('upgrade','host')]:
            with self.subTest(args=args):
                self.assertNotEqual(self.invoke(*args).returncode, 0)

    def test_installer_replaced(self):
        self.installer.write_text('exit 0')
        self.assertNotEqual(self.invoke('offline','host').returncode, 0)

    def test_archive_link(self):
        self.archive.unlink()
        self.archive.symlink_to(self.installer)
        self.assertNotEqual(self.invoke('offline','host').returncode, 0)

    def test_upgrade_preserves_configuration(self):
        self.assertEqual(self.invoke('upgrade').stdout.splitlines(), [
            '--upgrade', '--offline', str(self.archive), '--release-sha256', self.sha, '--non-interactive'])

    def set_verified_input(self, count=750):
        (self.root / 'release.sha256').write_text(self.sha)
        receipt = dict(source='app', database='db', verifiedFiles=count,
                       platform=dict(distribution='ubuntu', version='26.04', architecture='amd64'))
        self.installer.write_text("echo '" + json.dumps(receipt) + "'\n")

    def test_collision_preserves_existing_file_and_allows_retry(self):
        self.set_verified_input()
        manifest = self.root / 'SHA256SUMS'
        manifest.write_text('original')
        before = set(self.root.iterdir())
        with self.assertRaises(FileExistsError):
            KIT['build'](self.root, 'app', 'db')
        self.assertEqual(set(self.root.iterdir()), before)
        self.assertEqual(manifest.read_text(), 'original')
        manifest.unlink()
        KIT['build'](self.root, 'app', 'db')
        subprocess.run(['sha256sum', '-c', '--status', manifest], cwd=self.root, check=True)
        self.assertEqual(len(manifest.read_text().splitlines()), 7)

    def test_invalid_verified_counts(self):
        for count in (0, -1, True, '750'):
            with self.subTest(count=count):
                self.set_verified_input(count)
                with self.assertRaises(ValueError):
                    KIT['build'](self.root, 'app', 'db')
                self.assertFalse((self.root / 'SHA256SUMS').exists())

    def test_checksum_link(self):
        self.set_verified_input()
        checksum = self.root / 'release.sha256'
        checksum.rename(self.root / 'other')
        checksum.symlink_to('other')
        with self.assertRaises(ValueError):
            KIT['build'](self.root, 'app', 'db')

    def test_reject_unexpected_source(self):
        (self.root/'release.sha256').write_text(self.sha)
        self.installer.write_text("echo '" + json.dumps(dict(source='wrong',database='db',
            platform=dict(distribution='ubuntu',version='26.04',architecture='amd64'),verifiedFiles=1)) + "'\n")
        with self.assertRaises(ValueError):
            KIT['build'](self.root, 'expected', 'db')
        self.assertFalse((self.root/'install-online.sh').exists())


if __name__ == '__main__':
    unittest.main()
