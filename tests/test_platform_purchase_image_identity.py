"""Purchase installation preparation must retain a complete local image identity."""
import hashlib
from contextlib import closing
import importlib.util
import json
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location(
    "purchase_install_prepare", ROOT / "deploy/applications/purchase-list-generator/prepare.py"
)
PREPARE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(PREPARE)
IMAGE = "sha256:" + "a" * 64
TAG = "purchase-list-generator:local-" + "a" * 12


@unittest.skipUnless(sys.platform.startswith("linux"), "The deployment recipe is Linux-only")
class PurchaseImageIdentityTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        self.source = self.root / "source"
        (self.source / "data").mkdir(parents=True)
        with closing(sqlite3.connect(self.source / "data/purchase.sqlite3")) as db:
            db.execute("CREATE TABLE qa (id INTEGER PRIMARY KEY, value TEXT NOT NULL)")
            db.execute("INSERT INTO qa VALUES (1, 'preserved')")
            db.commit()
        for number, name in enumerate(PREPARE.REPORTS):
            report = self.source / "outputs" / name
            report.parent.mkdir(parents=True, exist_ok=True)
            report.write_bytes(b"copy-only-report-fixture-" + str(number).encode())
        self.target = self.root / "installation"

    def inspect(self, output=IMAGE + "\n", code=0):
        return patch.object(PREPARE.subprocess, "run", return_value=subprocess.CompletedProcess([], code, output, "private diagnostic"))

    def prepare(self, image=TAG):
        with patch.object(PREPARE.os, "getuid", return_value=1000), patch.object(PREPARE.os, "getgid", return_value=1000):
            PREPARE.prepare(self.source, self.target, image, 18767)

    def test_build_tag_resolves_once_and_only_complete_id_is_deployed(self):
        before = {str(path.relative_to(self.source)): hashlib.sha256(path.read_bytes()).hexdigest()
                  for path in self.source.rglob("*") if path.is_file()}
        with self.inspect() as inspect:
            self.prepare()
        inspect.assert_called_once_with(
            ["docker", "image", "inspect", "--format", "{{.Id}}", TAG],
            capture_output=True, text=True, timeout=15, check=False,
        )
        manifest = json.loads((self.target / "manifest.json").read_text())
        self.assertEqual(manifest["image"], IMAGE)
        self.assertEqual(manifest["sourceImageReference"], TAG)
        self.assertFalse(manifest["autoUpdate"])
        self.assertIn("PURCHASE_IMAGE=" + IMAGE + "\n", (self.target / ".env").read_text())
        self.assertNotIn(TAG, (self.target / ".env").read_text())
        with closing(sqlite3.connect(self.target / "data/purchase.sqlite3")) as db:
            self.assertEqual(db.execute("SELECT * FROM qa").fetchall(), [(1, "preserved")])
        self.assertEqual(before, {str(path.relative_to(self.source)): hashlib.sha256(path.read_bytes()).hexdigest()
                                  for path in self.source.rglob("*") if path.is_file()})
        for name in PREPARE.REPORTS:
            self.assertEqual((self.source / "outputs" / name).read_bytes(), (self.target / "data/reports" / name).read_bytes())

    def test_complete_image_id_is_accepted_without_tag_dependency(self):
        with self.inspect():
            self.prepare(IMAGE)
        self.assertEqual(json.loads((self.target / "manifest.json").read_text())["image"], IMAGE)

    def test_changed_tag_is_rejected_before_destination_creation(self):
        with self.inspect("sha256:" + "b" * 64 + "\n"):
            with self.assertRaisesRegex(ValueError, "no longer matches"):
                self.prepare()
        self.assertFalse(self.target.exists())

    def test_full_id_must_match_inspected_identity(self):
        with self.inspect("sha256:" + "b" * 64 + "\n"):
            with self.assertRaisesRegex(ValueError, "no longer matches"):
                self.prepare(IMAGE)
        self.assertFalse(self.target.exists())

    def test_missing_image_and_invalid_inspection_results_do_not_create_destination(self):
        for output, code in [("", 1), ("not-an-image", 0), (IMAGE + "\n" + IMAGE, 0), ("sha256:1234", 0)]:
            with self.subTest(output=output), self.inspect(output, code):
                with self.assertRaisesRegex(ValueError, "unavailable"):
                    self.prepare()
                self.assertFalse(self.target.exists())

    def test_inspection_timeout_and_unavailable_docker_fail_without_destination(self):
        for error in [FileNotFoundError("docker"), subprocess.TimeoutExpired(["docker"], 15)]:
            with self.subTest(error=type(error).__name__), patch.object(PREPARE.subprocess, "run", side_effect=error):
                with self.assertRaisesRegex(ValueError, "could not be inspected"):
                    self.prepare()
                self.assertFalse(self.target.exists())

    def test_mutable_or_malformed_references_are_rejected_before_docker(self):
        for image in ["purchase-list-generator:latest", "purchase-list-generator:local-abc", "sha256:" + "A" * 64,
                      "sha256:" + "a" * 63, TAG + "\n", "--help", "other:local-" + "a" * 12]:
            with self.subTest(image=image), self.inspect() as inspect:
                with self.assertRaises(ValueError):
                    self.prepare(image)
                inspect.assert_not_called()
                self.assertFalse(self.target.exists())

    def test_existing_destination_and_source_are_preserved(self):
        self.target.mkdir()
        sentinel = self.target / "retained"
        sentinel.write_bytes(b"do not replace")
        with self.inspect(), self.assertRaises(FileExistsError):
            self.prepare()
        self.assertEqual(sentinel.read_bytes(), b"do not replace")


if __name__ == "__main__":
    unittest.main()
