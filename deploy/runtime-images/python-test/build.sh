#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

if [[ $# -ne 2 || ! -d $1/wheels || ! -d $2 ]]; then
  printf 'Usage: bash %s INPUT_DIRECTORY OUTPUT_DIRECTORY\n' "$0" >&2
  exit 2
fi

recipe_dir=$(cd -- "$(dirname -- "$0")" && pwd)
input_dir=$(cd -- "$1" && pwd)
output_dir=$(cd -- "$2" && pwd)
archive="$output_dir/whaledeck-python-test.oci.tar"
if [[ -e $archive || -L $archive ]]; then
  printf 'Output already exists: %s\n' "$archive" >&2
  exit 2
fi

(cd "$input_dir" && sha256sum --check <<'SHA256'
6b9a3ca15bd1a14613d89ad374d7bd2e020e7a5ac7df2ad0159fd10d8605a182  cpython.tar.gz
SHA256
)

build_dir=$(mktemp -d "$output_dir/.python-test.XXXXXXXX")
trap 'rm -rf -- "$build_dir"' EXIT
mkdir -p "$build_dir/context/wheels"
install -m 0644 -t "$build_dir/context/" "$recipe_dir/Dockerfile" "$recipe_dir/requirements.txt" "$input_dir/cpython.tar.gz"
install -m 0644 -t "$build_dir/context/wheels/" "$input_dir/wheels/"*.whl

bash "$recipe_dir/../export-ide-oci.sh" "$build_dir" "$archive" whaledeck/python-test \
  sha256:a10794623a496700504fa58c137b88217d3a79cf35c944628657ae1a224bc1ed
