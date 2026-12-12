"""The optional purchase payload is paired, bounded and source-verifiable."""
import hashlib
import io
import json
from pathlib import Path
import runpy
import subprocess
import sys
import tarfile
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from test_install_release import FILES, manifest


ROOT = Path(__file__).resolve().parents[1]
CONTRACT = runpy.run_path(str(ROOT / "deploy/install/verify-release.py"))
PACKAGE = runpy.run_path(str(ROOT / "deploy/applications/purchase-list-generator/package.py"))
PREFIX = CONTRACT["PURCHASE_ROOT"]


def source_archive(files=None, special=None):
    files = ({name: (name + "\n").encode() for name in CONTRACT["PURCHASE_SOURCE_ROOTS"]}
             if files is None else files)
    output = io.BytesIO()
    with tarfile.open(fileobj=output, mode="w", format=tarfile.USTAR_FORMAT) as archive:
        for name, data in files.items():
            entry = tarfile.TarInfo(name)
            entry.size = len(data)
            archive.addfile(entry, io.BytesIO(data))
        if special is not None:
            archive.addfile(special)
    return output.getvalue()


def purchase_payload():
    source = source_archive()
    files = CONTRACT["check_purchase_source"](source)
    payload = {PREFIX + name: (name + "\n").encode() for name in ("compose.yml", "prepare.py", "README.md", "THIRD-PARTY-NOTICES.txt")}
    metadata = {"schemaVersion": 1, "applicationId": "purchase-list-generator", "imageId": "sha256:" + "c" * 64,
                "platform": "linux/amd64", "sourceFiles": files,
                "sourceSnapshotSha256": hashlib.sha256(PACKAGE["canonical"](files)).hexdigest(),
                "recipeSha256": {name: hashlib.sha256(payload[PREFIX + name]).hexdigest() for name in ("compose.yml", "prepare.py")},
                "pythonDependencies": {"openpyxl": "3.1.5", "Pillow": "13.0.0", "defusedxml": "0.7.1", "et-xmlfile": "2.0.0"},
                "productionDatabaseBundled": False, "historicalReportsBundled": False}
    payload[PREFIX + "metadata.json"] = PACKAGE["canonical"](metadata)
    payload[PREFIX + "source.tar"] = source
    payload[CONTRACT["PURCHASE_IMAGE"]] = b"opaque-image-archive-fixture"
    return payload


class PurchaseReleaseContractTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        self.core = self.root / "core"
        self.app = self.root / "app"
        for root, files in [(self.core, FILES), (self.app, purchase_payload())]:
            root.mkdir()
            for name, data in files.items():
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(data)

    def create(self, destination=None):
        return CONTRACT["create_release"](self.core, destination or self.root / "release.tar",
            manifest()["platform"], "a" * 40, "b" * 40, self.app)

    def test_prepared_payload_joins_one_verified_core_archive_without_mutating_inputs(self):
        checksum = self.create()
        result = CONTRACT["verify"](self.root / "release.tar", checksum)
        self.assertEqual(len(FILES) + 7, len(result["files"]))
        self.assertFalse((self.core / "applications").exists())
        staged, staged_manifest = CONTRACT["stage_release"](self.root / "release.tar", checksum, self.root)
        self.assertEqual(result, staged_manifest)
        for name, data in purchase_payload().items():
            self.assertEqual(data, (staged / name).read_bytes())

    def test_portable_installer_verifies_the_complete_optional_payload(self):
        checksum = self.create()
        launcher = self.root / "install.sh"
        with launcher.open("wb") as output:
            subprocess.run([sys.executable, "-I", str(ROOT / "deploy/install/make-installer.py")], check=True, stdout=output, timeout=10)
        result = subprocess.run(["bash", str(launcher), "--verify-release", str(self.root / "release.tar"), "--release-sha256", checksum],
                                cwd=self.root, capture_output=True, text=True, timeout=10)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(len(FILES) + 7, json.loads(result.stdout)["verifiedFiles"])

    def test_packaging_binds_payload_to_committed_catalog_and_ignores_dirty_checkout(self):
        repository = self.root / 'repository'; repository.mkdir()
        subprocess.run(['git', '-C', str(repository), 'init', '-q', '-b', 'master'], check=True)
        layout = repository / 'deploy/host/managed-layout.json'; layout.parent.mkdir(parents=True)
        layout.write_text(json.dumps({'schemaVersion': 1, 'managedDataLayoutVersions': [1]}))
        metadata_path = self.app / CONTRACT['PURCHASE_METADATA']
        metadata = json.loads(metadata_path.read_bytes())
        definition = dict(json.loads((ROOT / CONTRACT['BUNDLED_PURCHASE_DEFINITION']).read_bytes()),
                          image=metadata['imageId'], sourceSnapshotSha256=metadata['sourceSnapshotSha256'])
        descriptor = repository / CONTRACT['BUNDLED_PURCHASE_DEFINITION']; descriptor.parent.mkdir(parents=True)
        descriptor.write_text(json.dumps(definition))
        subprocess.run(['git', '-C', str(repository), 'add', '.'], check=True)
        subprocess.run(['git', '-C', str(repository), '-c', 'user.name=QA', '-c', 'user.email=qa@example.invalid',
                        'commit', '-qm', 'compiled bundle identity'], check=True)
        revision = subprocess.check_output(['git', '-C', str(repository), 'rev-parse', 'HEAD'], text=True).strip()
        bundle = self.core / 'repositories/whaledeck.bundle'
        bundle.unlink()
        subprocess.run(['git', '-C', str(repository), 'bundle', 'create', str(bundle), 'master'], check=True)
        descriptor.write_text('dirty checkout must not become the build identity')
        destination = self.root / 'bound-release.tar'
        checksum = CONTRACT['create_release'](self.core, destination, manifest()['platform'], revision,
                                               'b' * 40, self.app, repository)
        self.assertEqual(revision, CONTRACT['verify'](destination, checksum)['source'])
        for field, value in [('imageId', 'sha256:' + 'd' * 64), ('sourceSnapshotSha256', 'e' * 64),
                             ('platform', 'linux/arm64')]:
            metadata_path.write_text(json.dumps(dict(metadata, **{field: value})))
            refused = self.root / ('refused-' + field + '.tar')
            with self.subTest(field=field), self.assertRaisesRegex(CONTRACT['InvalidRelease'], 'exact source bundled catalog'):
                CONTRACT['create_release'](self.core, refused, manifest()['platform'], revision,
                                           'b' * 40, self.app, repository)
            self.assertFalse(refused.exists())

    def test_old_source_without_compiled_catalog_keeps_payload_compatibility(self):
        repository = self.root / 'legacy'; repository.mkdir()
        subprocess.run(['git', '-C', str(repository), 'init', '-q'], check=True)
        (repository / 'README').write_text('old release')
        subprocess.run(['git', '-C', str(repository), 'add', '.'], check=True)
        subprocess.run(['git', '-C', str(repository), '-c', 'user.name=QA', '-c', 'user.email=qa@example.invalid',
                        'commit', '-qm', 'legacy'], check=True)
        revision = subprocess.check_output(['git', '-C', str(repository), 'rev-parse', 'HEAD'], text=True).strip()
        CONTRACT['check_purchase_definition'](repository, revision, (self.app / CONTRACT['PURCHASE_METADATA']).read_bytes())

    def test_each_missing_file_and_unexpected_payload_file_is_rejected(self):
        original = purchase_payload()
        for missing in CONTRACT["PURCHASE_FILES"]:
            path = self.app / missing
            path.unlink()
            with self.subTest(missing=missing), self.assertRaises(CONTRACT["InvalidRelease"]):
                self.create()
            self.assertFalse((self.root / "release.tar").exists())
            path.write_bytes(original[missing])
        (self.app / ".env").write_text("not a release input")
        with self.assertRaises(CONTRACT["InvalidRelease"]):
            self.create()

    def test_optional_payload_remains_paired_and_rejects_wrong_platform(self):
        metadata = manifest()
        payload = purchase_payload()
        metadata["files"].update({name: {"bytes": len(value), "sha256": hashlib.sha256(value).hexdigest()} for name, value in payload.items()})
        metadata["platform"]["architecture"] = "arm64"
        with self.assertRaisesRegex(CONTRACT["InvalidRelease"], "amd64"):
            CONTRACT["parse_manifest"](json.dumps(metadata).encode())
        metadata["platform"]["architecture"] = "amd64"
        del metadata["files"][CONTRACT["PURCHASE_IMAGE"]]
        with self.assertRaises(CONTRACT["InvalidRelease"]):
            CONTRACT["parse_manifest"](json.dumps(metadata).encode())

    def test_metadata_identity_snapshot_recipe_and_data_flags_are_authoritative(self):
        path = self.app / (PREFIX + "metadata.json")
        original = json.loads(path.read_text())
        changes = [{"imageId": "purchase-list-generator:latest"}, {"sourceSnapshotSha256": "d" * 64},
                   {"applicationId": "another-app"}, {"sourceFiles": {}}, {"productionDatabaseBundled": True},
                   {"historicalReportsBundled": 0}, {"recipeSha256": {}}, {"pythonDependencies": {}}]
        for change in changes:
            modified = dict(original, **change)
            path.write_bytes(PACKAGE["canonical"](modified))
            with self.subTest(change=change), self.assertRaises(CONTRACT["InvalidRelease"]):
                self.create()
            self.assertFalse((self.root / "release.tar").exists())
        path.write_bytes(PACKAGE["canonical"](original))
        (self.app / (PREFIX + "prepare.py")).write_text("different recipe")
        with self.assertRaisesRegex(CONTRACT["InvalidRelease"], "recipe checksum"):
            self.create()

    def test_source_members_reject_unrelated_data_credentials_links_duplicates_and_trailing_data(self):
        required = {name: b"runtime\n" for name in CONTRACT["PURCHASE_SOURCE_ROOTS"]}
        for invalid in ["../outside", "/app.py", "data/purchase.sqlite3", "web/credentials.json", "assets/a.xlsx", "web/link/../a.js"]:
            with self.subTest(invalid=invalid), self.assertRaises(CONTRACT["InvalidRelease"]):
                CONTRACT["check_purchase_source"](source_archive(dict(required, **{invalid: b"not runtime"})))
        link = tarfile.TarInfo("web/link.js")
        link.type = tarfile.SYMTYPE
        link.linkname = "/outside"
        with self.assertRaises(CONTRACT["InvalidRelease"]):
            CONTRACT["check_purchase_source"](source_archive(required, link))
        duplicate = tarfile.TarInfo("app.py")
        with self.assertRaises(CONTRACT["InvalidRelease"]):
            CONTRACT["check_purchase_source"](source_archive(required, duplicate))
        with self.assertRaises(CONTRACT["InvalidRelease"]):
            CONTRACT["check_purchase_source"](source_archive() + b"not-source")

    def test_source_collection_refuses_links_and_oversized_or_incomplete_sources(self):
        source = self.root / "source"
        source.mkdir()
        for name in CONTRACT["PURCHASE_SOURCE_ROOTS"]:
            (source / name).write_bytes(b"runtime")
        for name in ["assets", "web", "outputs/database-schema"]:
            (source / name).mkdir(parents=True)
        (source / "web/linked.js").symlink_to(self.root / "outside")
        with self.assertRaises(OSError):
            PACKAGE["read_sources"](source)
        (source / "web/linked.js").unlink()
        (source / "web/credentials.json").write_text("do not package")
        with self.assertRaises(ValueError):
            PACKAGE["read_sources"](source)
        (source / "web/credentials.json").unlink()
        with (source / "app.py").open("wb") as stream:
            stream.truncate(17 * 1024 * 1024)
        with self.assertRaises(ValueError):
            PACKAGE["read_sources"](source)

    def test_dependency_lock_requires_the_exact_hashed_set(self):
        valid = "\n".join(name + "==1.2.3 --hash=sha256:" + "a" * 64 for name in PACKAGE["DEPENDENCIES"])
        self.assertEqual(PACKAGE["DEPENDENCIES"], set(PACKAGE["dependencies"](valid.encode())))
        for invalid in [valid + "\nopenpyxl==2.0.0 --hash=sha256:" + "b" * 64, "openpyxl>=3", valid.replace("--hash=sha256:", "--hash=md5:")]:
            with self.assertRaises(ValueError):
                PACKAGE["dependencies"](invalid.encode())

    def test_runtime_probe_and_export_identity_select_the_native_manifest_instead_of_the_index(self):
        index = "sha256:" + "a" * 64
        native = "sha256:" + "b" * 64
        expected = {"Dockerfile": {"bytes": 1, "sha256": "c" * 64}, "app.py": {"bytes": 1, "sha256": "d" * 64}}
        info = {"Id": native, "Os": "linux", "Architecture": "amd64", "Config": {
            "WorkingDir": "/app", "User": "1000:1000", "Entrypoint": ["python", "app.py", "--bind", "0.0.0.0"],
            "Cmd": ["--port", "18766"]}}
        responses = [SimpleNamespace(stdout=json.dumps([info]).encode()),
                     SimpleNamespace(stdout=json.dumps({"files": {"app.py": expected["app.py"]}, "dependencies": {}, "notices": []}).encode())]
        with patch("subprocess.run", side_effect=responses) as docker:
            result = PACKAGE["inspect_runtime"](index, expected)
        self.assertEqual(native, result["imageId"])
        self.assertEqual(["docker", "image", "inspect", "--platform", "linux/amd64", index], docker.call_args_list[0].args[0])
        self.assertIn(native, docker.call_args_list[1].args[0])
        self.assertNotIn(index, docker.call_args_list[1].args[0])


if __name__ == "__main__":
    unittest.main()
