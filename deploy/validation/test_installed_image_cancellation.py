import io
import tarfile
import unittest
from unittest.mock import patch

import installed_image_cancellation as fixture


class CancellationTests(unittest.TestCase):
    def test_known_runtime_only(self):
        with patch.object(fixture.subprocess, 'check_output', return_value='libc => /lib/libc.so (0x1)'), \
                patch.object(fixture.Path, 'resolve', return_value=fixture.Path('/usr/lib/libc.so')), \
                patch.object(fixture.Path, 'read_bytes', return_value=b'fixture'):
            data = fixture.archive()
            self.assertEqual(data, fixture.archive())
        with tarfile.open(fileobj=io.BytesIO(data)) as tar:
            self.assertEqual(tar.getnames(), ['Dockerfile', 'rootfs/usr/bin/sleep', 'rootfs/lib/libc.so'])
            self.assertEqual(tar.extractfile('Dockerfile').read(),
                             b'FROM scratch\nCOPY rootfs /\nRUN ["/usr/bin/sleep", "91"]\n')
            self.assertEqual(tar.getmember('rootfs/usr/bin/sleep').mode, 0o755)
            self.assertTrue(all(entry.isfile() for entry in tar))

    def test_bad_dependencies(self):
        for output in ('not found', '/etc/passwd', '/usr/lib/../bin/true'):
            with patch.object(fixture.subprocess, 'check_output', return_value=output), \
                    self.assertRaises(RuntimeError):
                fixture.archive()

    def test_reject_other_hosts(self):
        for method in (fixture.install, fixture.probe):
            with patch.object(fixture.os, 'geteuid', return_value=0), \
                    patch.object(fixture.Path, 'read_text', return_value='wd-installed-image-qa'), \
                    patch.object(fixture.subprocess, 'check_output') as command, \
                    self.assertRaisesRegex(RuntimeError, 'disposable'):
                method()
            command.assert_not_called()
