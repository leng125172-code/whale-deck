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

cleanup_release_install() {
  local result=$?
  trap - EXIT ERR
  if [[ -n ${release_upgrade_recovery:-} ]]; then
    if [[ -n ${release_upgrade_capture:-} && $result != 0 ]]; then
      python3 -I "$release_upgrade_recovery" status-held failed || true
    fi
    python3 -I "$release_upgrade_recovery" recover-held || result=1
  fi
  rm -rf -- "$release_work"
  exit "$result"
}

stage_install_release() {
  command -v python3 >/dev/null || fail 'Python 3 is required to verify the release before installation.'
  release_upgrade_recovery=
  release_upgrade_capture=
  release_upgrade_attempt=
  release_work=$(mktemp -d /var/tmp/whaledeck-install.XXXXXXXX)
  trap cleanup_release_install EXIT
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

inspect_release_checkout() {
  local repository=$1 branch=$2 destination=$3 origin installed_branch changes
  [[ ! -L $destination && -d $destination/.git && ! -L $destination/.git ]] ||
    fail "Expected an existing regular Git checkout: $destination" >&2
  origin=$(as_owner git -C "$destination" remote get-url origin) || return
  [[ $(canonical_repository "$origin") == $(canonical_repository "$repository") ]] ||
    fail "Repository origin does not match the configured source: $destination" >&2
  installed_branch=$(as_owner git -C "$destination" branch --show-current) || return
  changes=$(as_owner git -C "$destination" status --porcelain) || return
  [[ $installed_branch == "$branch" && -z $changes ]] ||
    fail "Release requires a clean checkout of $branch: $destination" >&2
  as_owner git -C "$destination" rev-parse --verify HEAD
}

prepare_release_upgrade_checkout() {
  local repository=$1 branch=$2 destination=$3 history=$4 revision=$5 current
  current=$(inspect_release_checkout "$repository" "$branch" "$destination")
  if [[ $current == "$revision" ]]; then return; fi
  [[ -f $release_directory/repositories/$history ]] ||
    fail "The release is missing the Git history needed to upgrade $destination."
  # Open the verified root-private bundle before dropping to the checkout owner.
  as_owner git -C "$destination" -c transfer.fsckObjects=true bundle unbundle - \
    < "$release_directory/repositories/$history" >/dev/null
  as_owner git -C "$destination" merge-base --is-ancestor "$current" "$revision" ||
    fail "The installed $branch revision is not an ancestor of the release: $destination"
}

advance_release_checkout() {
  local repository=$1 branch=$2 destination=$3 revision=$4 current
  current=$(inspect_release_checkout "$repository" "$branch" "$destination")
  if [[ $current != "$revision" ]]; then
    as_owner git -C "$destination" -c core.hooksPath=/dev/null merge \
      --ff-only --no-overwrite-ignore "$revision"
  fi
  [[ $(inspect_release_checkout "$repository" "$branch" "$destination") == "$revision" ]] ||
    fail "Release checkout did not reach the pinned revision: $destination"
}

begin_release_upgrade() {
  local controller=/usr/local/libexec/whaledeck-platform-control-recovery.py
  local prepared revision extra
  [[ -f $controller && ! -L $controller && -O $controller &&
     -f $source_dir/.env && -f $source_dir/.images.env && -f $database_dir/.images.env ]] ||
    fail 'Release upgrade requires an installed system with its existing private configuration.'
  python3 -I "$controller" init-lock
  exec 9<>/run/lock/whaledeck-platform-maintenance.lock
  flock -n 9 || fail 'Another platform maintenance operation is active.'
  python3 -I "$controller" verify-lock
  release_upgrade_recovery=$controller
  python3 -I "$controller" recover-held
  export GIT_OPTIONAL_LOCKS=0
  prepare_release_upgrade_checkout "$database_repository" main "$database_dir" database-platform-history.bundle "$release_database_revision"
  prepare_release_upgrade_checkout "$source_repository" master "$source_dir" whaledeck-history.bundle "$release_source_revision"
  read_release_database_images "$database_dir/.images.env"
  prepared=$(python3 -I /usr/local/libexec/whaledeck-platform-revisions.py prepare update "$release_source_revision")
  read -r revision release_upgrade_attempt extra <<< "$prepared"
  [[ $revision == "$release_source_revision" && $release_upgrade_attempt =~ ^[a-f0-9]{32}$ && -z $extra ]]
  release_upgrade_capture=$(python3 -I "$controller" checkpoint-held update "$revision" "$release_upgrade_attempt")
  [[ $release_upgrade_capture =~ ^[a-f0-9]{32}$ ]]
  python3 -I "$controller" status-held updating
}

finish_release_upgrade() {
  local helper="/var/lib/whaledeck-agent/platform-maintenance/control-$release_upgrade_capture/whaledeck-platform-revisions.py"
  python3 -I "$helper" finish update "$release_source_revision" "$release_upgrade_attempt"
  python3 -I "$release_upgrade_recovery" complete-held "$release_upgrade_capture" update \
    "$release_source_revision" "$release_upgrade_attempt"
}

restore_release_checkout() {
  local repository=$1 branch=$2 destination=$3 bundle=$4 revision=$5
  if [[ -e $destination || -L $destination ]]; then
    [[ $(inspect_release_checkout "$repository" "$branch" "$destination") == "$revision" ]] ||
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

read_release_database_images() {
  local image_file=$1 image key lock_key locked_image manifest extra
  local keys=(POSTGRES_IMAGE MARIADB_IMAGE MONGODB_IMAGE MSSQL_IMAGE VALKEY_IMAGE VALKEY72_IMAGE AUTHENTIK_IMAGE)
  local lock_file="$release_directory/images/dependencies.lock"
  local lock=()
  [[ -f $lock_file ]] || fail 'Release is missing its database image lock.'
  mapfile -t lock < "$lock_file"
  [[ ${#lock[@]} == "${#keys[@]}" ]] || fail 'Release database image lock is incomplete.'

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
}

load_release_images() {
  local image key image_file source_revision manifest identity
  local services=(gateway api worker migrator)
  image_file="$database_dir/.images.env"
  if [[ ! -e $image_file && ! -L $image_file ]]; then image_file="$database_dir/.images.env.example"; fi
  read_release_database_images "$image_file"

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
