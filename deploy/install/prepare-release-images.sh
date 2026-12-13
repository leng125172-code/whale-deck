#!/usr/bin/env bash
# Package prebuilt images from the local Docker image store.
set -Eeuo pipefail
umask 077

if [[ $# -ne 4 ]]; then
  echo 'Usage: prepare-release-images.sh <new-images-directory> <database-images.env> <revision> <amd64|arm64>' >&2
  exit 2
fi
destination=$1
database_images=$2
revision=$3
architecture=$4
[[ $revision =~ ^[a-f0-9]{40}$ && $architecture =~ ^(amd64|arm64)$ && -f $database_images &&
   ! -e $destination && ! -L $destination ]] || exit 2

work=$(mktemp -d "$(dirname "$destination")/.release-images.XXXXXXXX")
cleanup() {
  if [[ -f $work/dependencies.lock ]]; then unlink "$work/dependencies.lock"; fi
  if [[ -f $work/containers.tar ]]; then unlink "$work/containers.tar"; fi
  rmdir "$work"
}
trap cleanup EXIT

images=()
for key in POSTGRES_IMAGE MARIADB_IMAGE MONGODB_IMAGE MSSQL_IMAGE VALKEY_IMAGE VALKEY72_IMAGE AUTHENTIK_IMAGE; do
  reference=$(awk -v key="$key" 'index($0, key "=") == 1 {print substr($0, length(key) + 2); exit}' "$database_images")
  [[ $reference =~ ^[a-zA-Z0-9][a-zA-Z0-9._:/-]*@sha256:[a-f0-9]{64}$ ]] ||
    { echo "Missing immutable reference for $key." >&2; exit 2; }
  manifest=$(docker image inspect --platform "linux/$architecture" --format '{{.Id}}' "$reference")
  [[ $manifest =~ ^sha256:[a-f0-9]{64}$ ]] || { echo "Missing native image manifest for $key." >&2; exit 2; }
  tag="whaledeck-release/${key,,}:${manifest#sha256:}"
  docker image tag "$reference" "$tag"
  printf '%s %s %s\n' "$key" "$reference" "${manifest#sha256:}" >> "$work/dependencies.lock"
  images+=("$tag")
done

site_image_file="$(dirname "$0")/../sites/image.env"
reference=$(awk 'index($0, "SITE_RUNTIME_IMAGE=") == 1 {print substr($0, 20); exit}' "$site_image_file")
[[ $reference =~ ^[a-zA-Z0-9][a-zA-Z0-9._:/-]*@sha256:[a-f0-9]{64}$ ]] ||
  { echo 'Missing immutable SITE_RUNTIME_IMAGE reference.' >&2; exit 2; }
manifest=$(docker image inspect --platform "linux/$architecture" --format '{{.Id}}' "$reference")
[[ $manifest =~ ^sha256:[a-f0-9]{64}$ ]] || { echo 'Missing native site runtime image manifest.' >&2; exit 2; }
tag="whaledeck-release/site_runtime_image:${manifest#sha256:}"
docker image tag "$reference" "$tag"
printf '%s %s %s\n' SITE_RUNTIME_IMAGE "$reference" "${manifest#sha256:}" >> "$work/dependencies.lock"
images+=("$tag")

for service in gateway api worker migrator; do
  tag="whaledeck-release/$service:$revision"
  actual=$(docker image inspect --platform "linux/$architecture" --format '{{index .Config.Labels "org.opencontainers.image.revision"}}' "$tag")
  [[ $actual == "$revision" ]] || { echo "Wrong source revision for $service." >&2; exit 2; }
  images+=("$tag")
done

docker image save --platform "linux/$architecture" --output "$work/containers.tar" "${images[@]}"
mv --no-clobber -T "$work" "$destination"
[[ ! -e $work ]] || { echo 'Release images directory already exists.' >&2; exit 2; }
trap - EXIT
