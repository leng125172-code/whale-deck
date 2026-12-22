import hashlib
import io
import tarfile
import unittest
from unittest.mock import patch

import installed_image_build as fixture


class InstalledImageBuildTests(unittest.TestCase):
    def test_context_matches_approved_digest(self):
        data = fixture.archive()
        self.assertEqual(hashlib.sha256(data).hexdigest(),
                         'f5229bdddb25a9a6397631481f31097ec55b31f40c35d05aab05dac4928cd77b')
        with tarfile.open(fileobj=io.BytesIO(data)) as tar:
            self.assertEqual(tar.getnames(), ['Dockerfile', 'payload'])
            self.assertTrue(all(entry.isfile() for entry in tar))
            self.assertEqual(tar.extractfile('Dockerfile').read(), b'FROM scratch\nCOPY payload /payload\n')
            self.assertEqual(tar.extractfile('payload').read(), b'WhaleDeck installed image test\n')

    def test_rejects_wrong_guest_before_writing(self):
        for uid, serial, virt in [(1000, 'wd-installed-image-qa', 'kvm'),
                                  (0, 'unrelated', 'kvm'), (0, 'wd-installed-image-qa', 'none')]:
            with self.subTest(uid=uid, serial=serial, virt=virt), \
                    patch.object(fixture.os, 'geteuid', return_value=uid), \
                    patch.object(fixture.Path, 'read_text', return_value=serial), \
                    patch.object(fixture.subprocess, 'check_output', return_value=virt), \
                    patch.object(fixture.Path, 'mkdir') as mkdir, \
                    patch.object(fixture.subprocess, 'run') as run:
                with self.assertRaisesRegex(RuntimeError, 'disposable'):
                    fixture.install()
                mkdir.assert_not_called()
                run.assert_not_called()


if __name__ == '__main__':
    unittest.main()
