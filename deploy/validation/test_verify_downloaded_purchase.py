import os
from pathlib import Path
import tempfile
import unittest

from verify_downloaded_purchase import restored_counts


class RestoredCountsTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.volume = self.root / 'volumes/whaledeck-app-portable-host-proof-data'
        self.volume.mkdir(parents=True)
        (self.root / 'verified.json').write_bytes(b'excluded')
        (self.volume / 'verified.json').write_bytes(b'abc')
        (self.volume / 'empty').touch()

    def test_only_root_receipt_excluded_even_with_same_name_in_volume(self):
        self.assertEqual(restored_counts(self.root), dict(files=2, bytes=3, namedVolumes=1))

    def test_additional_or_wrong_volume_rejected(self):
        extra = self.volume.parent / 'unexpected'
        extra.mkdir()
        with self.assertRaises(ValueError):
            restored_counts(self.root)
        extra.rmdir()
        self.volume.rename(extra)
        with self.assertRaises(ValueError):
            restored_counts(self.root)

    def test_links_rejected(self):
        link = self.volume / 'link'
        link.symlink_to(self.root)
        with self.assertRaises(ValueError):
            restored_counts(self.root)
        link.unlink()
        os.link(self.volume / 'verified.json', link)
        with self.assertRaises(ValueError):
            restored_counts(self.root)


class GuestBoundaryTests(unittest.TestCase):
    def test_no_local_docker_on_workstation(self):
        from unittest.mock import patch
        import verify_downloaded_purchase as check
        with patch.object(check.os, 'uname') as uname, patch.object(check.subprocess, 'run') as run:
            uname.return_value.nodename = 'workstation'
            with self.assertRaisesRegex(RuntimeError, 'disposable QA guest'):
                check.verify(None, None, None, None, None)
            run.assert_not_called()

    def test_hostname_alone_is_not_enough(self):
        from unittest.mock import patch
        import verify_downloaded_purchase as check
        with patch.object(check.os, 'uname') as uname, patch.object(check.subprocess, 'run') as run:
            uname.return_value.nodename = 'wd-restore-qa'
            run.return_value.returncode = 1
            with self.assertRaisesRegex(RuntimeError, 'disposable QA guest'):
                check.verify(None, None, None, None, None)
            run.assert_called_once_with(['systemd-detect-virt', '--vm', '--quiet'], check=False)

    def test_bad_download_never_launches_vm(self):
        from unittest.mock import patch
        import purchase_restore_vm as runner
        with patch.object(runner.subprocess, 'run') as run:
            with self.assertRaises(ValueError):
                runner.verify_in_vm(Path('bad.tar'), 'invalid', '', '', '')
            run.assert_not_called()
