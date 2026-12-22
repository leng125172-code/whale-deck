import gzip
from hashlib import sha256
import io
import json
import tarfile
import unittest
from unittest.mock import patch

import installed_image_push as fixture


def manifest(body):
    return json.dumps({'schemaVersion': 2, 'layers': [
        {'digest': 'sha256:' + sha256(body).hexdigest(), 'size': len(body)}
    ]}).encode()


class PushFixtureTests(unittest.TestCase):
    def test_fixed_layer_matches_file_and_registry_manifest(self):
        body = gzip.compress(fixture.archive())
        data = manifest(body)
        with patch.object(fixture, 'fetch', return_value=body) as fetch:
            result = fixture.verify_manifest(data)
        fetch.assert_called_once_with('blobs/sha256:' + sha256(body).hexdigest())
        self.assertEqual(result, {
            'digest': 'sha256:' + sha256(data).hexdigest(),
            'layerDigest': 'sha256:' + sha256(body).hexdigest(),
            'fileSha256': sha256(fixture.CONTENT).hexdigest(),
        })

    def test_wrong_digest_extra_layers_and_extra_files_are_rejected(self):
        body = fixture.archive()
        two = json.loads(manifest(body))
        two['layers'] *= 2
        extra = io.BytesIO(body)
        with tarfile.open(fileobj=extra, mode='a') as tar:
            tar.addfile(tarfile.TarInfo('another'))
        for raw, layer in [(manifest(body), body[:-1] + b'x'), (json.dumps(two), body),
                           (manifest(extra.getvalue()), extra.getvalue())]:
            with patch.object(fixture, 'fetch', return_value=layer), self.assertRaises(RuntimeError):
                fixture.verify_manifest(raw)

    def test_wrong_file_content_even_with_matching_layer_digest(self):
        with patch.object(fixture, 'CONTENT', b'x' * len(fixture.CONTENT)):
            layer = fixture.archive()
        with patch.object(fixture, 'fetch', return_value=layer), self.assertRaises(RuntimeError):
            fixture.verify_manifest(manifest(layer))

    def test_only_known_missing_manifest_is_accepted_and_redirects_are_not_followed(self):
        with patch.object(fixture, 'HTTPConnection') as connect:
            connection = connect.return_value
            response = connection.getresponse.return_value
            response.status = 404
            response.read.return_value = b'{"errors":[{"code":"NAME_UNKNOWN"}]}'
            self.assertIsNone(fixture.fetch('manifests/verified'))
            connect.assert_called_once_with('127.0.0.1', 5000, timeout=8)
            for response.status, code in [(404, 'DENIED'), (302, 'NAME_UNKNOWN'), (401, 'NAME_UNKNOWN')]:
                response.read.return_value = json.dumps({'errors': [{'code': code}]}).encode()
                with self.assertRaises(RuntimeError):
                    fixture.fetch('manifests/verified')
            self.assertEqual(connection.close.call_count, 4)

    def test_install_and_probe_require_disposable_guest(self):
        with patch.object(fixture.os, 'geteuid', return_value=0), \
                patch.object(fixture.Path, 'read_text', return_value='other'), \
                patch.object(fixture.subprocess, 'run') as run:
            for command in (fixture.install, fixture.probe):
                with self.assertRaises(RuntimeError):
                    command()
            run.assert_not_called()
