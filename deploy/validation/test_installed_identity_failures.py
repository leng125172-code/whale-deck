import json
from pathlib import Path
import subprocess
import sys
import unittest
from unittest.mock import patch

import installed_identity_failures as probe


class IdentityFailures(unittest.TestCase):
    def setUp(self):
        self.row = dict(event=probe.EVENT, timestamp=500.125, status=503, method='post', operation='flow',
                        upstreamStatus='503', seconds=1.002, connectSeconds='0.001', headerSeconds='1.000',
                        responseSeconds='1.001')

    def test_extracts_only_bounded_timings(self):
        raw = b'ignored private-marker\n' + (json.dumps(self.row).encode() + b'\n') * 199
        summary = probe.summarize(raw, 499, 501)
        self.assertTrue(summary['tailLimitReached'])
        self.assertEqual(199, summary['flowPosts'])
        self.assertEqual(6, len(summary['recent']))
        self.assertNotIn('private-marker', json.dumps(summary))
        self.assertEqual(dict(operation='flow', method='post', status=503, upstream=503, timeMs=500125,
                              headerMs=1000, connectMs=1, responseMs=1001, totalMs=1002), summary['recent'][0])

    def test_refuses_malformed_or_unexpected_values(self):
        for field, value in [('operation','private-marker'),('timestamp', 12),('seconds',float('nan')),
                             ('connectSeconds','10'),('upstreamStatus','503, 200'),('status',200),
                             ('method','private-marker'),('headers','private-marker'),('responseSeconds','-1.000')]:
            with self.subTest(field=field), self.assertRaises(ValueError):
                probe.summarize(json.dumps({**self.row,field:value}).encode(), 499, 501)
        for raw in [b'x'*(probe.MAX_BYTES+1), b'opaque\n'*201,
                    json.dumps(self.row).replace('{','{"method":"post",').encode()]:
            with self.assertRaises(ValueError):
                probe.summarize(raw, 499, 501)

    def test_command_timeout_overflow_and_nonzero_exit_never_return_partial_data(self):
        self.assertEqual(b'123\n', probe.bounded([sys.executable,'-c','print(123)'], 4))
        for code in ('print(1234)', 'print(123);exit(1)', 'import time;time.sleep(3)'):
            with self.assertRaises((ValueError, subprocess.TimeoutExpired)):
                probe.bounded([sys.executable,'-c',code], 4, timeout=0.4)

    def test_acceptance_requires_both_boot_reports_and_no_dropped_or_failed_requests(self):
        def line(raw, start):
            return probe.PREFIX + json.dumps(probe.summarize(raw, start, start + 2)) + '\n'
        first, second = line(b'', 499), line(b'', 510)
        reboot = 'WHALEDECK_PORTABLE_UI_REBOOT_REQUEST\n'
        cleanup = 'WHALEDECK_PORTABLE_UI_CLEANUP_PASS\n'
        log = first + reboot + second + cleanup
        self.assertEqual(2, len(probe.verify_guest_log(log)))
        for invalid in (first, second, first + log, log + 'WHALEDECK_IDENTITY_ERRORS_UNAVAILABLE',
                        first + second + reboot + cleanup, log.replace(first, second),
                        log.replace(first, line(json.dumps(self.row).encode(),499)),
                        log.replace(first, line(b'x\n'*200,499))):
            with self.assertRaises(ValueError):
                probe.verify_guest_log(invalid)

    def test_wrong_environment_cannot_request_docker_logs(self):
        with patch.object(probe,'bounded') as command, patch.object(probe.os,'geteuid',return_value=0), \
                patch.object(sys,'argv',['probe']):
            with self.assertRaises(ValueError):
                probe.collect()
            command.assert_not_called()

    def test_binds_container_and_revision(self):
        sha = 'a'*40
        cid = 'b'*64
        for reported in [sha, 'c'*40]:
            with patch.object(probe, 'MEDIA', Path(probe.__file__).parent), \
                    patch.object(probe.os, 'geteuid', return_value=0), patch.object(sys,'argv',['probe']), \
                    patch.object(Path,'read_text',side_effect=['\n'.join([sha]*3),'300.0 100.0']), \
                    patch.object(probe,'bounded',side_effect=[b'kvm',(cid+' '+reported).encode(),b'']) as command:
                if reported == sha:
                    self.assertEqual(0,probe.collect()['count'])
                    self.assertEqual(['--tail','200',cid], command.call_args.args[0][-3:])
                else:
                    with self.assertRaises(ValueError):
                        probe.collect()
                    self.assertEqual(2, command.call_count)

    def test_no_new_guest_actions_and_rejects_template_drift(self):
        helper = """#!/usr/bin/env bash
set -Eeuo pipefail
[[ $EUID -eq 0 && $# == 1 ]] || exit 2
media=/mnt/wd-tavern-proof
case "$1" in
 purchase-reboot)
   true ;;
 finish)
   true ;;
 *) exit 2 ;;
esac
"""
        result = probe.attach(helper)
        self.assertEqual(2, result.count('installed_identity_failures.py'))
        self.assertEqual(helper, ''.join(line for line in result.splitlines(True) if 'installed_identity_failures' not in line))
        subprocess.run(['bash','-n'], input=result, text=True, check=True)
        for wrong in [result, helper.replace('finish)','other)'),helper.replace('$EUID','$UID')]:
            with self.assertRaises(ValueError):
                probe.attach(wrong)


if __name__ == '__main__':
    unittest.main()
