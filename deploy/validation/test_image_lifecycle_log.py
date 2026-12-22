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
