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
