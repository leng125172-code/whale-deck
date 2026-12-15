"""Release verification for the three fixed site examples."""
import hashlib
import json
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest

from test_install_release import FILES, ROOT, manifest

RELEASE = runpy.run_path(str(ROOT / 'deploy/install/verify-release.py'))
IMAGES = RELEASE['EXAMPLE_IMAGES']
LOCK = RELEASE['EXAMPLE_LOCK']
InvalidRelease = RELEASE['InvalidRelease']


class ExampleReleaseTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.payload = self.root / 'payload'
        self.repo = self.root / 'repo'
        self.repo.mkdir()
        for name, content in FILES.items():
            file = self.payload / name
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(content)
        self.catalog = json.loads((ROOT / RELEASE['EXAMPLE_DEFINITION']).read_bytes())
        for name, relative in IMAGES.items():
            file = self.payload / relative
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(name.encode())
            self.catalog['images'][name]['archiveSha256'] = hashlib.sha256(file.read_bytes()).hexdigest()
        descriptor = self.repo / RELEASE['EXAMPLE_DEFINITION']
        descriptor.parent.mkdir(parents=True)
        descriptor.write_text(json.dumps(self.catalog))
        layout = self.repo / 'deploy/host/managed-layout.json'
        layout.parent.mkdir(parents=True)
        layout.write_text(json.dumps({'schemaVersion': 1, 'managedDataLayoutVersions': [1]}))
        self.git('init', '-q', '-b', 'master')
        self.git('add', '--', RELEASE['EXAMPLE_DEFINITION'], 'deploy/host/managed-layout.json')
        self.git('-c', 'user.name=QA', '-c', 'user.email=qa@example.invalid', 'commit', '-qm', 'example catalog')
        self.revision = self.git('rev-parse', 'HEAD').decode().strip()
        bundle = self.payload / 'repositories/whaledeck.bundle'
        bundle.unlink()
        self.git('bundle', 'create', str(bundle), 'master')
        descriptor.write_text('modified after commit')
        self.archive = self.root / 'candidate.tar'

    def git(self, *args):
        return subprocess.check_output(['git', '-C', str(self.repo), *args], timeout=10)

    def create(self, architecture='amd64'):
        target = dict(manifest()['platform'], architecture=architecture)
        return RELEASE['create_release'](self.payload, self.archive, target, self.revision,
                                         'b' * 40, source_repository=self.repo)

    def test_catalog_is_from_source_revision_and_all_three_images_are_staged(self):
        checksum = self.create()
        stage, result = RELEASE['stage_release'](self.archive, checksum, self.root)
        self.assertEqual(self.catalog, json.loads((stage / LOCK).read_bytes()))
        self.assertEqual(self.revision, result['source'])
        for name, relative in IMAGES.items():
            self.assertEqual(name.encode(), (stage / relative).read_bytes())

    def test_no_partial_sets(self):
        (self.payload / IMAGES['node']).unlink()
        with self.assertRaises(InvalidRelease):
            self.create()
        self.assertFalse(self.archive.exists())

    def test_modified_image_refused(self):
        (self.payload / IMAGES['python']).write_bytes(b'changed')
        with self.assertRaises(InvalidRelease):
            self.create()
        self.assertFalse(self.archive.exists())

    def test_supplied_lock_cannot_override_source(self):
        (self.payload / LOCK).write_text(json.dumps(self.catalog))
        with self.assertRaises(InvalidRelease):
            self.create()
        self.assertFalse(self.archive.exists())

    def test_platform_mismatch_refused(self):
        with self.assertRaises(InvalidRelease):
            self.create('arm64')
        self.assertFalse(self.archive.exists())

    def test_archive_cannot_alias_two_manifests(self):
        files = {path: {'sha256': self.catalog['images'][name]['archiveSha256']} for name, path in IMAGES.items()}
        self.catalog['images']['node']['manifest'] = self.catalog['images']['python']['manifest']
        with self.assertRaises(InvalidRelease):
            RELEASE['check_site_examples'](json.dumps(self.catalog).encode(), files)
