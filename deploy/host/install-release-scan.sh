#!/usr/bin/env bash
set -Eeuo pipefail

[[ $EUID -eq 0 ]] || exit 1
source_dir=$(cd "$(dirname "$0")" && pwd)
id whaledeck-release-scan >/dev/null 2>&1 ||
  useradd --system --user-group --home-dir /nonexistent --shell /usr/sbin/nologin whaledeck-release-scan
[[ $(id -u whaledeck-release-scan) -gt 0 && $(id -nG whaledeck-release-scan) == whaledeck-release-scan ]] ||
  { echo 'Unsafe release scan service identity.' >&2; exit 1; }
for directory in /var/lib/whaledeck-release-audit-inputs /var/lib/whaledeck-release-audit-inputs/releases \
    /var/lib/whaledeck-release-audit-inputs/exceptions \
    /var/lib/whaledeck-release-audit-inputs/grype-db /var/lib/whaledeck-release-audit-inputs/grype-db/6 \
    /var/lib/whaledeck-release-scan /var/lib/whaledeck-release-scan/records /var/lib/whaledeck-release-scan/requests \
    /var/lib/whaledeck-release-scan/work /opt/whaledeck-release-scan /opt/whaledeck-release-scan/deploy \
    /opt/whaledeck-release-scan/deploy/{host,install,security}; do
  [[ ! -L $directory ]] || { echo 'A release scan directory must not be a symlink.' >&2; exit 1; }
done

install -d -o root -g whaledeck-release-scan -m 0750 /var/lib/whaledeck-release-audit-inputs /var/lib/whaledeck-release-audit-inputs/releases \
  /var/lib/whaledeck-release-audit-inputs/grype-db /var/lib/whaledeck-release-audit-inputs/grype-db/6 \
  /var/lib/whaledeck-release-scan /var/lib/whaledeck-release-scan/requests /var/lib/whaledeck-release-scan/work
install -d -o root -g root -m 0700 /var/lib/whaledeck-release-scan/records
install -d -o root -g root -m 0700 /var/lib/whaledeck-release-audit-inputs/exceptions
install -d -o root -g root -m 0755 /opt/whaledeck-release-scan /opt/whaledeck-release-scan/deploy \
  /opt/whaledeck-release-scan/deploy/{host,install,security} /usr/local/libexec
install -o root -g root -m 0755 "$source_dir/whaledeck-release-scan" /opt/whaledeck-release-scan/scan
for source in security/release-sbom.py install/verify-release.py host/whaledeck-development-images.py; do
  install -o root -g root -m 0644 "$source_dir/../$source" "/opt/whaledeck-release-scan/deploy/$source"
done
install -o root -g root -m 0750 "$source_dir/whaledeck-release-scan-control.py" /usr/local/libexec/whaledeck-release-scan-control.py
install -o root -g root -m 0644 "$source_dir/whaledeck-release-scan@.service" /etc/systemd/system/whaledeck-release-scan@.service
