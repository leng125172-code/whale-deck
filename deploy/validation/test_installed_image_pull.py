import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import installed_image_pull as pull


class PullFixtureTests(unittest.TestCase):
    def test_guest_check_precedes_docker_and_file_changes(self):
        with patch.dict(pull.fixture, require_guest=self.reject), patch.object(pull, 'docker') as docker:
            for operation in (pull.prepare, pull.probe):
                with self.assertRaisesRegex(RuntimeError, 'not guest'):
                    operation()
            docker.assert_not_called()

    @staticmethod
    def reject():
        raise RuntimeError('not guest')

    def test_existing_mirror_rejected(self):
        with patch.dict(pull.fixture, require_guest=lambda: None), patch.object(
                pull, 'mirrors', return_value=['https://example.org']), patch.object(pull.subprocess, 'run') as run:
            with self.assertRaises(RuntimeError):
                pull.prepare()
            with self.assertRaises(RuntimeError):
                pull.probe()
            run.assert_not_called()

    def test_only_matching_local_tag_and_inspect_id_are_accepted(self):
        image = 'sha256:' + 'a' * 64
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / 'image-id').write_text(image)
            with patch.dict(pull.fixture, ROOT=root, require_guest=lambda: None, local_image=lambda: image,
                            fetch=lambda _: b'fixture', verify_manifest=lambda _: {'digest': 'fixture'}), \
                    patch.object(pull, 'mirrors', return_value=[pull.MIRROR]), patch.object(pull, 'docker') as docker:
                docker.side_effect = ['', image, image, 'wrong', image, 'wrong']
                self.assertIsNone(pull.probe()['imageId'])
                self.assertEqual(pull.probe()['imageId'], image)
                for _ in range(2):
                    with self.assertRaisesRegex(RuntimeError, 'Unexpected pulled image'):
                        pull.probe()
