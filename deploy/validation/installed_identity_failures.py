#!/usr/bin/env python3
"""Collect only identity proxy error timings before a disposable QA guest exits."""
import json
import math
import os
from pathlib import Path
import re
import selectors
import subprocess
import sys
import time

MEDIA = Path('/mnt/wd-tavern-proof')
DOCKER = '/usr/bin/docker'
GATEWAY = 'whaledeck-gateway'
EVENT = 'identity_proxy_failure'
PREFIX = 'WHALEDECK_IDENTITY_ERRORS='
MAX_BYTES = 256 * 1024
MAX_ROWS = 200


def require(condition):
    if not condition:
        raise ValueError('IDENTITY_QA_INVALID')


def attach(helper):
    """Add a read-only check to the two existing QA teardown actions only."""
    start = ('#!/usr/bin/env bash\nset -Eeuo pipefail\n[[ $EUID -eq 0 && $# == 1 ]] || exit 2\n'
             'media=/mnt/wd-tavern-proof\ncase "$1" in\n')
    require(helper.startswith(start) and 'installed_identity_failures.py' not in helper)
    for verb in ('purchase-reboot', 'finish'):
        anchor = '\n ' + verb + ')\n'
        require(helper.count(anchor) == 1)
        helper = helper.replace(anchor, anchor +
            '   /usr/bin/python3 -IB "$media/installed_identity_failures.py" >/dev/console 2>/dev/null || '
            "printf 'WHALEDECK_IDENTITY_ERRORS_UNAVAILABLE\\n' >/dev/console || true\n")
    return helper


def unique(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs))
    return result


def milliseconds(value):
    if value == '-':
        return None
    require(isinstance(value, str) and re.fullmatch(r'[0-9]{1,5}[.][0-9]{3}', value))
    return round(float(value) * 1000)


def summarize(raw, since, until):
    require(len(raw) <= MAX_BYTES)
    lines = raw.splitlines()
    require(len(lines) <= MAX_ROWS)
    matches = []
    for line in lines:
        if EVENT.encode() not in line:
            continue
        require(len(line) <= 1024)
        row = json.loads(line, object_pairs_hook=unique)
        require(isinstance(row, dict) and set(row) == {
            'event', 'timestamp', 'operation', 'method', 'status', 'upstreamStatus',
            'seconds', 'connectSeconds', 'headerSeconds', 'responseSeconds'})
        require(row['event'] == EVENT and row['operation'] in ('flow', 'other') and
                row['method'] in ('get', 'post', 'other'))
        require(type(row['status']) is int and 500 <= row['status'] <= 599)
        stamp = row['timestamp']
        require(type(stamp) in (float, int) and math.isfinite(stamp) and since <= stamp <= until + 1)
        seconds = row['seconds']
        require(type(seconds) in (float, int) and 0 <= seconds < 100000)
        upstream = row['upstreamStatus']
        require(isinstance(upstream, str) and re.fullmatch(r'-|[1-5][0-9]{2}', upstream))
        header = milliseconds(row['headerSeconds'])
        matches.append(dict(timeMs=round(stamp * 1000), status=row['status'], method=row['method'],
                            operation=row['operation'], upstream=None if upstream == '-' else int(upstream),
                            headerMs=header, connectMs=milliseconds(row['connectSeconds']),
                            responseMs=milliseconds(row['responseSeconds']), totalMs=round(seconds * 1000)))
    return dict(since=since, until=until, tailLimitReached=len(lines) == MAX_ROWS, count=len(matches),
                flowPosts=sum(r['operation'] == 'flow' and r['method'] == 'post' for r in matches),
                recent=matches[-6:])


def verify_guest_log(log):
    """Require a complete, quiet first boot and second boot for business acceptance."""
    require('WHALEDECK_IDENTITY_ERRORS_UNAVAILABLE' not in log and log.count(PREFIX) == 2)
    reboot = log.index('WHALEDECK_PORTABLE_UI_REBOOT_REQUEST')
    cleanup = log.index('WHALEDECK_PORTABLE_UI_CLEANUP_PASS')
    require(log.index(PREFIX) < reboot < log.rindex(PREFIX) < cleanup)
    result = []
    for line in log.splitlines():
        if PREFIX not in line:
            continue
        row = json.loads(line.split(PREFIX, 1)[1], object_pairs_hook=unique)
        require(isinstance(row, dict) and set(row) == {'since','until','tailLimitReached','count','flowPosts','recent'})
        require(type(row['since']) is int and type(row['until']) is int and 0 < row['since'] <= row['until'])
        require(row['tailLimitReached'] is False and row['recent'] == [] and
                type(row['count']) is int and row['count'] == 0 and
                type(row['flowPosts']) is int and row['flowPosts'] == 0)
        result.append(row)
    require(len(result) == 2 and result[0]['until'] <= result[1]['since'])
    return result


def bounded(command, limit, timeout=8):
    deadline = time.monotonic() + timeout
    with subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as child:
        try:
            data = bytearray()
            with selectors.DefaultSelector() as watcher:
                watcher.register(child.stdout, selectors.EVENT_READ)
                while True:
                    require(watcher.select(max(0, deadline - time.monotonic())))
                    block = os.read(child.stdout.fileno(), min(8192, limit + 1 - len(data)))
                    if not block:
                        break
                    data.extend(block)
                    require(len(data) <= limit)
            require(child.wait(timeout=max(0, deadline - time.monotonic())) == 0)
            return bytes(data)
        finally:
            if child.poll() is None:
                child.kill()


def collect():
    require(os.geteuid() == 0 and len(sys.argv) == 1 and Path(__file__).resolve().parent == MEDIA)
    require(bounded(['/usr/bin/systemd-detect-virt', '--vm'], 64).strip() in (b'kvm', b'qemu'))
    revisions = (MEDIA / 'revisions').read_text().splitlines()
    require(len(revisions) == 3 and re.fullmatch('[a-f0-9]{40}', revisions[1]))
    label = '{{.Id}} {{index .Config.Labels "org.opencontainers.image.revision"}}'
    info = bounded([DOCKER, 'inspect', '--type=container', '--format', label, GATEWAY], 128).decode().split()
    require(len(info) == 2 and re.fullmatch('[a-f0-9]{64}', info[0]) and info[1] == revisions[1])
    now = time.time()
    since = int(now - min(float(Path('/proc/uptime').read_text().split()[0]), 1800))
    logs = bounded([DOCKER, 'logs', '--since', str(since), '--tail', str(MAX_ROWS), info[0]], MAX_BYTES)
    return summarize(logs, since, int(time.time()))


if __name__ == '__main__':
    try:
        payload = collect()
    except (ValueError, OverflowError, OSError, RecursionError, subprocess.SubprocessError):
        raise SystemExit('IDENTITY_QA_UNAVAILABLE') from None
    print(PREFIX + json.dumps(payload, separators=(',', ':')))
