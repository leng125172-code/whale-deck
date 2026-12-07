#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

if [[ $# -ne 2 || ! -d $1 || ! -d $2 ]]; then
  printf 'Usage: bash %s INPUT_DIRECTORY OUTPUT_DIRECTORY\n' "$0" >&2
  exit 2
fi

recipe_dir=$(cd -- "$(dirname -- "$0")" && pwd)
input_dir=$(cd -- "$1" && pwd)
output_dir=$(cd -- "$2" && pwd)
archive="$output_dir/whaledeck-code-server-node.oci.tar"
if [[ -e $archive || -L $archive ]]; then
  printf 'Output already exists: %s\n' "$archive" >&2
  exit 2
fi

build_dir=$(mktemp -d "$output_dir/.code-server-node.XXXXXXXX")
trap 'rm -rf -- "$build_dir"' EXIT
mkdir -p "$build_dir/context"
install -m 0600 "$recipe_dir/Dockerfile" "$input_dir/js-debug-dap-v1.140.1.tar.gz" "$build_dir/context/"
(
  cd "$build_dir/context"
  sha256sum --check <<'SHA256'
c72fab31bcbfdce6ad1f42adfd28eff8d4681dd3b03b5e2e6f9e72e6f9927faf  js-debug-dap-v1.140.1.tar.gz
SHA256
)

bash "$recipe_dir/../export-ide-oci.sh" "$build_dir" "$archive" whaledeck/code-server-node \
  sha256:b983699e50e3dfb70a9a69202a257f9729c13c45d1fadeb790b4f5da99796b17
