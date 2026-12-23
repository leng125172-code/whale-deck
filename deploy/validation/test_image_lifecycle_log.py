import subprocess
import tempfile
import unittest
from pathlib import Path


class ImageLifecycleLogTests(unittest.TestCase):
    def test_evidence_is_ordered_unique_and_complete(self):
        script = Path(__file__).with_name("validate_image_lifecycle_vm.sh")
        lines = ["wd-images login: WD_DRIVER=overlayfs", "WD_TAG_VERIFIED",
                 "WD_RECEIPT_VERIFIED", "WD_CACHE_VERIFIED",
                 "WD_IMAGE_LIFECYCLE_DONE", "[ 501.699168] reboot: Power down"]
        with tempfile.TemporaryDirectory() as folder:
            log = Path(folder) / "guest.log"

            def verify(records, option="--verify-log"):
                log.write_bytes(("\r\n".join(records) + "\r\n").encode())
                return subprocess.run(["bash", str(script), option, str(log)],
                                      capture_output=True, timeout=5, check=False).returncode

            self.assertEqual(verify(lines), 0)
            for prefix, valid in [("\033[0m\033[?25h", True), ("noise ", False), ("\033[1A", False)]:
                tagged = [*lines[:3], prefix + lines[3], *lines[4:]]
                self.assertEqual(verify(tagged) == 0, valid)
            pull = [*lines[:4], "WD_PULL_VERIFIED", *lines[4:]]
            self.assertEqual(verify(pull, "--verify-pull-log"), 0)
            self.assertNotEqual(verify(pull), 0)
            self.assertNotEqual(verify(lines, "--verify-pull-log"), 0)
            self.assertNotEqual(verify([*pull[:4], pull[4], *pull[4:]], "--verify-pull-log"), 0)
            self.assertNotEqual(verify([*pull[:3], pull[4], pull[3], *pull[5:]], "--verify-pull-log"), 0)
            manifest = "Registry manifest digest verified."
            pushed = [*pull[:4], manifest, *pull[4:]]
            self.assertEqual(verify(pushed, "--verify-push-log"), 0)
            self.assertNotEqual(verify(pull, "--verify-push-log"), 0)
            for index in range(len(pushed) + 1):
                duplicate = [*pushed[:index], manifest, *pushed[index:]]
                self.assertNotEqual(verify(duplicate, "--verify-push-log"), 0)
            self.assertNotEqual(verify([*pull[:5], manifest, *pull[5:]], "--verify-push-log"), 0)
            build = ["Build failure verified.", "Build receipt and existing tag verified."]
            for mode, base in [("--verify-build-log", lines), ("--verify-build-push-log", pushed)]:
                self.assertEqual(verify([*base[:3], *build, *base[3:]], mode), 0)
                for bad in [[], build[:1], build[1:], build[::-1], build * 2]:
                    self.assertNotEqual(verify([*base[:3], *bad, *base[3:]], mode), 0)
                self.assertNotEqual(verify([*base[:4], *build, *base[4:]], mode), 0)
            copied = "Failed COPY step and replay verified."
            mode = "--verify-build-step-push-log"
            self.assertEqual(verify([*pushed[:3], copied, *build, *pushed[3:]], mode), 0)
            for records in [build, [copied, copied, *build], [*build, copied], [build[0], copied, build[1]]]:
                self.assertNotEqual(verify([*pushed[:3], *records, *pushed[3:]], mode), 0)
            mode = "--verify-build-progress-push-log"
            running = "Running step 2/2 observed."
            self.assertEqual(verify([*pushed[:3], copied, build[0], running, build[1], *pushed[3:]], mode), 0)
            for steps in [build, [running, *build], [*build, running], [build[0], running, running, build[1]]]:
                self.assertNotEqual(verify([*pushed[:3], copied, *steps, *pushed[3:]], mode), 0)
            mode = "--verify-build-cancel-push-log"
            canceled = "Active RUN canceled and replay verified."
            cleaned = "Canceled build cleanup verified."
            start = [*pushed[:3], copied, build[0]]
            end = [running, build[1], *pushed[3:]]
            self.assertEqual(verify([*start, canceled, cleaned, *end], mode), 0)
            for markers in [[], [canceled], [cleaned], [cleaned, canceled],
                            [canceled, canceled, cleaned], [canceled, cleaned, cleaned]]:
                self.assertNotEqual(verify([*start, *markers, *end], mode), 0)
            self.assertNotEqual(verify([*start, canceled, running, cleaned, *end[1:]], mode), 0)
            mode = "--verify-digest-pull-log"
            previous = [*start, canceled, cleaned, *end]
            digest = "Digest pull and replay without a tag verified."
            at = previous.index(manifest) + 1
            self.assertNotEqual(verify(previous, mode), 0)
            for index in range(len(previous) + 1):
                candidate = [*previous[:index], digest, *previous[index:]]
                self.assertEqual(verify(candidate, mode) == 0, index == at)
            self.assertNotEqual(verify([*previous[:at], digest, digest, *previous[at:]], mode), 0)
            legacy = [line for line in lines if line != "WD_CACHE_VERIFIED"]
            self.assertEqual(verify(legacy, "--verify-legacy-log"), 0)
            self.assertNotEqual(verify(lines, "--verify-legacy-log"), 0)
            self.assertNotEqual(verify(legacy), 0)
            self.assertNotEqual(verify([*lines[:3], lines[4], lines[3], lines[5]]), 0)
            self.assertEqual(verify(["WD_DRIVER=vfs", *lines[1:]]), 0)
            for index in range(len(lines)):
                self.assertNotEqual(verify(lines[:index] + lines[index+1:]), 0)
            self.assertNotEqual(verify([lines[0], lines[2], lines[1], *lines[3:]]), 0)
            self.assertNotEqual(verify([lines[0], *lines]), 0)
            self.assertNotEqual(verify([*lines, lines[1]]), 0)
            self.assertNotEqual(verify(["WD_DRIVER=unknown", *lines[1:]]), 0)

    def test_cleanup_is_scoped_to_a_matching_private_guest(self):
        script = Path(__file__).with_name("validate_image_lifecycle_vm.sh").resolve()
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            guest = root / "image-lifecycle.12345678"
            media = guest / "media"
            for item in ("sdk", "agent", "docker"):
                (media / item).mkdir(parents=True)
            (guest / "seed.iso").touch()
            (guest / "root.qcow2").touch()
            guest.chmod(0o700)
            (guest / "guest.log").touch()
            (media / "meta-data").write_text("instance-id: another-run\n")
            (root / "keep").touch()

            def cleanup():
                return subprocess.run(["bash", "-c", 'source "$1"; finish_guest',
                                       "test", str(script)], cwd=guest, capture_output=True, timeout=5, check=False).returncode

            self.assertNotEqual(cleanup(), 0)
            (media / "meta-data").write_text("instance-id: " + guest.name + "\n")
            self.assertNotEqual(cleanup(), 0)
            (guest / "guest.log").write_text("WD_DRIVER=overlayfs\nWD_TAG_VERIFIED\nWD_RECEIPT_VERIFIED\n"
                                            "WD_CACHE_VERIFIED\nWD_IMAGE_LIFECYCLE_DONE\nreboot: Power down\n")
            (guest / "registry").symlink_to(root)
            self.assertNotEqual(cleanup(), 0)
            self.assertTrue((guest / "seed.iso").exists())
            (guest / "registry").unlink()
            self.assertEqual(cleanup(), 0)
            # A failed build can still power down cleanly. Preserve the failure
            # and its log, but discard the disk only when shutdown is final.
            disk = guest / "root.qcow2"
            disk.touch()
            log = guest / "guest.log"
            log.write_text("failed build\nreboot: Power down\nbooting again\n")
            self.assertNotEqual(cleanup(), 0)
            self.assertTrue(disk.exists())
            log.write_bytes(b"failed build\r\n[ 95.0] reboot: Power down\r\n")
            self.assertNotEqual(cleanup(), 0)
            self.assertFalse(disk.exists())
            self.assertIn("failed build", log.read_text())
            for item in ("media/sdk", "media/docker", "root.qcow2", "seed.iso"):
                self.assertFalse((guest / item).exists())
            for item in ("media/agent", "media/meta-data", "guest.log"):
                self.assertTrue((guest / item).exists())
            self.assertTrue((root / "keep").exists())
