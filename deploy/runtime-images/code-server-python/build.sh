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
archive="$output_dir/whaledeck-code-server-python.oci.tar"
if [[ -e $archive || -L $archive ]]; then
  printf 'Output already exists: %s\n' "$archive" >&2
  exit 2
fi

build_dir=$(mktemp -d "$output_dir/.code-server-python.XXXXXXXX")
trap 'rm -rf -- "$build_dir"' EXIT
mkdir -p "$build_dir/context/extensions" "$build_dir/inputs"
install -m 0600 "$input_dir/cpython.tar.gz" "$input_dir/python.vsix" "$input_dir/debugpy.vsix" "$build_dir/inputs/"
(
  cd "$build_dir/inputs"
  sha256sum --check <<'SHA256'
6b9a3ca15bd1a14613d89ad374d7bd2e020e7a5ac7df2ad0159fd10d8605a182  cpython.tar.gz
4a05e50fee8d6c613a4a17f3ee1c9c0e318f0d9bcfa636dbe079d9c8e1506e05  python.vsix
c7744af4bf72978f5792624a71c80e2b622a1118574fada3a903d70ac03d5bca  debugpy.vsix
SHA256
)
install -m 0600 "$recipe_dir/Dockerfile" "$build_dir/inputs/cpython.tar.gz" "$build_dir/context/"
for extension in python debugpy; do
  unpacked="$build_dir/$extension"
  unzip -q "$build_dir/inputs/$extension.vsix" 'extension/*' -d "$unpacked"
  mv "$unpacked/extension" "$build_dir/context/extensions/ms-python.$extension"
done
chmod -R u=rwX,go=rX "$build_dir/context/extensions"

# Fix image timestamps and export only the native image manifest.
docker buildx build --platform linux/amd64 --network none --provenance=false --sbom=false \
  --build-arg SOURCE_DATE_EPOCH=1796083200 \
  --output "type=oci,dest=$build_dir/image.tar,rewrite-timestamp=true" \
  "$build_dir/context"

digest=$(tar -xOf "$build_dir/image.tar" index.json | jq -er '
  .manifests | select(length == 1) | .[0]
  | select(.mediaType == "application/vnd.oci.image.manifest.v1+json")
  | .digest | select(test("^sha256:[0-9a-f]{64}$"))')
if [[ $digest != sha256:a11b7a72ac9ab85c844d04bab1aa9dff8467d1ad2236cb78216e90c0c6802ae8 ]]; then
  printf 'OCI manifest digest is outside the approved release: %s\n' "$digest" >&2
  exit 1
fi
ln -- "$build_dir/image.tar" "$archive"
printf 'whaledeck/code-server-python@%s\n' "$digest"
