import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import installed_image_cleanup as fixture


class CleanupTests(unittest.TestCase):
    def test_only_in_disposable_machine(self):
        for uid, serial, vm in [(1, 'wd-cleanup-image-qa', 'kvm'), (0, 'other', 'kvm'),
                                (0, 'wd-cleanup-image-qa', 'none')]:
            with patch.object(fixture.os, 'geteuid', return_value=uid), \
                    patch.object(Path, 'read_text', return_value=serial), \
                    patch.object(fixture.subprocess, 'check_output', return_value=vm), \
                    patch.object(fixture, 'seed') as seed:
                with self.assertRaisesRegex(RuntimeError, 'disposable'):
                    fixture.main(['--install'])
                seed.assert_not_called()

    def test_probe_rejects_collateral_changes(self):
        ids = dict(candidate='a', marked='b', referenced='c')
        with tempfile.TemporaryDirectory() as tmp, patch.object(fixture, 'STATE', Path(tmp) / 'proof'):
            fixture.STATE.write_text(json.dumps(dict(ids=ids, baseline=fixture.fingerprint(['old']))))
            with patch.object(fixture, 'docker', return_value='c false'), \
                    patch.object(fixture, 'inventory', return_value={'b', 'c', 'old'}) as inventory, \
                    patch('builtins.print') as output:
                fixture.probe()
                self.assertFalse(json.loads(output.call_args.args[0])['present'])
                for changed in [{'b', 'c'}, {'b', 'old'}, {'c', 'old'}, {'b', 'c', 'old', 'new'}]:
                    inventory.return_value = changed
                    with self.assertRaises(RuntimeError):
                        fixture.probe()
