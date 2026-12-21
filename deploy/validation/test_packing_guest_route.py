from pathlib import Path
import subprocess
import tempfile
import unittest

from validate_packing_guest_route import HELPER, prepare_online_route, validate_route


COMMAND = '''#!/usr/bin/env bash
set -Eeuo pipefail
case "${SSH_ORIGINAL_COMMAND:-}" in
 website-republished|website-postboot|website-examples|website-published)
 exec sudo -n /usr/local/libexec/wd-tavern-proof-helper "$SSH_ORIGINAL_COMMAND" ;;
 *) exit 64 ;;
esac
'''
SETUP = f"""systemd-detect-virt --vm >/dev/null
printf '%s\\n' 'wd-tavern-qa ALL=(root) NOPASSWD: {HELPER} website-republished, {HELPER} website-postboot, {HELPER} website-examples, {HELPER} website-published' > /etc/sudoers.d/wd-tavern-proof
visudo -c -f /etc/sudoers.d/wd-tavern-proof >/dev/null
"""
HANDLER = '''[[ $EUID -eq 0 && $# == 1 ]] || exit 2
media=/mnt/wd-tavern-proof
 website-examples) exec /usr/bin/python3 -B -I "$media/installed_website_business.py" examples ;;
'''


class GuestRouteTests(unittest.TestCase):
    def test_prepare_only_adds_the_missing_guest_action_once(self):
        before = COMMAND.replace('|website-examples', '')
        rules = SETUP.replace(', ' + HELPER + ' website-examples', '')
        self.assertEqual(prepare_online_route(before, rules, HANDLER), (COMMAND, SETUP))
        self.assertEqual(prepare_online_route(COMMAND, SETUP, HANDLER), (COMMAND, SETUP))
        with self.assertRaises(ValueError):
            prepare_online_route(before, SETUP, HANDLER)
        with self.assertRaises(ValueError):
            prepare_online_route(before, rules, '')

    def test_missing_or_changed_command_is_rejected_before_boot(self):
        for command in (COMMAND.replace('|website-examples', ''),
                        COMMAND.replace('website-examples', 'website-examples|website-examples'),
                        COMMAND.replace('website-examples', 'website-*'), COMMAND.replace('exit 64', 'exit 0')):
            with self.assertRaisesRegex(ValueError, 'PACKING_DISPATCH'):
                validate_route(command, SETUP, HANDLER)

    def test_missing_or_broad_guest_permission_is_rejected(self):
        for setup in (SETUP.replace(', ' + HELPER + ' website-examples', ''),
                      SETUP.replace('website-examples', '*'),
                      SETUP.replace('website-postboot', '*'),
                      SETUP.replace('website-postboot', 'website-other'),
                      SETUP.replace('systemd-detect-virt', 'echo'), SETUP.replace('visudo', 'echo')):
            with self.assertRaisesRegex(ValueError, 'PACKING_GUEST_'):
                validate_route(COMMAND, setup, HANDLER)

    def test_only_the_expected_handler_may_run(self):
        for handler in (HANDLER.replace(' examples ;;', ' postboot ;;'),
                        HANDLER.replace(' -I ', ' '), HANDLER.replace('$# == 1', '$# >= 1')):
            with self.assertRaisesRegex(ValueError, 'PACKING_GUEST_HANDLER'):
                validate_route(COMMAND, SETUP, handler)

    def test_dispatch_exact_argument_without_privilege(self):
        validate_route(COMMAND, SETUP, HANDLER)
        with tempfile.TemporaryDirectory() as folder:
            # No system tools on PATH. The stub only prints the requested argument vector.
            stub = Path(folder) / 'sudo'
            stub.write_text('#!/bin/bash\nprintf "%s\\n" "$@"\n')
            stub.chmod(0o700)
            for verb in ('website-examples', 'website-examples extra', 'website-example', '', 'website-examples;'):
                result = subprocess.run(['/bin/bash', '-c', COMMAND], capture_output=True, text=True,
                                        env={'PATH': folder, 'SSH_ORIGINAL_COMMAND': verb}, timeout=5)
                if verb == 'website-examples':
                    self.assertEqual(result.returncode, 0)
                    self.assertEqual(result.stdout.splitlines(), ['-n', HELPER, verb])
                else:
                    self.assertEqual(result.returncode, 64)
                    self.assertFalse(result.stdout)
