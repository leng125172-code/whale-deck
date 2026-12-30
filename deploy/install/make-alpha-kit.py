#!/usr/bin/env python3
"""Bind the two Alpha launchers to a specific verified installer and release."""
import argparse
from contextlib import ExitStack
import hashlib
import json
from pathlib import Path
import re
import subprocess

VERSION = 'v0.1.0-alpha'
ARCHIVE = 'release.tar'
INSTALLER = 'whaledeck-install.sh'


def digest(path):
    if path.is_symlink() or not path.is_file():
        raise ValueError(f'Expected regular file: {path.name}')
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def launcher(mode, package_hash, installer_hash):
    if mode not in ('online', 'offline', 'upgrade'):
        raise ValueError('Unknown installation mode')
    if not all(re.fullmatch('[0-9a-f]{64}', value) for value in (package_hash, installer_hash)):
        raise ValueError('Invalid SHA256')
    prefix = f'''#!/usr/bin/env bash
# Whale Deck {VERSION} / Ubuntu Server 26.04 amd64
set -euo pipefail
umask 077
cd -- "$(dirname -- "${{BASH_SOURCE[0]}}")"
archive_hash={package_hash}
installer_hash={installer_hash}
[[ -f whaledeck-install.sh && ! -L whaledeck-install.sh ]] || exit 2
printf '%s  whaledeck-install.sh\\n' "$installer_hash" | sha256sum --check --status || {{
  echo '安装器校验失败，请重新获取本版本文件。' >&2
  exit 2
}}
interaction=(--non-interactive)
if [[ ${{1:-}} == --review-parent-mounts ]]; then
  interaction=(--review-parent-mounts)
  shift
fi
'''
    if mode == 'upgrade':
        return prefix + '''storage=()
if [[ ${1:-} == --initialize-existing-storage ]]; then
  storage=(--initialize-existing-storage)
  shift
fi
[[ $# == 0 && -f release.tar && ! -L release.tar ]] || {
  echo '将同版本 release.tar 放在脚本旁，再运行 bash upgrade.sh。' >&2
  exit 2
}
exec bash ./whaledeck-install.sh --upgrade --offline "$PWD/release.tar" --release-sha256 "$archive_hash" "${interaction[@]}" "${storage[@]}"
'''
    if mode == 'online':
        source = '''[[ ${1:-} =~ ^https://[^/?#[:space:]@]+/[^[:space:]]+$ ]] || {
  echo '用法：bash install-online.sh HTTPS安装包地址 面板主机名或IP [外部主机名或IP]' >&2
  exit 2
}
source_args=(--online "$1")
shift
'''
    else:
        source = '''[[ -f release.tar && ! -L release.tar ]] || {
  echo '请将 release.tar 和离线脚本放在同一目录。' >&2
  exit 2
}
source_args=(--offline "$PWD/release.tar")
'''
    return prefix + source + '''[[ $# == 1 || $# == 2 ]] || {
  echo '需要面板主机名或 IP，可再指定外部主机名或 IP。' >&2
  exit 2
}
for address in "$@"; do
  [[ -n $address && $address != -* && ! $address =~ [[:space:]/@] ]] || exit 2
done
addresses=(--host "$1")
if [[ $# == 2 ]]; then addresses+=(--external-host "$2"); fi
exec bash ./whaledeck-install.sh "${source_args[@]}" --release-sha256 "$archive_hash" \\
  "${interaction[@]}" --resource-profile compact "${addresses[@]}"
'''


def build(folder, source, database):
    installer_hash = digest(folder / INSTALLER)
    archive_hash = digest(folder / ARCHIVE)
    checksum = folder / 'release.sha256'
    if checksum.is_symlink() or not checksum.is_file() or checksum.read_text().strip() != archive_hash:
        raise ValueError('Archive checksum mismatch')
    verified = json.loads(subprocess.check_output(
        ['bash', INSTALLER, '--verify-release', ARCHIVE, '--release-sha256', archive_hash], cwd=folder))
    expected = dict(distribution='ubuntu', version='26.04', architecture='amd64')
    if (verified['source'] != source or verified['database'] != database or
            verified['platform'] != expected or type(verified['verifiedFiles']) is not int or
            verified['verifiedFiles'] <= 0 or digest(folder / INSTALLER) != installer_hash):
        raise ValueError('Unexpected source, platform or database revision')
    # Publish the checksum list last. Remove only files created by this run.
    with ExitStack() as rollback:
        def create(path):
            stream = path.open('x')
            rollback.callback(path.unlink, missing_ok=True)
            return stream

        files = [INSTALLER, ARCHIVE, 'release.sha256']
        for mode in ('online', 'offline', 'upgrade'):
            name = 'upgrade.sh' if mode == 'upgrade' else f'install-{mode}.sh'
            target = folder / name
            with create(target) as f:
                f.write(launcher(mode, archive_hash, installer_hash))
            target.chmod(0o755)
            subprocess.run(['bash', '-n', target], check=True)
            files.append(name)
        with create(folder / 'VERSION.json') as f:
            json.dump(dict(version=VERSION, **verified), f, indent=2)
            f.write('\n')
        with create(folder / 'SHA256SUMS') as f:
            for name in [*files, 'VERSION.json']:
                print(archive_hash if name == ARCHIVE else digest(folder/name), name, sep='  ', file=f)
        rollback.pop_all()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path)
    parser.add_argument('--source', required=True)
    parser.add_argument('--database', required=True)
    args = parser.parse_args()
    build(args.folder.resolve(), args.source, args.database)
