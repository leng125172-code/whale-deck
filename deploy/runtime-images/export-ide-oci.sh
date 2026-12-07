#!/usr/bin/env bash
set -Eeuo pipefail

build_dir=$1
archive=$2
repository=$3
approved_digest=$4
shift 4

# Fix image timestamps and export only the native image manifest.
docker buildx build --platform linux/amd64 --network none --provenance=false --sbom=false \
  --build-arg SOURCE_DATE_EPOCH=1796083200 \
  --output "type=oci,dest=$build_dir/image.tar,rewrite-timestamp=true" \
  "$@" "$build_dir/context"

digest=$(tar -xOf "$build_dir/image.tar" index.json | jq -er '
  .manifests | select(length == 1) | .[0]
  | select(.mediaType == "application/vnd.oci.image.manifest.v1+json")
  | .digest | select(test("^sha256:[0-9a-f]{64}$"))')
if [[ $digest != "$approved_digest" ]]; then
  printf 'OCI manifest digest is outside the approved release: %s\n' "$digest" >&2
  exit 1
fi
ln -- "$build_dir/image.tar" "$archive"
printf '%s@%s\n' "$repository" "$digest"
