"""Report only known test locations and failure categories from private ACME logs."""
import json
from pathlib import Path
import re
import sys

FRAMES = re.compile(
    rb'[/\\](NativeWebsite(?:Acme(?:Storage)?|Http01)Tests|WebsiteHttpTests\.Http01)'
    rb'\.cs:line ([1-9][0-9]{0,4})\b')
CATEGORIES = {
    'timeout': (b'TimeoutException', b'TaskCanceledException', b'OperationCanceledException'),
    'assertion': (b'Assert.', b'Xunit.Sdk.'),
    'http': (b'HttpRequestException',),
    'rpc': (b'RpcException',),
    'database': (b'PostgresException', b'NpgsqlException', b'DbUpdateException'),
    'crypto': (b'CryptographicException',),
}


def summarize(log):
    frames = {}
    categories = set()
    for line in log.splitlines():
        if b' at ' in line and len(frames) < 8:
            match = FRAMES.search(line)
            if match:
                name, number = match.groups()
                frames[f'{name.decode()}.cs:{int(number)}'] = None
        for category, patterns in CATEGORIES.items():
            if any(token in line for token in patterns):
                categories.add(category)
    return {'locations': list(frames), 'categories': sorted(categories)}


def main(root):
    for suite in ('website-acme', 'website-http01'):
        for lab in root.glob(suite + '.*'):
            log = lab / 'test.log'
            if lab.is_symlink() or log.is_symlink() or not log.is_file() or (lab / 'result.json').exists():
                continue
            with log.open('rb') as stream:
                stream.seek(max(0, stream.seek(0, 2) - 1024 * 1024))
                print(json.dumps({'suite': suite, **summarize(stream.read(1024 * 1024))}))


if __name__ == '__main__':
    main(Path(sys.argv[1]))
