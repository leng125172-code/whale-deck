"""Check the owned online QA guest's fixed packing probe before starting the VM."""
from pathlib import Path
import re
import sys

COMMAND = 'website-examples'
HELPER = '/usr/local/libexec/wd-tavern-proof-helper'


def require(condition, code):
    if not condition:
        raise ValueError(code)


def validate_route(command, setup, helper):
    dispatch = re.fullmatch(
        r'#!/usr/bin/env bash\nset -Eeuo pipefail\ncase "\$\{SSH_ORIGINAL_COMMAND:-\}" in\n'
        r' ([a-z0-9|-]+)\)\n exec sudo -n ' + re.escape(HELPER) +
        r' "\$SSH_ORIGINAL_COMMAND" ;;\n \*\) exit 64 ;;\nesac\n?', command)
    require(dispatch is not None, 'PACKING_DISPATCH_INVALID')
    verbs = dispatch[1].split('|')
    require(verbs.count(COMMAND) == 1, 'PACKING_DISPATCH_MISSING_OR_DUPLICATE')

    require('systemd-detect-virt --vm >/dev/null' in setup.splitlines(), 'PACKING_GUEST_VM_REQUIRED')
    rules = [line for line in setup.splitlines() if 'wd-tavern-qa ALL=' in line]
    require(len(rules) == 1, 'PACKING_GUEST_RULE_COUNT')
    rule = re.fullmatch(r"printf '%s\\n' 'wd-tavern-qa ALL=\(root\) NOPASSWD: ([^']+)' > /etc/sudoers.d/wd-tavern-proof", rules[0])
    require(rule is not None, 'PACKING_GUEST_RULE_INVALID')
    entries = rule[1].split(', ')
    require(entries.count(HELPER + ' ' + COMMAND) == 1, 'PACKING_GUEST_ACTION_MISSING_OR_DUPLICATE')
    require(all(re.fullmatch(re.escape(HELPER) + r' [a-z0-9-]+', entry) for entry in entries),
            'PACKING_GUEST_ACTION_NOT_LITERAL')
    require(len(set(verbs)) == len(verbs) and len(set(entries)) == len(entries)
            and all(HELPER + ' ' + verb in entries for verb in verbs), 'PACKING_GUEST_ACTION_MISMATCH')
    require('visudo -c -f /etc/sudoers.d/wd-tavern-proof >/dev/null' in setup.splitlines(), 'PACKING_GUEST_POLICY_UNCHECKED')
    expected = ' website-examples) exec /usr/bin/python3 -B -I "$media/installed_website_business.py" examples ;;'
    require(helper.count(COMMAND) == 1 and expected in helper.splitlines(), 'PACKING_GUEST_HANDLER_INVALID')
    require('[[ $EUID -eq 0 && $# == 1 ]] || exit 2' in helper.splitlines()
            and 'media=/mnt/wd-tavern-proof' in helper.splitlines(), 'PACKING_GUEST_HANDLER_SCOPE')


def prepare_online_route(command, setup, helper):
    """Render the two missing entries in memory for an isolated QA image only."""
    if COMMAND in command or COMMAND in setup:
        validate_route(command, setup, helper)
        return command, setup
    anchor = '|website-postboot|'
    rule = HELPER + ' website-postboot, '
    require(command.count(anchor) == setup.count(rule) == 1, 'PACKING_GUEST_TEMPLATE_CHANGED')
    command = command.replace(anchor, anchor + COMMAND + '|')
    setup = setup.replace(rule, rule + HELPER + ' ' + COMMAND + ', ')
    validate_route(command, setup, helper)
    return command, setup


def validate_media(directory):
    validate_route(*(directory.joinpath(name).read_text() for name in
                     ('proof-command.sh', 'prepare.sh', 'proof-helper.sh')))


if __name__ == '__main__':
    if len(sys.argv) != 2:
        raise SystemExit('Usage: validate_packing_guest_route.py ONLINE_GUEST_MEDIA')
    validate_media(Path(sys.argv[1]))
