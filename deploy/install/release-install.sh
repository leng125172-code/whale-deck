#!/usr/bin/env bash
# Sourced by install.sh for both prebuilt release modes.

validate_release_storage() {
  local backup_path=$1 runtime_path=$2 backup_device runtime_device
  mountpoint -q -- "$backup_path" || fail "Required backup storage is not mounted: $backup_path"
  backup_device=$(stat -Lc '%d' -- "$backup_path")
  runtime_device=$(stat -Lc '%d' -- "$runtime_path")
  [[ $backup_device != "$runtime_device" ]] ||
    fail "Backup storage $backup_path and runtime storage $runtime_path must use separate filesystems."
}

install_release_runtimes() {
  local lock=$release_directory/runtimes/references.lock entries archive reference
  [[ -e $lock ]] || return 0
  entries=$(jq -r 'to_entries[] | [.key, .value] | @tsv' "$lock")
  while IFS=$'\t' read -r archive reference; do
    log "Importing bundled Runner image $reference."
    /usr/local/libexec/whaledeck-development-images.py --reference "$reference" \
      --archive "$release_directory/$archive"
  done <<< "$entries"
}

stage_install_release() {
  command -v python3 >/dev/null || fail 'Python 3 is required to verify the release before installation.'
  release_work=$(mktemp -d /var/tmp/whaledeck-install.XXXXXXXX)
  trap 'rm -rf -- "$release_work"' EXIT
  local archive=$offline_release receipt
  local target=()
  if [[ -n $online_release ]]; then
    command -v curl >/dev/null || fail 'curl is required to download the online release.'
    archive="$release_work/download.tar"
    printf '%s\n' '[Whale Deck] Downloading the release archive over HTTPS.'
    curl --disable --fail --silent --show-error --location --proto '=https' --proto-redir '=https' \
      --max-redirs 5 --connect-timeout 15 --max-filesize 51539607552 --output "$archive" -- "$online_release"
  fi
  printf '%s\n' '[Whale Deck] Checking the archive SHA-256 and staging files for this platform.'
  release_architecture=$(dpkg --print-architecture)
  python3 -I "$installer_root/deploy/install/verify-release.py" stage \
    --sha256 "$release_sha256" --directory "$release_work" \
    --platform "$ID" "${VERSION_ID:?distribution version is missing}" "$release_architecture" \
    -- "$archive" > "$release_work/staged.json"
  receipt=$(python3 -I -c '
import json, sys
with open(sys.argv[1], encoding="utf-8") as stream:
    receipt = json.load(stream)
print(receipt["directory"])
print(receipt["release"]["source"])
print(receipt["release"]["database"])
' "$release_work/staged.json")
  mapfile -t target <<< "$receipt"
  release_directory=${target[0]}
  release_source_revision=${target[1]}
  release_database_revision=${target[2]}
  if [[ -n $online_release ]]; then rm -- "$archive"; fi
  log "Release verified for $ID $VERSION_ID $release_architecture: Whale Deck $release_source_revision, database-platform $release_database_revision."
}

install_release_packages() {
  local tool
  local packages=()
  if [[ -d $release_directory/packages ]]; then
    packages=("$release_directory"/packages/*.deb)
    install -d -m 0700 "$release_work/apt-sources" "$release_work/apt-lists"
    touch "$release_work/apt-sources.list"
    # APT's file method still has to stage local .deb arguments. Exclude all
    # configured repositories and cached indexes while allowing that method.
    DEBIAN_FRONTEND=noninteractive apt-get --no-install-recommends --no-remove -y \
      -o "Dir::Etc::sourcelist=$release_work/apt-sources.list" \
      -o "Dir::Etc::sourceparts=$release_work/apt-sources" \
      -o "Dir::State::lists=$release_work/apt-lists" install "${packages[@]}"
  fi
  for tool in docker git jq openssl rsync sudo; do
    command -v "$tool" >/dev/null || fail "Missing installer prerequisite: $tool. Use the complete release for this distribution."
  done
  python3 -I -c 'import requests' || fail 'Missing prerequisite: python3-requests.'
  docker compose version >/dev/null
  systemctl enable --now docker
  wait_for_docker || fail 'Docker failed to start.'
}

prepare_release_authentik() {
  local database_checkout=$1 password_file="$authentik_state_dir/initial-authentik-password"
  local hash_file="$authentik_state_dir/initial-authentik-password.hash" image="" entry password_hash
  if [[ -e $database_checkout/authentik/.env && ! -e $password_file && ! -L $password_file ]]; then return; fi
  [[ ! -L $authentik_state_dir && ! -L $password_file && ! -L $hash_file ]] ||
    fail 'Initial Authentik credential paths must be root-owned regular files.'
  install -d -o root -g root -m 0700 "$authentik_state_dir"
  if [[ ! -e $password_file ]]; then
    (set -o noclobber; openssl rand -hex 32 > "$password_file")
  fi
  [[ -f $password_file && -O $password_file && $(stat -c '%a:%s' "$password_file") == 600:65 ]] &&
    grep -Eq '^[a-f0-9]{64}$' "$password_file" ||
    fail 'The initial Authentik credential must be a root-owned 0600 file.'
  if [[ ! -e $hash_file ]]; then
    for entry in "${release_database_images[@]}"; do
      if [[ $entry == AUTHENTIK_IMAGE=* ]]; then image=${entry#*=}; fi
    done
    password_hash=$(docker run --rm --interactive --pull never --network none --read-only --cap-drop ALL \
      --security-opt no-new-privileges --entrypoint /ak-root/.venv/bin/python "${image:?missing Authentik image}" -I -B -c '
from django.conf import settings
from django.contrib.auth.hashers import PBKDF2PasswordHasher
settings.configure()
hasher = PBKDF2PasswordHasher()
print(hasher.encode(input(), hasher.salt()))
' < "$password_file")
    (set -o noclobber; printf '%s\n' "$password_hash" > "$hash_file")
  fi
  [[ -f $hash_file && -O $hash_file && $(stat -c '%a' "$hash_file") == 600 &&
     $(stat -c '%s' "$hash_file") -le 256 ]] ||
    fail 'The initial Authentik hash must be a root-owned 0600 file.'
  password_hash=$(< "$hash_file")
  [[ $password_hash =~ ^pbkdf2_sha256\$[0-9]+\$[a-zA-Z0-9]+\$[a-zA-Z0-9+/]{43}=$ ]] ||
    fail 'Invalid initial Authentik password hash.'
  export DATABASE_PLATFORM_AUTHENTIK_BOOTSTRAP_ORIGIN=http://192.168.22.19:8081
  export DATABASE_PLATFORM_AUTHENTIK_BOOTSTRAP_HASH="$password_hash"
  log "Initial Authentik credential available to root at $password_file."
}

restore_release_checkout() {
  local repository=$1 branch=$2 destination=$3 bundle=$4 revision=$5
  if [[ -e $destination || -L $destination ]]; then
    [[ ! -L $destination && -d $destination/.git && ! -L $destination/.git ]] ||
      fail "Destination already exists without a regular Git checkout: $destination"
    local origin
    origin=$(as_owner git -C "$destination" remote get-url origin)
    [[ $(canonical_repository "$origin") == $(canonical_repository "$repository") ]] ||
      fail "Repository origin does not match the configured source: $destination"
    [[ $(as_owner git -C "$destination" branch --show-current) == "$branch" &&
       $(as_owner git -C "$destination" rev-parse --verify HEAD) == "$revision" &&
       -z $(as_owner git -C "$destination" status --porcelain) ]] ||
      fail "Release requires a clean checkout of the exact pinned revision: $destination"
    return
  fi

  (
    temporary_checkout=$(mktemp -d "$install_root/.release-checkout.XXXXXXXX")
    trap 'rm -rf -- "$temporary_checkout"' EXIT
    git -c init.templateDir= -C "$temporary_checkout" init --quiet --initial-branch "$branch"
    printf '%s\n' "$revision" > "$temporary_checkout/.git/shallow"
    git -C "$temporary_checkout" bundle unbundle "$release_directory/repositories/$bundle" >/dev/null
    git -C "$temporary_checkout" update-ref "refs/heads/$branch" "$revision"
    git -c core.hooksPath=/dev/null -C "$temporary_checkout" reset --hard --quiet HEAD
    git -C "$temporary_checkout" fsck --full
    git -C "$temporary_checkout" remote add origin "$repository"
    chown -R "$install_owner:$(id -gn "$install_owner")" "$temporary_checkout"
    mv --no-clobber -T "$temporary_checkout" "$destination"
    [[ ! -e $temporary_checkout ]] || fail "Destination appeared during checkout: $destination"
  )
}

load_release_images() {
  local image key image_file source_revision lock_key locked_image manifest extra identity
  local keys=(POSTGRES_IMAGE MARIADB_IMAGE MONGODB_IMAGE MSSQL_IMAGE VALKEY_IMAGE VALKEY72_IMAGE AUTHENTIK_IMAGE)
  local services=(gateway api worker migrator)
  local lock_file="$release_directory/images/dependencies.lock"
  local lock=()
  [[ -f $lock_file ]] || fail 'Release is missing its database image lock.'
  mapfile -t lock < "$lock_file"
  [[ ${#lock[@]} == "${#keys[@]}" ]] || fail 'Release database image lock is incomplete.'

  image_file="$database_dir/.images.env"
  if [[ ! -e $image_file && ! -L $image_file ]]; then image_file="$database_dir/.images.env.example"; fi
  [[ -f $image_file && ! -L $image_file ]] || fail 'The database-platform image settings must be a regular file.'
  release_database_images=()
  for key in "${keys[@]}"; do
    read -r lock_key locked_image manifest extra <<< "${lock[${#release_database_images[@]}]}"
    image=$(read_env_value "$key" "$image_file")
    [[ $lock_key == "$key" && $locked_image == "$image" && -z $extra &&
       $image =~ ^[a-zA-Z0-9][a-zA-Z0-9._:/-]*@sha256:[a-f0-9]{64}$ && $manifest =~ ^[a-f0-9]{64}$ ]] ||
      fail "$key differs from the verified release database image lock."
    release_database_images+=("$key=whaledeck-release/${key,,}:$manifest")
  done

  docker image load --input "$release_directory/images/containers.tar"
  for image in "${release_database_images[@]}"; do
    key=${image%%=*}
    manifest=${image##*:}
    identity=$(docker image inspect --platform "linux/$release_architecture" \
      --format '{{.Id}} {{.Os}}/{{.Architecture}}' "${image#*=}") ||
      fail "$key is missing from the loaded release images."
    [[ $identity == "sha256:$manifest linux/$release_architecture" ]] ||
      fail "$key does not match the pinned image manifest and platform."
  done
  if [[ $dependencies_only == true ]]; then return; fi
  for image in "${services[@]}"; do
    source_revision=$(docker image inspect --platform "linux/$release_architecture" \
      --format '{{index .Config.Labels "org.opencontainers.image.revision"}} {{.Os}}/{{.Architecture}}' \
      "whaledeck-release/$image:$release_source_revision") ||
      fail "$image is missing from the loaded release images."
    [[ $source_revision == "$release_source_revision linux/$release_architecture" ]] ||
      fail "$image does not match the pinned revision and platform."
  done
  for image in "${services[@]}"; do
    docker image tag "whaledeck-release/$image:$release_source_revision" "whaledeck-$image:latest"
  done
}
