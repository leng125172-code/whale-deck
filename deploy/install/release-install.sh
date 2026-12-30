#!/usr/bin/env bash
# Sourced by install.sh for the installer lock and the prebuilt release modes.

acquire_install_lock() {
  local directory=$1 lock=$1/whaledeck-install.lock kind owner permissions candidate identity
  if [[ ! -e $directory && ! -L $directory ]]; then
    install -d -m 0755 -- "$directory"
  fi
  IFS=: read -r kind owner permissions <<< "$(LC_ALL=C stat -c '%F:%u:%a' -- "$directory")"
  [[ $kind == directory && $owner == "$EUID" && $permissions =~ ^[0-7]{3,4}$ ]] ||
    fail 'The installer lock directory must be a regular, root-owned directory.'
  # A sticky directory also protects an existing root-owned lock from being
  # replaced by another local user between stat and the descriptor open.
  (( (8#$permissions & 0022) == 0 || (8#$permissions & 01000) != 0 )) ||
    fail 'The installer lock directory is writable without sticky protection.'
  if [[ ! -e $lock && ! -L $lock ]]; then
    candidate=$(mktemp "$directory/.whaledeck-install.XXXXXXXX")
    ln -T -- "$candidate" "$lock" 2>/dev/null || true
    unlink -- "$candidate"
  fi
  identity=$(LC_ALL=C stat -c '%F:%u:%a:%h' -- "$lock" 2>/dev/null) ||
    fail 'Could not create the installer lock.'
  [[ $identity == regular*:"$EUID":600:1 ]] ||
    fail 'An unsafe installer lock exists. Inspect it before retrying.'
  exec 8<>"$lock"
  flock -n 8 || fail 'Another Whale Deck installation is running.'
}

check_running_mounts() {
  local ids id mount_format
  local containers=() review_args=()
  reviewed_parent_set=
  if [[ ${review_parent_mounts:-false} == true ]]; then review_args+=(review); fi
  ids=$(timeout 15 docker ps --quiet --no-trunc) || fail 'Cannot list running containers for the storage check.'
  [[ -n $ids ]] || return 0
  while IFS= read -r id; do
    [[ $id =~ ^[0-9a-f]{64}$ ]] || fail 'Invalid container ID during storage check.'
    containers+=("$id")
  done <<< "$ids"
  (( ${#containers[@]} <= 2048 )) || fail 'Too many running containers for the database storage check.'
  # Only container identity and mount details enter the
  # bounded storage reader. Do not collect environment or health probe logs.
  mount_format='{"Id":{{json .Id}},"Image":{{json .Image}},"StartedAt":{{json .State.StartedAt}},"Name":{{json .Name}},"Config":{"Labels":{"com.docker.compose.project":{{with .Config.Labels}}{{json (index . "com.docker.compose.project")}}{{else}}""{{end}}}},"Mounts":[{{range $i,$m := .Mounts}}{{if $i}},{{end}}{"Source":{{json $m.Source}},"Destination":{{json $m.Destination}},"RW":{{json $m.RW}},"Type":{{json $m.Type}},"Propagation":{{json $m.Propagation}}}{{end}}]}'
  reviewed_parent_set=$(timeout 30 docker container inspect --format "$mount_format" "${containers[@]}" |
    awk -v expected="${#containers[@]}" 'BEGIN {printf "["} {printf "%s%s", NR==1?"":",", $0} END {if (NR!=expected) exit 2; print "]"}' |
    python3 -B -I "$installer_root/deploy/install/storage-plan.py" check-mounts "$runtime_root" "$backup_root" "${review_args[@]}") ||
    fail 'Container storage check failed. No containers were stopped.'
  [[ -z $reviewed_parent_set || ( ${review_parent_mounts:-false} == true && $reviewed_parent_set =~ ^[a-f0-9]{64}$ ) ]] ||
    fail 'Invalid mount review response.'
}

validate_release_storage() {
  resolve_install_storage
}

resolve_install_storage() {
  local options=() entries key value count=0 seen_runtime=false seen_backup=false seen_mode=false
  [[ -z ${runtime_root:-} ]] || options+=(--runtime-root "$runtime_root")
  [[ -z ${backup_root:-} ]] || options+=(--backup-root "$backup_root")
  [[ -z ${storage_mode:-} ]] || options+=(--storage-mode "$storage_mode")
  [[ ${initialize_existing_storage:-false} == false ]] || options+=(--initialize-existing-storage)
  entries=$(python3 -B -I "$installer_root/deploy/install/storage-plan.py" environment \
    --database-repository "$database_dir" --source-repository "$source_dir" \
    --data-root "$managed_data_root" "${options[@]}") ||
    fail 'Storage preflight failed: inspect registration, paths, persistent mounts and capacity before retrying.'
  while IFS=$'\t' read -r key value; do
    [[ -n $value ]] || fail 'Invalid storage preflight response.'
    case "$key" in
      NVME_DATA_ROOT) [[ $seen_runtime == false ]] || fail 'Duplicate storage root.'; seen_runtime=true; runtime_root=$value ;;
      HDD_DATA_ROOT) [[ $seen_backup == false ]] || fail 'Duplicate backup root.'; seen_backup=true; backup_root=$value ;;
      DATABASE_PLATFORM_STORAGE_MODE) [[ $seen_mode == false ]] || fail 'Duplicate storage mode.'; seen_mode=true; storage_mode=$value ;;
      *) fail 'Invalid storage preflight response.' ;;
    esac
    count=$((count + 1))
  done <<< "$entries"
  [[ $count == 3 ]] || fail 'Incomplete storage preflight response.'
  database_storage_arguments=(--runtime-root "$runtime_root" --backup-root "$backup_root" --storage-mode "$storage_mode")
  [[ ${initialize_existing_storage:-false} == false ]] || database_storage_arguments+=(--initialize-existing)
  [[ -z ${reviewed_parent_set:-} ]] || database_storage_arguments+=(--reviewed-parent-set "$reviewed_parent_set")
  log "Storage mode: $storage_mode; runtime $runtime_root; persistent $backup_root."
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
  if [[ -n ${release_maintenance_controller:-} ]]; then
    if [[ -n ${release_maintenance_capture:-} && $result != 0 ]]; then
      python3 -I "$release_maintenance_controller" status-held failed || true
    fi
    python3 -I "$release_maintenance_controller" recover-held || result=1
  fi
  rm -rf -- "$release_work"
  exit "$result"
}

download_install_release() {
  command -v curl >/dev/null || fail 'curl is required to download the online release.'
  local url=$1 archive=$2 available limit received
  local hard_limit=51539607552 transfer_status=(0 0)
  available=$(df -P -B1 -- "$release_work" | awk 'NR==2 {print $4}')
  [[ $available =~ ^[0-9]+$ ]] || fail 'Could not determine the release staging filesystem capacity.'
  # The uncompressed download and its extracted files coexist during staging.
  limit=$((available / 2))
  if ((limit > hard_limit)); then limit=$hard_limit; fi
  ((limit > 0)) || fail 'The release staging filesystem has no download capacity.'

  # Older curl versions cannot apply --max-filesize to an unannounced length.
  # Keep one extra byte to distinguish an oversized transfer from an exact fit.
  curl --disable --fail --silent --show-error --location --proto '=https' --proto-redir '=https' \
    --max-redirs 5 --connect-timeout 15 --max-filesize "$limit" -- "$url" | \
    head -c "$((limit + 1))" > "$archive" || transfer_status=("${PIPESTATUS[@]}")
  received=$(stat -c '%s' -- "$archive")
  if ((transfer_status[0] == 63 || received > limit)); then
    fail "The HTTPS release exceeds the $limit-byte download budget on the staging filesystem."
  fi
  ((transfer_status[0] == 0 && transfer_status[1] == 0)) || fail 'The HTTPS release download failed.'
}

stage_install_release() {
  command -v python3 >/dev/null || fail 'Python 3 is required to verify the release before installation.'
  release_maintenance_controller=
  release_maintenance_capture=
  release_maintenance_attempt=
  release_work=$(mktemp -d /var/tmp/whaledeck-install.XXXXXXXX)
  trap cleanup_release_install EXIT
  local archive=$offline_release receipt
  local target=()
  if [[ -n $online_release ]]; then
    archive="$release_work/download.tar"
    printf '%s\n' '[Whale Deck] Downloading the release archive over HTTPS.'
    download_install_release "$online_release" "$archive"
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

check_release_layout() {
  local storage_options=()
  [[ -z ${storage_mode:-} ]] || storage_options+=(--require-registered-storage)
  python3 -I "$installer_root/deploy/host/whaledeck-layout-compatibility.py" release \
    --release-root "$release_directory" --revision "$release_source_revision" --data-root "$managed_data_root" "${storage_options[@]}" >/dev/null ||
    fail 'The release does not declare support for this managed data layout.'
  python3 -I "$installer_root/deploy/host/whaledeck-layout-compatibility.py" database-release \
    --release-root "$release_directory" --revision "$release_database_revision" --require-database-layout >/dev/null ||
    fail 'The release does not declare support for the registered database storage layout.'
  check_resource_support release-check --release-root "$release_directory" \
    --revision "$release_source_revision" --database-revision "$release_database_revision"
  validate_host_requirements
}

resolve_install_resources() {
  [[ ${prepare_only:-false} == false ]] || return 0
  local options=() entries key value
  [[ -z ${resource_profile:-} ]] || options+=(--profile "$resource_profile")
  [[ ${dependencies_only:-false} == false ]] || options+=(--dependencies-only)
  entries=$(python3 -B -I "$installer_root/deploy/install/resource-plan.py" environment \
    --database-repository "$database_dir" --source-repository "$source_dir" "${options[@]}") ||
    fail 'Resource planning failed. Retain installed profiles and fix invalid limits or conflicting selections before retrying.'
  while IFS=$'\t' read -r key value; do
    case "$key" in
      DATABASE_PLATFORM_INSTALL_RESOURCE_PROFILE|WHALEDECK_RESOURCE_PROFILE|\
      MSSQL_CPU_LIMIT|MSSQL_MEMORY_LIMIT|MSSQL_MEMORY_LIMIT_MB|\
      POSTGRES_CPU_LIMIT|POSTGRES_MEMORY_LIMIT|POSTGRES_SHARED_BUFFERS|POSTGRES_EFFECTIVE_CACHE_SIZE|POSTGRES_MAINTENANCE_WORK_MEM|POSTGRES_MAX_CONNECTIONS|\
      MARIADB_CPU_LIMIT|MARIADB_MEMORY_LIMIT|MARIADB_INNODB_BUFFER_POOL_SIZE|\
      MONGODB_CPU_LIMIT|MONGODB_MEMORY_LIMIT|MONGODB_WIREDTIGER_CACHE_SIZE_GB|\
      VALKEY_CPU_LIMIT|VALKEY_MEMORY_LIMIT|VALKEY_MAXMEMORY|VALKEY72_CPU_LIMIT|VALKEY72_MEMORY_LIMIT|VALKEY72_MAXMEMORY|\
      AUTHENTIK_SERVER_CPU_LIMIT|AUTHENTIK_SERVER_MEMORY_LIMIT|AUTHENTIK_WORKER_CPU_LIMIT|AUTHENTIK_WORKER_MEMORY_LIMIT|\
      WHALEDECK_GATEWAY_CPU_LIMIT|WHALEDECK_GATEWAY_MEMORY_LIMIT|WHALEDECK_API_CPU_LIMIT|WHALEDECK_API_MEMORY_LIMIT|WHALEDECK_WORKER_CPU_LIMIT|WHALEDECK_WORKER_MEMORY_LIMIT)
        [[ -n $value && $value != *$'\n'* ]] || fail 'Invalid resource planning response.'
        export "$key=$value" ;;
      *) fail 'Unexpected resource planning setting.' ;;
    esac
  done <<< "$entries"
}

check_resource_support() {
  [[ ${prepare_only:-false} == false ]] || return 0
  local operation=$1
  shift
  local options=()
  [[ -z ${resource_profile:-} ]] || options+=(--profile "$resource_profile")
  [[ ${dependencies_only:-false} == false ]] || options+=(--dependencies-only)
  python3 -B -I "$installer_root/deploy/install/resource-plan.py" "$operation" \
    --database-repository "$database_dir" --source-repository "$source_dir" "${options[@]}" "$@" >/dev/null ||
    fail 'The selected release/source cannot preserve the chosen resource profile.'
}

validate_host_requirements() {
  # This remains read-only, before package/service or credential changes. A
  # preparation-only run installs tools, without claiming full-stack eligibility.
  [[ ${prepare_only:-false} == false ]] || return 0
  resolve_install_resources
  local options=() report
  [[ ${dependencies_only:-false} == false ]] || options+=(--dependencies-only)
  report=$(python3 -B -I "$installer_root/deploy/install/validate-host.py" \
    --database-repository "$database_dir" --source-repository "$source_dir" "${options[@]}") ||
    fail 'Host prerequisites failed. Check Linux amd64/AVX, local Docker and the configured per-container CPU limits before retrying.'
  log "Read-only host prerequisites: $report"
}

check_source_layout() {
  local selected=$1 selected_revision=$2
  local storage_options=()
  [[ -z ${storage_mode:-} ]] || storage_options+=(--require-registered-storage)
  python3 -I "$installer_root/deploy/host/whaledeck-layout-compatibility.py" source \
    --repository "$selected" --revision "$selected_revision" --data-root "$managed_data_root" "${storage_options[@]}" >/dev/null ||
    fail 'The selected source does not declare support for this managed data layout.'
  check_resource_support source-check --revision "$selected_revision"
}

check_database_source_layout() {
  local selected=$1 selected_revision=$2
  python3 -I "$installer_root/deploy/host/whaledeck-layout-compatibility.py" database-source \
    --repository "$selected" --revision "$selected_revision" --require-database-layout >/dev/null ||
    fail 'The selected database source does not declare support for the registered storage layout.'
  check_resource_support database-check --revision "$selected_revision"
  validate_host_requirements
}

install_bundled_debs() {
  local file name arch version state installed
  local packages=() options=()
  if [[ ${1:-} == check ]]; then options+=(--simulate); fi
  for file in "$release_directory"/packages/*.deb; do
    name=$(dpkg-deb -f "$file" Package)
    arch=$(dpkg-deb -f "$file" Architecture)
    version=$(dpkg-deb -f "$file" Version)
    if state=$(dpkg-query -W -f='${db:Status-Status} ${Version}' "$name:$arch" 2>/dev/null); then
      if [[ $state == installed\ * ]]; then
        installed=${state#installed }
        if dpkg --compare-versions "$installed" ge "$version"; then
          if [[ ${1:-} != check ]]; then log "Keeping $name $installed (bundled $version)."; fi
          continue
        fi
      fi
    elif [[ $? != 1 ]]; then
      fail "Cannot read installed package status for $name:$arch."
    fi
    packages+=("$file")
  done
  if (( ${#packages[@]} )); then
    install -d -m 0700 "$release_work/apt-sources" "$release_work/apt-lists"
    touch "$release_work/apt-sources.list"
    # APT's file method still has to stage local .deb arguments. Exclude all
    # configured repositories and cached indexes while allowing that method.
    DEBIAN_FRONTEND=noninteractive apt-get "${options[@]}" --no-install-recommends --no-remove -y \
      -o "Dir::Etc::sourcelist=$release_work/apt-sources.list" \
      -o "Dir::Etc::sourceparts=$release_work/apt-sources" \
      -o "Dir::State::lists=$release_work/apt-lists" install "${packages[@]}"
  fi
}

install_release_packages() {
  local tool
  if [[ -d $release_directory/packages ]]; then
    install_bundled_debs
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
  export DATABASE_PLATFORM_AUTHENTIK_BOOTSTRAP_ORIGIN="${WHALEDECK_AUTHENTIK_URL:?resolved instance identity origin is required}"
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

lock_release_maintenance() {
  local controller=/usr/local/libexec/whaledeck-platform-control-recovery.py
  [[ -f $controller && ! -L $controller && -O $controller &&
     -f $source_dir/.env && -f $source_dir/.images.env && -f $database_dir/.images.env ]] ||
    fail 'Release maintenance requires an installed system with its existing private configuration.'
  python3 -I "$controller" init-lock
  exec 9<>/run/lock/whaledeck-platform-maintenance.lock
  flock -n 9 || fail 'Another platform maintenance operation is active.'
  python3 -I "$controller" verify-lock
  release_maintenance_controller=$controller
  python3 -I "$controller" recover-held
  export GIT_OPTIONAL_LOCKS=0
}

begin_release_upgrade() {
  lock_release_maintenance
  prepare_release_upgrade_checkout "$database_repository" main "$database_dir" database-platform-history.bundle "$release_database_revision"
  prepare_release_upgrade_checkout "$source_repository" master "$source_dir" whaledeck-history.bundle "$release_source_revision"
  check_source_layout "$source_dir" "$release_source_revision"
  check_database_source_layout "$database_dir" "$release_database_revision"
  read_release_database_images "$database_dir/.images.env"
  # Resolve offline dependencies before writing a pending upgrade to the ledger.
  if [[ -d $release_directory/packages ]]; then install_bundled_debs check; fi
  start_release_maintenance update updating "$release_source_revision"
}

start_release_maintenance() {
  local action=$1 status=$2 prepared revision extra
  shift 2
  prepared=$(python3 -I /usr/local/libexec/whaledeck-platform-revisions.py prepare "$action" "$@")
  read -r revision release_maintenance_attempt extra <<< "$prepared"
  [[ $revision == "$release_source_revision" && $release_maintenance_attempt =~ ^[a-f0-9]{32}$ && -z $extra ]]
  release_maintenance_capture=$(python3 -I "$release_maintenance_controller" checkpoint-held "$action" "$revision" "$release_maintenance_attempt")
  [[ $release_maintenance_capture =~ ^[a-f0-9]{32}$ ]]
  python3 -I "$release_maintenance_controller" status-held "$status"
}

finish_release_maintenance() {
  local action=$1
  local helper="/var/lib/whaledeck-agent/platform-maintenance/control-$release_maintenance_capture/whaledeck-platform-revisions.py"
  python3 -I "$helper" finish "$action" "$release_source_revision" "$release_maintenance_attempt"
  python3 -I "$release_maintenance_controller" complete-held "$release_maintenance_capture" "$action" \
    "$release_source_revision" "$release_maintenance_attempt"
}

check_release_recovery_target() {
  local helper=$1
  [[ -f $helper && ! -L $helper && -O $helper && $(stat -c '%a' "$helper") == 750 ]] ||
    fail 'The installed platform revision helper is unavailable.'
  # Use the installed controller's protected ledger reader. Check the selected
  # release under its maintenance lock before prepare can write a pending entry.
  python3 -I - "$helper" "$release_source_revision" <<'PY'
import runpy
import sys

control = runpy.run_path(sys.argv[1])
selected = sys.argv[2]
try:
    with control['Ledger'](control['STATE'], control['commit_exists'], control['RunningRevision']()) as ledger:
        value = ledger.load()
        if value is None or not ledger.exists(selected):
            raise ValueError()
        pending = value['pending']
        if pending is None:
            last = value['lastCompleted']
            if last and last['action'] == 'rollback' and selected == value['currentRevision']:
                if ledger.inspect() == selected:
                    print('already-running')
                    sys.exit(0)
                raise ValueError()
            target = value['previousRevision']
        elif pending['action'] == 'rollback':
            target = pending['revision']
        else:
            target = value['currentRevision']
        if selected != target:
            raise ValueError()
except Exception:
    sys.exit('The package does not match a provable recovery target in the installed revision ledger.')
print('recover')
PY
}

recover_previous_release() {
  local selected="$release_work/rollback-source" target
  local https_env=/etc/whaledeck/https/gateway.env
  lock_release_maintenance
  inspect_release_checkout "$source_repository" master "$source_dir" >/dev/null
  read_release_database_images "$database_dir/.images.env"
  target=$(check_release_recovery_target /usr/local/libexec/whaledeck-platform-revisions.py)
  if [[ $target == already-running ]]; then
    log "The recovered release is already running: $release_source_revision."
    return
  fi
  [[ $target == recover ]]
  export WHALEDECK_BUILD_REVISION=$release_source_revision
  mkdir -m 0700 -- "$selected"
  materialize_release_checkout master "$selected" whaledeck.bundle "$release_source_revision"
  check_source_layout "$selected" "$release_source_revision"
  local compose=(docker compose --project-directory "$source_dir"
    --env-file "$source_dir/.env" --env-file "$source_dir/.images.env" -f "$selected/compose.yml")
  if [[ -e $https_env || -L $https_env ]]; then
    [[ -f $https_env && ! -L $https_env && -O $https_env && $(stat -c '%a' "$https_env") == 600 ]] ||
      fail 'HTTPS Gateway settings must be a root-owned 0600 regular file.'
    compose+=(--env-file "$https_env" -f "$selected/compose.workspace-ide.yml")
  fi
  "${compose[@]}" --profile tools config --quiet
  start_release_maintenance rollback rollingBack
  load_release_images
  chmod -R u=rwX,go=rX -- "$release_directory/host/agent" "$release_directory/host/maintenance"
  "$selected/deploy/host/install.sh" "$release_directory/host"
  "${compose[@]}" up -d --pull never --no-build --force-recreate --wait --wait-timeout 180
  finish_release_maintenance rollback
  log "Recovered and verified running Whale Deck release: $release_source_revision."
}

materialize_release_checkout() {
  local branch=$1 checkout=$2 bundle=$3 revision=$4
  git -c init.templateDir= -C "$checkout" init --quiet --initial-branch "$branch"
  printf '%s\n' "$revision" > "$checkout/.git/shallow"
  git -C "$checkout" bundle unbundle "$release_directory/repositories/$bundle" >/dev/null
  git -C "$checkout" update-ref "refs/heads/$branch" "$revision"
  git -c core.hooksPath=/dev/null -C "$checkout" reset --hard --quiet HEAD
  git -C "$checkout" fsck --full --no-dangling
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
    materialize_release_checkout "$branch" "$temporary_checkout" "$bundle" "$revision"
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
  # Seven entries are retained for explicit recovery of older qualified releases.
  [[ ${#lock[@]} == "${#keys[@]}" || ${#lock[@]} == $((${#keys[@]} + 1)) ]] || fail 'Release database image lock is incomplete.'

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
  release_site_images=()
  if [[ ${#lock[@]} == $((${#keys[@]} + 1)) ]]; then
    read -r lock_key locked_image manifest extra <<< "${lock[${#keys[@]}]}"
    [[ $lock_key == SITE_RUNTIME_IMAGE && -z $extra &&
       $locked_image =~ ^[a-zA-Z0-9][a-zA-Z0-9._:/-]*@sha256:[a-f0-9]{64}$ && $manifest =~ ^[a-f0-9]{64}$ ]] ||
      fail 'SITE_RUNTIME_IMAGE differs from the verified release image lock.'
    release_site_images=("SITE_RUNTIME_IMAGE=whaledeck-release/site_runtime_image:$manifest")
  fi
}

report_image_space() {
  local stage=$1 report status=0
  report=$(python3 -B -I "$installer_root/deploy/install/validate-host.py" docker-storage) || status=$?
  if [[ -n $report ]]; then
    log "Docker storage $stage: $report"
  else
    log "Docker storage $stage: unavailable."
  fi
  return "$status"
}

load_release_archive() {
  local filename=$1 started
  report_image_space "before $filename" ||
    fail "Cannot import $filename. Check the local Docker engine, free space, inodes and mount permissions."
  started=$SECONDS
  log "Importing $filename into Docker."
  if ! docker image load --input "$release_directory/images/$filename"; then
    local elapsed=$((SECONDS - started))
    report_image_space "after failed $filename" || true
    fail "Docker could not import $filename after ${elapsed}s."
  fi
  log "Docker imported $filename in $((SECONDS - started))s."
  report_image_space "after $filename" ||
    fail "Cannot continue after importing $filename. Check Docker storage."
  # Shared layers make archive sizes a poor estimate. Recheck the selected
  # runtime and backup filesystems before the next archive or service start.
  validate_release_storage
}

load_release_images() {
  local image key image_file source_revision manifest identity
  local services=(gateway api worker migrator)
  image_file="$database_dir/.images.env"
  if [[ ! -e $image_file && ! -L $image_file ]]; then image_file="$database_dir/.images.env.example"; fi
  read_release_database_images "$image_file"

  load_release_archive containers.tar
  log 'Checking image identities and platforms.'
  for image in "${release_database_images[@]}" "${release_site_images[@]}"; do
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
  load_release_purchase_image
  load_release_site_examples
}

load_release_site_examples() {
  local catalog="$release_directory/images/site-examples/catalog.json" name expected identity pinned
  [[ -f $catalog ]] || return 0
  [[ $release_architecture == amd64 ]] || fail 'Site examples require Linux amd64.'
  pinned=$(python3 -I - "$catalog" <<'PY'
import json
import re
import sys

with open(sys.argv[1], 'rb') as stream:
    catalog = json.loads(stream.read(16385))
if catalog['platform'] != 'linux/amd64':
    sys.exit('Unsupported site example platform.')
for name in ('dotnet', 'node', 'python'):
    image = catalog['images'][name]['manifest']
    if not re.fullmatch(r'sha256:[0-9a-f]{64}', image):
        sys.exit('Invalid site image digest.')
    print(name, image)
PY
  ) || fail 'Cannot read the verified site catalog.'
  while read -r name expected; do
    load_release_archive "site-examples/$name.oci.tar"
    identity=$(docker image inspect --platform linux/amd64 --format '{{.Id}} {{.Os}}/{{.Architecture}} {{.Config.User}}' "$expected") ||
      fail "The $name site example is missing after loading."
    [[ $identity == "$expected linux/amd64 1000:1000" ]] ||
      fail "The $name site example does not match its catalog entry."
  done <<< "$pinned"
  log 'The three site example images are available. No example was started.'
}

load_release_purchase_image() {
  local metadata="$release_directory/applications/purchase-list-generator/metadata.json" expected identity
  [[ -f $metadata ]] || return 0
  # The complete optional payload and its bounded metadata were verified before staging.
  expected=$(python3 -I - "$metadata" "$release_architecture" <<'PY'
import json
import re
import sys

with open(sys.argv[1], 'rb') as stream:
    data = stream.read(1024 * 1024 + 1)
if len(data) > 1024 * 1024:
    sys.exit('Purchase application metadata exceeds its size limit.')
value = json.loads(data)
image = value.get('imageId')
if (sys.argv[2] != 'amd64' or value.get('platform') != 'linux/amd64' or
        not isinstance(image, str) or not re.fullmatch(r'sha256:[a-f0-9]{64}', image)):
    sys.exit('Purchase application image identity or platform is invalid.')
print(image)
PY
  )
  load_release_archive purchase-list-generator.tar
  identity=$(docker image inspect --platform "linux/$release_architecture" --format '{{.Id}} {{.Os}}/{{.Architecture}}' "$expected") ||
    fail 'The bundled purchase image is unavailable after loading.'
  [[ $identity == "$expected linux/$release_architecture" ]] ||
    fail 'The bundled purchase image does not match its complete identity and platform.'
  log 'The bundled purchase image is available. Existing purchase data and services were not changed.'
}
