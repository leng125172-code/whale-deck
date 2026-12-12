#!/usr/bin/env bash
set -Eeuo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
bash_path=$(command -v bash)

# An empty PATH proves the dry-run neither contacts the network nor invokes
# package managers, Docker, sudo, systemd, Git or filesystem mutation utilities.
full=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run)
[[ $full == *'7. Validate Whale Deck settings'* && $full == *'check the immutable source layout declaration.'* ]]
dependencies=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --dependencies-only)
[[ $dependencies == *'6. Prepare private settings'* && $dependencies != *'7.'* ]]
prepare=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --prepare-only)
[[ $prepare == *'4. Optionally merge'* && $prepare != *'5.'* ]]
compact=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --resource-profile compact)
[[ $compact == *'Resource profile: compact; existing private settings must agree.'* ]]
if PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --resource-profile unknown >/dev/null 2>&1; then
  echo 'FAIL: unknown resource profile accepted' >&2; exit 1
fi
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
offline=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --offline unneeded.tar --release-sha256 "$digest")
online=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --online https://example.test/release.tar --release-sha256 "$digest")
storage_preflight='Read-only storage preflight: preserve registration/private paths, attest mounts and combine reserves on shared filesystems.'
preflight="$storage_preflight"$'\n''Acquire the installer lock and check the workstation storage.'
[[ $offline == "$preflight"$'\n'*'start the bundled images.' && $offline != *'Download'* ]]
[[ $online == "$preflight"$'\nDownload the HTTPS release archive.\n'"${offline#*workstation storage.$'\n'}" ]]
upgrade=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --offline unneeded.tar --release-sha256 "$digest" --upgrade)
[[ $upgrade == *'verify offline fast-forward ancestry'* ]]
if PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --upgrade >/dev/null 2>&1; then
  echo 'FAIL: release upgrade accepted without release media' >&2; exit 1
fi
if PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --offline unneeded.tar --release-sha256 "$digest" --upgrade --dependencies-only >/dev/null 2>&1; then
  echo 'FAIL: release upgrade accepted as a dependency-only operation' >&2; exit 1
fi
release_prepare=$(PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --offline unneeded.tar --release-sha256 "$digest" --prepare-only)
[[ $release_prepare == *'Install prerequisite packages'* && $release_prepare != *'Restore'* ]]
for url in http://example.test/release.tar https://user@example.test/release.tar; do
  if PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --online "$url" --release-sha256 "$digest" >/dev/null 2>&1; then
    echo 'FAIL: invalid online release URL accepted' >&2; exit 1
  fi
done
if PATH=/nonexistent "$bash_path" "$root/install.sh" --dry-run --online https://example.test/release.tar --offline unneeded.tar --release-sha256 "$digest" >/dev/null 2>&1; then
  echo 'FAIL: simultaneous online and offline modes accepted' >&2; exit 1
fi
python3 -B "$root/tests/test_install_release.py"
echo 'Installer CLI checks passed; no system operations executed.'
