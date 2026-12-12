#!/usr/bin/env python3
"""Write the portable Whale Deck installer to stdout."""

import hashlib
from pathlib import Path
import sys


ROOT = Path(__file__).resolve().parents[2]
COMPONENTS = ('install.sh', 'deploy/install/release-install.sh', 'deploy/install/verify-release.py', 'deploy/install/instance-addresses.py', 'deploy/host/whaledeck-repository-paths.py', 'deploy/host/whaledeck-managed-paths.py', 'deploy/host/whaledeck-layout-compatibility.py', 'deploy/install/storage-plan.py', 'deploy/install/database-storage-reader.py', 'deploy/install/database-storage-reader.json', 'deploy/install/validate-host.py', 'deploy/install/resource-plan.py', 'deploy/install/database-resource-reader.py', 'deploy/install/resource-profiles.json', 'deploy/install/resource-profile-support.json')


def main():
    files = [(name, (ROOT / name).read_bytes()) for name in COMPONENTS]
    output = sys.stdout.buffer
    output.write(b'''#!/usr/bin/env bash
# Generated from Whale Deck's committed installer sources.
set -Eeuo pipefail
umask 077

installer_files=$(mktemp -d /var/tmp/whaledeck-launcher.XXXXXXXX)
cleanup() {
  for file in install.sh deploy/install/release-install.sh deploy/install/verify-release.py deploy/install/instance-addresses.py deploy/host/whaledeck-repository-paths.py deploy/host/whaledeck-managed-paths.py deploy/host/whaledeck-layout-compatibility.py deploy/install/storage-plan.py deploy/install/database-storage-reader.py deploy/install/database-storage-reader.json deploy/install/validate-host.py deploy/install/resource-plan.py deploy/install/database-resource-reader.py deploy/install/resource-profiles.json deploy/install/resource-profile-support.json; do
    if [[ -f $installer_files/$file ]]; then unlink "$installer_files/$file"; fi
  done
  for directory in deploy/install deploy/host deploy; do
    if [[ -d $installer_files/$directory ]]; then rmdir "$installer_files/$directory"; fi
  done
  rmdir "$installer_files"
}
trap cleanup EXIT
install -d -m 0700 "$installer_files/deploy/install" "$installer_files/deploy/host"

''')
    for name, contents in files:
        end = f'WHALEDECK_FILE_{hashlib.sha256(contents).hexdigest()}'.encode('ascii')
        if not contents.endswith(b'\n') or end in contents.splitlines():
            raise ValueError(f'Cannot embed installer component {name}')
        output.write(f'cat > "$installer_files/{name}" <<\''.encode('ascii'))
        output.write(end + b"'\n" + contents + end + b'\n\n')
    output.write(b'bash "$installer_files/install.sh" "$@"\n')


if __name__ == '__main__':
    main()
