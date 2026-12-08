#!/usr/bin/env bash
set -Eeuo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
bash_path=$(command -v bash)

# An empty PATH proves the dry-run neither contacts the network nor invokes
# package managers, Docker, sudo, systemd, Git or filesystem mutation utilities.
full=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run)
[[ $full == *'7. Clone/update Whale Deck'* ]]
dependencies=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --dependencies-only)
[[ $dependencies == *'6. Prepare private settings'* && $dependencies != *'7.'* ]]
prepare=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --prepare-only)
[[ $prepare == *'4. Optionally merge'* && $prepare != *'5.'* ]]
if PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --install-root / >/dev/null 2>&1; then
  echo 'FAIL: broad root directory accepted' >&2; exit 1
fi
if PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --configure-mirror invalid >/dev/null 2>&1; then
  echo 'FAIL: invalid mirror option accepted' >&2; exit 1
fi
printf -v digest '%064d' 0
verification=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --verify-release unneeded.tar --release-sha256 "$digest")
[[ $verification == *'Verify the local release archive checksum'* && $verification != *'Configure'* ]]
if PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --verify-release unneeded.tar >/dev/null 2>&1; then
  echo 'FAIL: release verification accepted without a checksum' >&2; exit 1
fi
python3 -B "$root/tests/test_install_release.py"
echo 'Installer CLI checks passed; no system operations executed.'
