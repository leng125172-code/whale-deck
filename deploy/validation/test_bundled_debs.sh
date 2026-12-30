#!/usr/bin/env bash
set -euo pipefail
source "$(dirname "$0")/../install/release-install.sh"
release_work=$(mktemp -d)
trap 'rm -rf -- "$release_work"' EXIT
release_directory=$release_work
mkdir "$release_directory/packages"
touch "$release_directory/packages/"{equal,missing,newer,older}.deb
log() { :; }
fail() { echo "$*" >&2; exit 1; }
dpkg-deb() {
  case "$3" in
    Package) basename "$2" .deb ;;
    Architecture) echo amd64 ;;
    Version) echo '1:2.10-1' ;;
  esac
}
dpkg-query() {
  case "$3" in
    missing:amd64) return 1 ;;
    older:amd64) echo 'installed 1:2.9-1' ;;
    newer:amd64) echo 'installed 2:1-1' ;;
    equal:amd64) echo 'installed 1:2.10-1' ;;
    *) return 2 ;;
  esac
}
apt-get() {
  [[ " $* " == *" --no-remove "* && " $* " != *" --allow-downgrades "* ]]
  while [[ $1 != install ]]; do shift; done
  shift
  [[ $# == 2 && $1 == "$release_directory/packages/missing.deb" && $2 == "$release_directory/packages/older.deb" ]]
  called=yes
}
called=no
install_bundled_debs
[[ $called == yes ]]
rm "$release_directory/packages/"{missing,older}.deb
called=no
install_bundled_debs
[[ $called == no ]]
