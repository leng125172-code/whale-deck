import subprocess
import tempfile
import unittest
from pathlib import Path


class ImageLifecycleLogTests(unittest.TestCase):
    def test_evidence_is_ordered_unique_and_complete(self):
        script = Path(__file__).with_name("validate_image_lifecycle_vm.sh")
        lines = ["wd-images login: WD_DRIVER=overlayfs", "WD_TAG_VERIFIED",
                 "WD_RECEIPT_VERIFIED", "WD_IMAGE_LIFECYCLE_DONE", "[ 501.699168] reboot: Power down"]
        with tempfile.TemporaryDirectory() as folder:
            log = Path(folder) / "guest.log"

            def verify(records):
                log.write_bytes(("\r\n".join(records) + "\r\n").encode())
                return subprocess.run(["bash", str(script), "--verify-log", str(log)],
                                      capture_output=True, timeout=5, check=False).returncode

            self.assertEqual(verify(lines), 0)
            self.assertEqual(verify(["WD_DRIVER=vfs", *lines[1:]]), 0)
            for index in range(len(lines)):
                self.assertNotEqual(verify(lines[:index] + lines[index+1:]), 0)
            self.assertNotEqual(verify([lines[0], lines[2], lines[1], *lines[3:]]), 0)
            self.assertNotEqual(verify([lines[0], *lines]), 0)
            self.assertNotEqual(verify([*lines, lines[1]]), 0)
            self.assertNotEqual(verify(["WD_DRIVER=unknown", *lines[1:]]), 0)
