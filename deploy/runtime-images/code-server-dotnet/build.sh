#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

variant=dotnet
if [[ ${1:-} == --with-node ]]; then
  variant=fullstack
  shift
fi
if [[ $# -ne 2 || ! -d $1 || ! -d $2 ]]; then
  printf 'Usage: bash %s [--with-node] INPUT_DIRECTORY OUTPUT_DIRECTORY\n' "$0" >&2
  exit 2
fi

recipe_dir=$(cd -- "$(dirname -- "$0")" && pwd)
input_dir=$(cd -- "$1" && pwd)
output_dir=$(cd -- "$2" && pwd)
runtime=code-server-dotnet
digest=sha256:3aea9039bf65db1139e30795840422850bc461e50767f1bee927a2f162cb28da
if [[ $variant == fullstack ]]; then
  runtime=code-server-dotnet-node
  digest=sha256:9569d0f664e3f897efea29c4cf90ee41fdbc514016939d0ed5515a06603eadef
fi
archive="$output_dir/whaledeck-$runtime.oci.tar"
if [[ -e $archive || -L $archive ]]; then
  printf 'Output already exists: %s\n' "$archive" >&2
  exit 2
fi

build_dir=$(mktemp -d "$output_dir/.code-server-dotnet.XXXXXXXX")
trap 'rm -rf -- "$build_dir"' EXIT
mkdir -p "$build_dir/context/extension"
install -m 0600 "$recipe_dir/Dockerfile" "$input_dir/netcoredbg.tar.gz" "$input_dir/netcoredbg.LICENSE" "$build_dir/context/"
install -m 0600 "$recipe_dir/extension/package.json" "$build_dir/context/extension/"
(
  cd "$build_dir/context"
  sha256sum --check <<'SHA256'
080eb3b2d2152465f599d3b33d1ee6e747794e11cc0a3773ec689f5e5f2c5afa  netcoredbg.tar.gz
6cd03b0de8299b0800f22b35ae842c931ded7684a2d1ba4f1d4188bab9b09a11  netcoredbg.LICENSE
SHA256
)

if [[ $variant == fullstack ]]; then
  install -m 0600 "$input_dir/js-debug-dap-v1.140.1.tar.gz" "$build_dir/context/"
  (
    cd "$build_dir/context"
    sha256sum --check <<'SHA256'
c72fab31bcbfdce6ad1f42adfd28eff8d4681dd3b03b5e2e6f9e72e6f9927faf  js-debug-dap-v1.140.1.tar.gz
SHA256
  )
fi

bash "$recipe_dir/../export-ide-oci.sh" "$build_dir" "$archive" "whaledeck/$runtime" "$digest" --target "$variant"
