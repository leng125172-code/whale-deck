#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

installer_version="0.1.0"
install_root="${WHALEDECK_INSTALL_ROOT:-/data/GitRepos}"
install_root_explicit=false
if [[ -n ${WHALEDECK_INSTALL_ROOT:-} ]]; then install_root_explicit=true; fi
database_repository="${WHALEDECK_DATABASE_REPOSITORY:-https://github.com/leng125172-code/database-platform.git}"
database_branch="${WHALEDECK_DATABASE_BRANCH:-main}"
source_repository="${WHALEDECK_SOURCE_REPOSITORY:-https://github.com/leng125172-code/whale-deck.git}"
source_branch="${WHALEDECK_SOURCE_BRANCH:-master}"
configure_mirror="${WHALEDECK_CONFIGURE_MIRROR:-}"
registry_mirror="${WHALEDECK_REGISTRY_MIRROR:-}"
non_interactive=false
prepare_only=false
dependencies_only=false
dry_run=false
verify_release=""
online_release=""
offline_release=""
release_sha256=""
release_sha256_file=""
upgrade_release=false
recover_release=false
install_owner="${SUDO_USER:-root}"
log_file="/var/log/whaledeck-install.log"
authentik_state_dir="/var/lib/whaledeck-install"
instance_host="${WHALEDECK_INSTALL_HOST:-}"
instance_external_host="${WHALEDECK_INSTALL_EXTERNAL_HOST:-}"
managed_data_root="${WHALEDECK_MANAGED_DATA_ROOT:-}"
runtime_root="${WHALEDECK_RUNTIME_ROOT:-}"
backup_root="${WHALEDECK_BACKUP_ROOT:-}"
storage_mode="${WHALEDECK_STORAGE_MODE:-}"
initialize_existing_storage=false
review_parent_mounts=false
reviewed_parent_set=
resource_profile="${WHALEDECK_INSTALL_RESOURCE_PROFILE:-}"

usage() {
  cat <<'EOF'
Whale Deck staged installer

Usage: sudo ./install.sh [options]
  --non-interactive        Never prompt; required values come from environment.
  --prepare-only           Stop after package and Docker preparation.
  --dependencies-only      Stop after database-platform is healthy.
  --resource-profile NAME  Fresh resource template: legacy or compact; retain installed settings.
  --check-host             Check the release platform, CPU profiles and default storage without Docker or network.
  --check-storage          Check fresh runtime and backup capacity only. Optional flags:
                           --runtime-root PATH --backup-root PATH --storage-mode MODE
  --dry-run                Print stages without network, root access or changes.
  --verify-release FILE    Verify a prebuilt release without installing it.
  --online URL            Download the prebuilt release over HTTPS and install it.
  --offline FILE          Install a local prebuilt release without downloading.
  --release-sha256 SHA256  Expected complete archive checksum in release modes.
  --release-sha256-file FILE  Read that checksum from a trusted local file instead.
  --upgrade               Fast-forward an installed system from a prebuilt release.
  --recover-previous      Redeploy the recorded previous version from its prebuilt release.
  --install-root PATH      Repository parent (registered instance, else /data/GitRepos).
  --data-root PATH         Managed application/file root (existing instance preserved; fresh host /var/lib/whaledeck-data).
  --runtime-root PATH      Database/cache runtime namespace (existing instance, else /var/lib/whaledeck-storage/runtime).
  --backup-root PATH       Persistent backup namespace (existing instance, else /var/lib/whaledeck-storage/persistent).
  --storage-mode MODE      local-retention or separate-filesystems; new hosts default to local-retention.
  --review-parent-mounts   Interactively review parent bind mounts for this installation only.
  --initialize-existing-storage  Explicitly register an existing unregistered database environment; never migrate it.
  --host HOST              Panel host or IP; automatically inspected when omitted.
  --external-host HOST     Optional second host; defaults to the selected host.
  --database-branch NAME   database-platform branch (default main).
  --source-branch NAME     Whale Deck branch (default master).
  --configure-mirror y|n  Merge a registry mirror into daemon.json.
  --mirror-url URL         Registry mirror, for example a Xuanyuan tenant URL.
  -h, --help               Show this help.
EOF
}

# A read-only request must never fall through to installation, even with other options.
for option in "$@"; do
  if [[ $option == --check-storage || $option == --check-storage=* ]]; then
    [[ $1 == --check-storage ]] || { echo 'Put --check-storage first and use only storage options.' >&2; exit 2; }
    shift
    installer_root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
    exec python3 -B -I "$installer_root/deploy/install/storage-plan.py" check-storage "$@"
  fi
  if [[ $option == --check-host ]]; then
    (( $# == 1 )) || { echo 'Run --check-host on its own.' >&2; exit 2; }
    installer_root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
    exec python3 -B -I "$installer_root/deploy/install/resource-plan.py" check-host
  fi
done

while (($#)); do
  case "$1" in
    --non-interactive) non_interactive=true ;;
    --prepare-only) prepare_only=true ;;
    --dependencies-only) dependencies_only=true ;;
    --resource-profile) resource_profile=${2:?missing value}; shift ;;
    --dry-run) dry_run=true ;;
    --verify-release) verify_release=${2:?missing value}; shift ;;
    --online) online_release=${2:?missing value}; shift ;;
    --offline) offline_release=${2:?missing value}; shift ;;
    --release-sha256|--release-sha256-file)
      if [[ -n $release_sha256 || -n $release_sha256_file ]]; then
        echo 'Specify the release checksum only once.' >&2
        exit 2
      fi
      if [[ $1 == --release-sha256 ]]; then
        release_sha256=${2:?missing value}
      else
        release_sha256_file=${2:?missing value}
      fi
      shift ;;
    --upgrade) upgrade_release=true ;;
    --recover-previous) recover_release=true ;;
    --install-root) install_root=${2:?missing value}; install_root_explicit=true; shift ;;
    --data-root) managed_data_root=${2:?missing value}; shift ;;
    --runtime-root) runtime_root=${2:?missing value}; shift ;;
    --backup-root) backup_root=${2:?missing value}; shift ;;
    --storage-mode) storage_mode=${2:?missing value}; shift ;;
    --initialize-existing-storage) initialize_existing_storage=true ;;
    --review-parent-mounts) review_parent_mounts=true ;;
    --host) instance_host=${2:?missing value}; shift ;;
    --external-host) instance_external_host=${2:?missing value}; shift ;;
    --database-branch) database_branch=${2:?missing value}; shift ;;
    --source-branch) source_branch=${2:?missing value}; shift ;;
    --configure-mirror) configure_mirror=${2:?missing value}; shift ;;
    --mirror-url) registry_mirror=${2:?missing value}; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1" >&2; usage; exit 2 ;;
  esac
  shift
done

[[ $install_root == /* && $install_root != / && $install_root != /root && $install_root != /home ]] || { echo 'Use an absolute, dedicated repository parent directory.' >&2; exit 2; }
[[ -z $configure_mirror || $configure_mirror =~ ^[yYnN]$ ]] || { echo 'Mirror choice must be y or n.' >&2; exit 2; }
[[ -z $storage_mode || $storage_mode == local-retention || $storage_mode == separate-filesystems ]] || {
  echo 'Storage mode must be local-retention or separate-filesystems.' >&2; exit 2;
}
[[ -z $resource_profile || $resource_profile == legacy || $resource_profile == compact ]] || {
  echo 'Resource profile must be legacy or compact.' >&2; exit 2;
}
for storage_path in "$runtime_root" "$backup_root"; do
  if [[ -n $storage_path ]]; then
    [[ $storage_path =~ ^/([A-Za-z0-9._-]+/)+[A-Za-z0-9._-]+$ && $storage_path != */../* && $storage_path != */./* &&
       $storage_path != */.. && $storage_path != */. ]] || { echo 'Use a canonical absolute storage namespace.' >&2; exit 2; }
  fi
done
release_modes=0
for release_option in "$verify_release" "$online_release" "$offline_release"; do
  [[ -z $release_option ]] || release_modes=$((release_modes + 1))
done
if (( release_modes > 1 )); then
  echo 'Choose exactly one of --online, --offline and --verify-release.' >&2
  exit 2
fi
if [[ -n $release_sha256_file ]]; then
  (( release_modes == 1 )) || { echo '--release-sha256-file requires a release mode.' >&2; exit 2; }
  if ! release_sha256=$(python3 -I - "$release_sha256_file" <<'CHECKSUM'
import os, re, stat, sys

try:
    fd = os.open(sys.argv[1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_NOCTTY)
    if not stat.S_ISREG(os.fstat(fd).st_mode):
        sys.exit(2)
    with os.fdopen(fd, 'rb') as stream:
        data = stream.read(67)
except OSError:
    sys.exit(2)
if not re.fullmatch(rb'[a-f0-9]{64}(?:\r?\n)?', data):
    sys.exit(2)
print(data[:64].decode('ascii'))
CHECKSUM
  ); then
    echo 'Use a readable regular checksum file containing one lowercase SHA-256 digest.' >&2
    exit 2
  fi
fi
if (( release_modes == 1 )) && [[ ! $release_sha256 =~ ^[a-f0-9]{64}$ ]]; then
  echo 'Release modes require --release-sha256 with 64 lowercase hexadecimal characters.' >&2
  exit 2
fi
if [[ -n $verify_release ]]; then
  [[ $prepare_only == false && $dependencies_only == false && $upgrade_release == false && $recover_release == false && -z $resource_profile ]] || {
    echo 'Release verification does not take installation stage options.' >&2; exit 2;
  }
  if [[ $dry_run == true ]]; then
    printf '%s\n' 'Verify the local release archive checksum, platform, repository revisions and contents.'
    exit 0
  fi
  installer_root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
  exec python3 -I "$installer_root/deploy/install/verify-release.py" verify --sha256 "$release_sha256" -- "$verify_release"
fi
release_mode=false
if [[ -n $online_release || -n $offline_release ]]; then
  release_mode=true
  [[ -z $online_release || $online_release =~ ^https://[^/?#[:space:]@]+/[^[:space:]]+$ ]] || {
    echo 'Use an HTTPS release URL without embedded credentials.' >&2; exit 2;
  }
  [[ $source_branch == master && $database_branch == main && ! $configure_mirror =~ ^[yY]$ ]] || {
    echo 'Release installation uses the pinned master/main revisions and does not configure registries.' >&2; exit 2;
  }
else
  [[ -z $release_sha256 ]] || { echo '--release-sha256 requires a release mode.' >&2; exit 2; }
fi
if [[ $review_parent_mounts == true && ( $non_interactive == true || $recover_release == true || $prepare_only == true ) ]]; then
  echo 'Parent mount review requires an interactive installation or upgrade.' >&2
  exit 2
fi
if [[ $upgrade_release == true && $recover_release == true ]]; then
  echo 'Choose either --upgrade or --recover-previous.' >&2
  exit 2
fi
if [[ $upgrade_release == true || $recover_release == true ]]; then
  [[ $release_mode == true && $prepare_only == false && $dependencies_only == false ]] || {
    echo 'Release maintenance requires a full release installation at the registered repository paths.' >&2
    exit 2
  }
fi
if [[ $dry_run == true ]]; then
  printf '%s\n' 'Read-only storage preflight: preserve registration/private paths, attest mounts and combine reserves on shared filesystems.'
  if [[ -n $resource_profile ]]; then printf 'Resource profile: %s; existing private settings must agree.\n' "$resource_profile"; fi
  if [[ $release_mode == true ]]; then
    printf '%s\n' 'Acquire the installer lock and check the workstation storage.'
    if [[ -n $online_release ]]; then printf '%s\n' 'Download the HTTPS release archive.'; fi
    printf '%s\n' 'Verify and stage the release archive for this platform.'
    printf '%s\n' 'Check the release declaration against the registered managed data layout.'
    if [[ $recover_release == true ]]; then
      printf '%s\n' 'Verify the recorded rollback target and installed database image pins.' \
        'Redeploy the bundled Whale Deck host artifacts and application images.' \
        'Verify the running revision and complete the rollback ledger.'
      exit 0
    fi
    if [[ $upgrade_release == true ]]; then
      printf '%s\n' 'Check both installed checkouts and verify offline fast-forward ancestry.'
    fi
    printf '%s\n' 'Install prerequisite packages from the release archive.'
    [[ $prepare_only == true ]] && exit 0
    printf '%s\n' 'Restore the pinned database-platform checkout and start its bundled images.'
    [[ $dependencies_only == true ]] && exit 0
    printf '%s\n' 'Restore the pinned Whale Deck checkout, install host services, migrate and start the bundled images.'
    exit 0
  fi
  printf '%s\n' '1. Inspect Linux, systemd, storage and existing tools.' '2. Check package sources; measure HTTP response time.' '3. Install missing CLI tools and Docker plugins.' '4. Optionally merge registry mirrors with validation and rollback.'
  [[ $prepare_only == true ]] && exit 0
  printf '5. Clone/update database-platform (%s) under %s.\n' "$database_branch" "$install_root"
  if [[ $dependencies_only == false ]]; then printf '   Clone/update Whale Deck (%s) and check the immutable source layout declaration.\n' "$source_branch"; fi
  printf '%s\n' '6. Prepare private settings, storage and database-platform-* dependencies.'
  [[ $dependencies_only == true ]] && exit 0
  printf '%s\n' '7. Validate Whale Deck settings, build host services/images, migrate and deploy.'
  exit 0
fi

log() { printf '[Whale Deck] %s\n' "$*"; if [[ -f $log_file && -w $log_file ]]; then printf '[Whale Deck] %s\n' "$*" >> "$log_file"; fi; }
fail() { log "ERROR: $*"; exit 1; }
on_error() { log "Installation stopped at line $1. Correct the issue and rerun; completed stages are reusable."; }
trap 'on_error "$LINENO"' ERR

[[ $EUID -eq 0 ]] || fail 'Run the installer with sudo.'
[[ -r /etc/os-release ]] || fail '/etc/os-release is missing.'
# shellcheck disable=SC1091
source /etc/os-release
case "$ID" in ubuntu|debian) ;; *) fail "Unsupported distribution: $ID" ;; esac
command -v systemctl >/dev/null 2>&1 || fail 'systemd is required.'
installer_root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=deploy/install/release-install.sh
source "$installer_root/deploy/install/release-install.sh"
acquire_install_lock /run/lock
install -d -m 0755 "$(dirname "$log_file")"
touch "$log_file"
chmod 0600 "$log_file"
if (( $(stat -c %s "$log_file") > 1048576 )); then mv -f "$log_file" "$log_file.1"; touch "$log_file"; chmod 0600 "$log_file"; fi
log "Installer V$installer_version on $PRETTY_NAME"

ask_yes_no() {
  local prompt=$1 default=${2:-n} answer
  if [[ $non_interactive == true ]]; then
    [[ $default =~ ^[yY]$ ]]
    return
  fi
  local choices='y/N'
  [[ $default == y ]] && choices='Y/n'
  read -r -p "$prompt [$choices] " answer
  answer=${answer:-$default}
  [[ $answer =~ ^[yY]$ ]]
}

probe_url() {
  local name=$1 url=$2 result
  result=$(curl -LIsS -o /dev/null --connect-timeout 4 --max-time 8 -w '%{http_code} %{time_total}' "$url" 2>/dev/null || true)
  [[ -n $result ]] && log "Source probe $name: $result" || log "Source probe $name: unavailable"
}

install_base_tools() {
  export DEBIAN_FRONTEND=noninteractive
  apt-get update
  local missing=() package
  for package in ca-certificates curl git gnupg jq openssl python3 python3-requests rsync tar xz-utils sudo; do
    if ! dpkg-query -W -f='${Status}' "$package" 2>/dev/null | grep -qx 'install ok installed'; then missing+=("$package"); fi
  done
  ((${#missing[@]} == 0)) || apt-get install -y --no-install-recommends "${missing[@]}"
}

ensure_docker_source() {
  if grep -RqsE 'download.docker.com|docker-ce/linux' /etc/apt/sources.list.d /etc/apt/sources.list 2>/dev/null; then return; fi
  log 'Adding the official Docker apt source.'
  install -m 0755 -d /etc/apt/keyrings
  curl -fsSL "https://download.docker.com/linux/$ID/gpg" -o /etc/apt/keyrings/docker.asc
  chmod 0644 /etc/apt/keyrings/docker.asc
  local codename=${VERSION_CODENAME:?distribution codename is missing}
  printf 'deb [arch=%s signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/%s %s stable\n' \
    "$(dpkg --print-architecture)" "$ID" "$codename" > /etc/apt/sources.list.d/docker.list
}

ensure_toolchain() {
  ensure_docker_source
  export DEBIAN_FRONTEND=noninteractive
  apt-get update
  if ! command -v docker >/dev/null 2>&1; then
    apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
  fi
  if ! docker compose version >/dev/null 2>&1; then apt-get install -y docker-compose-plugin; fi
  if ! docker buildx version >/dev/null 2>&1; then apt-get install -y docker-buildx-plugin; fi
  systemctl enable --now docker
  docker version >/dev/null
  docker compose version >/dev/null
  git --version >/dev/null
}

configure_registry_mirror() {
  local daemon=/etc/docker/daemon.json current="" answer_default=n
  if [[ -r $daemon ]]; then
    current=$(jq -r '.["registry-mirrors"][0] // empty' "$daemon")
  fi
  if [[ -n $current && -z $registry_mirror ]]; then registry_mirror=$current; fi
  if [[ -z $configure_mirror ]]; then
    [[ $non_interactive == false ]] && answer_default=y
    if ask_yes_no 'Configure or preserve a Docker registry accelerator?' "$answer_default"; then configure_mirror=y; else configure_mirror=n; fi
  fi
  [[ $configure_mirror =~ ^[yY]$ ]] || { log 'Docker mirror configuration skipped.'; return; }
  if [[ -z $registry_mirror && $non_interactive == false ]]; then
    read -r -p 'Registry mirror URL (Xuanyuan tenant URL recommended): ' registry_mirror
  fi
  [[ $registry_mirror =~ ^https?://[^[:space:]]+$ ]] || fail 'A valid HTTP(S) registry mirror URL is required.'

  install -d -m 0755 /etc/docker
  local backup temporary
  backup="/etc/docker/daemon.json.whaledeck.$(date +%Y%m%d%H%M%S).bak"
  temporary=$(mktemp /etc/docker/daemon.json.whaledeck.XXXXXX)
  if [[ -r $daemon ]]; then
    cp -a "$daemon" "$backup"
    jq --arg mirror "${registry_mirror%/}" '.["registry-mirrors"] = ((.["registry-mirrors"] // []) + [$mirror] | unique)' "$daemon" > "$temporary"
  else
    backup=""
    jq -n --arg mirror "${registry_mirror%/}" '{"registry-mirrors":[$mirror]}' > "$temporary"
  fi
  dockerd --validate --config-file "$temporary" >/dev/null
  if [[ -r $daemon ]] && diff -q <(jq -S . "$daemon") <(jq -S . "$temporary") >/dev/null; then
    rm -f "$temporary"
    log 'Requested accelerator is already configured; no restart needed.'
    return
  fi
  install -o root -g root -m 0644 "$temporary" "$daemon"
  rm -f "$temporary"
  if ! systemctl restart docker || ! wait_for_docker; then
    if [[ -n $backup ]]; then install -o root -g root -m 0644 "$backup" "$daemon"; else rm -f /etc/docker/daemon.json; fi
    systemctl restart docker || true
    fail 'Docker rejected the accelerator configuration; the previous file was restored.'
  fi
  log 'Docker registry accelerator configured and validated.'
}

wait_for_docker() {
  local attempt
  for attempt in {1..30}; do
    if docker info >/dev/null 2>&1; then return 0; fi
    sleep 2
  done
  return 1
}

as_owner() {
  if [[ $install_owner == root ]]; then "$@"; else runuser -u "$install_owner" -- "$@"; fi
}

prepare_repository_parent() {
  # With umask 077, install -d may create /data as root-only. Grant
  # traversal only on a newly created default ancestor, never an existing one.
  if [[ $install_root == /data/GitRepos && ! -e /data && ! -L /data ]]; then
    mkdir -m 0711 -- /data
  fi
  install -d -o "$install_owner" -g "$(id -gn "$install_owner")" -m 0755 "$install_root"
  as_owner test -x "$install_root" ||
    fail 'The checkout owner cannot traverse the repository parent. Check ancestor directory permissions.'
}

canonical_repository() {
  local value=${1%.git}
  value=${value#git@github.com:}
  value=${value#ssh://git@github.com/}
  value=${value#https://github.com/}
  value=${value#http://github.com/}
  printf '%s\n' "${value,,}"
}

clone_or_update() {
  local repository=$1 branch=$2 destination=$3 layout_check=${4:-false} candidate
  if [[ -d $destination/.git ]]; then
    local actual_origin
    actual_origin=$(as_owner git -C "$destination" remote get-url origin)
    [[ $(canonical_repository "$actual_origin") == $(canonical_repository "$repository") ]] || fail "Repository origin does not match the configured source: $destination"
    [[ -z $(as_owner git -C "$destination" status --porcelain) ]] || fail "Repository has local changes: $destination"
    if as_owner timeout 30 git -C "$destination" fetch origin "$branch"; then
      if [[ $layout_check == true || $layout_check == database ]]; then
        candidate=$(as_owner git -C "$destination" rev-parse FETCH_HEAD)
        if [[ $layout_check == database ]]; then check_database_source_layout "$destination" "$candidate"
        else check_source_layout "$destination" "$candidate"; fi
      fi
      as_owner git -C "$destination" checkout "$branch"
      as_owner git -C "$destination" merge --ff-only FETCH_HEAD
    else
      [[ $(as_owner git -C "$destination" branch --show-current) == "$branch" ]] || fail "Remote is unavailable and the existing checkout is not on $branch: $destination"
      as_owner git -C "$destination" rev-parse --verify HEAD >/dev/null
      log "Remote update unavailable; using the existing clean $branch checkout at $destination."
    fi
  elif [[ -e $destination ]]; then
    fail "Destination exists but is not a Git repository: $destination"
  else
    as_owner git clone --branch "$branch" --single-branch "$repository" "$destination"
  fi
}

report_dependency_failure() {
  local rc=$1 name line
  local fields='{{.Name}} {{.State.Status}} {{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}} {{.RestartCount}} {{.State.ExitCode}} {{.State.OOMKilled}}'
  # Inspect known containers only. Health probe output and environment can contain credentials.
  local pattern='^/database-platform-(postgres|mariadb|mongodb|sqlserver|valkey|valkey72|authentik-server|authentik-worker) (created|restarting|running|removing|paused|exited|dead) (starting|healthy|unhealthy|none) ([0-9]+) ([0-9]+) (true|false)$'
  log "Stage 6/7 dependency setup failed (exit $rc). Container state at failure:"
  while IFS= read -r line; do
    [[ $line =~ $pattern ]] || continue
    name=${BASH_REMATCH[1]}
    log "$name status=${BASH_REMATCH[2]} health=${BASH_REMATCH[3]} restarts=${BASH_REMATCH[4]} exit=${BASH_REMATCH[5]} oomKilled=${BASH_REMATCH[6]}"
  done < <(timeout -k 2s 8s docker container inspect --format "$fields" \
    database-platform-{postgres,mariadb,mongodb,sqlserver,valkey,valkey72,authentik-server,authentik-worker} 2>/dev/null || :)
  return "$rc"
}

deploy_dependencies() {
  local repository=$1
  if [[ $release_mode == true ]]; then
    (
      prepare_release_authentik "$repository"
      env DATABASE_PLATFORM_OFFLINE=1 "${release_database_images[@]}" "$repository/bootstrap/install-dependencies.sh" "${database_storage_arguments[@]}" ||
        report_dependency_failure "$?"
    )
  else
    "$repository/bootstrap/install-dependencies.sh" "${database_storage_arguments[@]}" ||
      report_dependency_failure "$?"
    "$repository/bootstrap/install-workstation-update-systemd.sh"
  fi
}

read_env_value() {
  local key=$1 file=$2
  awk -v key="$key" 'index($0, key "=") == 1 { print substr($0, length(key) + 2); exit }' "$file"
}

write_secret_setting() {
  local key=$1 value=$2
  # Compose supports single-quoted literal values (no $ interpolation).
  [[ $value != *$'\n'* && $value != *$'\r'* && $value != *"'"* ]] || fail "Unsupported characters in $key; use a private Compose .env file."
  printf "%s='%s'\n" "$key" "$value"
}

select_registered_repository_root() {
  if [[ $install_root_explicit == true ]]; then return; fi
  local entries key value registered_source=
  entries=$(python3 -I "$installer_root/deploy/host/whaledeck-repository-paths.py" environment) ||
    fail 'Could not read the installed repository registration.'
  while IFS=$'\t' read -r key value; do
    case "$key" in
      WHALEDECK_SOURCE_REPOSITORY_PATH) registered_source=$value ;;
      WHALEDECK_DATABASE_REPOSITORY_PATH) ;;
      *) fail 'Invalid repository registration response.' ;;
    esac
  done <<< "$entries"
  [[ -n $registered_source ]] || fail 'Missing installed source repository.'
  install_root=${registered_source%/whale-deck}
}

resolve_repository_paths() {
  select_registered_repository_root
  database_dir="$install_root/database-platform"
  source_dir="$install_root/whale-deck"
  python3 -I "$installer_root/deploy/host/whaledeck-repository-paths.py" validate --source "$source_dir" --database "$database_dir" ||
    fail 'The repository installation path conflicts with the installed instance.'
  local managed_options=() entries key value
  [[ -z $managed_data_root ]] || managed_options=(--data-root "$managed_data_root")
  entries=$(python3 -I "$installer_root/deploy/host/whaledeck-managed-paths.py" install-environment --runtime-env "$source_dir/.env" "${managed_options[@]}") ||
    fail 'The managed data location requires a valid dedicated path or an explicit migration of the installed instance.'
  while IFS=$'\t' read -r key value; do
    [[ $key == WHALEDECK_MANAGED_DATA_ROOT ]] || fail 'Invalid managed data registration response.'
    managed_data_root=$value
  done <<< "$entries"
  [[ -n $managed_data_root ]] || fail 'Missing managed data registration response.'
  for checkout in "$source_dir" "$database_dir"; do
    [[ $managed_data_root != "$checkout" && $managed_data_root != "$checkout/"* && $checkout != "$managed_data_root/"* ]] ||
      fail 'Managed data and source checkouts must use separate namespaces.'
  done
  export WHALEDECK_MANAGED_DATA_ROOT=$managed_data_root
}

resolve_instance_addresses() {
  export WHALEDECK_INSTALL_HOST="$instance_host" WHALEDECK_INSTALL_EXTERNAL_HOST="$instance_external_host"
  resolved_addresses=$(python3 -I "$installer_root/deploy/install/instance-addresses.py" environment --runtime-env "$source_dir/.env") ||
    fail 'Instance address preflight failed. Set --host and, if needed, --external-host; existing runtime addresses are preserved.'
  while IFS=$'\t' read -r key value; do export "$key=$value"; done <<< "$resolved_addresses"
  unset resolved_addresses
  export DATABASE_PLATFORM_AUTHENTIK_BOOTSTRAP_ORIGIN="$WHALEDECK_AUTHENTIK_URL"
}

prepare_website_runtime_installation() {
  [[ -n ${WHALEDECK_SITE_ALLOCATION_JSON:-} ]] || return 0
  [[ ${WHALEDECK_WEBSITES_ENABLED:-false} == true ]] || fail 'Explicit website listeners require WHALEDECK_WEBSITES_ENABLED=true.'
  if [[ $release_mode == true ]]; then
    [[ ${#release_site_images[@]} == 1 ]] || fail 'This release does not contain the pinned website runtime image.'
    WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE=${release_site_images[0]#*=}
  else
    WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE=$(awk 'index($0, "SITE_RUNTIME_IMAGE=") == 1 {print substr($0, 20); exit}' "$source_dir/deploy/sites/image.env")
    [[ $WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE =~ ^nginx:[A-Za-z0-9._-]+@sha256:[a-f0-9]{64}$ ]] || fail 'The source website image must use its immutable Nginx reference.'
    if ! docker image inspect "$WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE" >/dev/null 2>&1; then
      local site_platform
      case $(uname -m) in
        x86_64) site_platform=linux/amd64 ;;
        aarch64) site_platform=linux/arm64 ;;
        *) fail 'This host architecture has no supported website image selection.' ;;
      esac
      docker pull --platform "$site_platform" "$WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE" || fail 'The pinned website image could not be obtained for this host.'
    fi
  fi
  [[ -n $WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE ]] || fail 'An existing immutable website runtime image is required.'
  export WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE
  python3 -B -I "$source_dir/deploy/host/configure-site-runtime.py" preflight --image-reference "$WHALEDECK_SITE_RUNTIME_IMAGE_REFERENCE"
}

write_runtime_environment() {
  local source_dir=$1 database_dir=$2
  local target="$source_dir/.env"
  if [[ -e $target || -L $target ]]; then
    [[ -f $target && ! -L $target && $(stat -c '%h' "$target") == 1 ]] || fail 'Existing Whale Deck settings must be a single-link regular file without aliases.'
    local existing_owner expected_owner source_owner
    existing_owner=$(stat -c '%u' "$target")
    expected_owner=$(id -u "$install_owner")
    source_owner=$(stat -c '%u' "$source_dir")
    [[ $existing_owner == 0 || $existing_owner == "$expected_owner" || $existing_owner == "$source_owner" ]] || fail 'Existing Whale Deck settings have an unexpected owner.'
    chmod 0600 "$target"
    log 'Using the existing Whale Deck .env without overwriting credentials.'
    return
  fi
  local website_enabled=${WHALEDECK_WEBSITES_ENABLED:-false}
  [[ $website_enabled == true || $website_enabled == false ]] || fail 'WHALEDECK_WEBSITES_ENABLED must be true or false.'
  local database_password valkey_password agent_gid
  database_password=$(read_env_value WHALEDECK_POSTGRES_PASSWORD "$database_dir/.env")
  valkey_password=$(read_env_value WHALEDECK_VALKEY_PASSWORD "$database_dir/.env")
  agent_gid=$(getent group whaledeck | cut -d: -f3)
  : "${database_password:?database-platform Whale Deck PostgreSQL credential is missing}"
  : "${valkey_password:?database-platform Whale Deck Valkey credential is missing}"
  : "${agent_gid:?whaledeck group is missing}"
  : "${WHALEDECK_OIDC_INTERNAL_AUTHORITY:?WHALEDECK_OIDC_INTERNAL_AUTHORITY is required}"
  : "${WHALEDECK_OIDC_INTERNAL_CLIENT_ID:?WHALEDECK_OIDC_INTERNAL_CLIENT_ID is required}"
  : "${WHALEDECK_OIDC_INTERNAL_CLIENT_SECRET:?WHALEDECK_OIDC_INTERNAL_CLIENT_SECRET is required}"
  : "${WHALEDECK_OIDC_EXTERNAL_AUTHORITY:?WHALEDECK_OIDC_EXTERNAL_AUTHORITY is required}"
  : "${WHALEDECK_OIDC_EXTERNAL_CLIENT_ID:?WHALEDECK_OIDC_EXTERNAL_CLIENT_ID is required}"
  : "${WHALEDECK_OIDC_EXTERNAL_CLIENT_SECRET:?WHALEDECK_OIDC_EXTERNAL_CLIENT_SECRET is required}"
  : "${WHALEDECK_AUTHENTIK_API_TOKEN:?WHALEDECK_AUTHENTIK_API_TOKEN is required}"
  : "${WHALEDECK_AUTHENTIK_ADMIN_GROUP_ID:?WHALEDECK_AUTHENTIK_ADMIN_GROUP_ID is required}"

  local temporary setting
  temporary=$(mktemp "$source_dir/.env.install.XXXXXX")
  {
    printf 'WHALEDECK_GATEWAY_UPSTREAM_PORT=18080\nAUTHENTIK_UPSTREAM_PORT=18081\n'
    printf 'WHALEDECK_AGENT_GID=%s\n' "$agent_gid"
    printf 'WHALEDECK_RUNTIME_UID=%s\n' "${WHALEDECK_RUNTIME_UID:-1654}"
    printf 'WHALEDECK_WEBSITES_ENABLED=%s\n' "$website_enabled"
    if [[ -n ${WHALEDECK_RESOURCE_PROFILE:-} ]]; then write_secret_setting WHALEDECK_RESOURCE_PROFILE "$WHALEDECK_RESOURCE_PROFILE"; fi
    # Explicit core limits have already passed the read-only host preflight.
    # Persist them only when creating a fresh private file; replay retains it.
    for setting in WHALEDECK_GATEWAY_CPU_LIMIT WHALEDECK_GATEWAY_MEMORY_LIMIT \
      WHALEDECK_API_CPU_LIMIT WHALEDECK_API_MEMORY_LIMIT \
      WHALEDECK_WORKER_CPU_LIMIT WHALEDECK_WORKER_MEMORY_LIMIT; do
      if [[ -v $setting ]]; then write_secret_setting "$setting" "${!setting}"; fi
    done
    printf 'WHALEDECK_DB_NAME=whaledeck\nWHALEDECK_DB_USER=whaledeck\nWHALEDECK_VALKEY_USER=whaledeck\n'
    write_secret_setting WHALEDECK_DB_PASSWORD "$database_password"
    write_secret_setting WHALEDECK_VALKEY_PASSWORD "$valkey_password"
    write_secret_setting WHALEDECK_OIDC_INTERNAL_AUTHORITY "$WHALEDECK_OIDC_INTERNAL_AUTHORITY"
    write_secret_setting WHALEDECK_OIDC_INTERNAL_CLIENT_ID "$WHALEDECK_OIDC_INTERNAL_CLIENT_ID"
    write_secret_setting WHALEDECK_OIDC_INTERNAL_CLIENT_SECRET "$WHALEDECK_OIDC_INTERNAL_CLIENT_SECRET"
    write_secret_setting WHALEDECK_OIDC_EXTERNAL_AUTHORITY "$WHALEDECK_OIDC_EXTERNAL_AUTHORITY"
    write_secret_setting WHALEDECK_OIDC_EXTERNAL_CLIENT_ID "$WHALEDECK_OIDC_EXTERNAL_CLIENT_ID"
    write_secret_setting WHALEDECK_OIDC_EXTERNAL_CLIENT_SECRET "$WHALEDECK_OIDC_EXTERNAL_CLIENT_SECRET"
    write_secret_setting WHALEDECK_AUTHENTIK_API_TOKEN "$WHALEDECK_AUTHENTIK_API_TOKEN"
    write_secret_setting WHALEDECK_AUTHENTIK_ADMIN_GROUP_ID "$WHALEDECK_AUTHENTIK_ADMIN_GROUP_ID"
    write_secret_setting WHALEDECK_PANEL_INTERNAL_ORIGIN "$WHALEDECK_PANEL_INTERNAL_ORIGIN"
    write_secret_setting WHALEDECK_PANEL_EXTERNAL_ORIGIN "$WHALEDECK_PANEL_EXTERNAL_ORIGIN"
    write_secret_setting WHALEDECK_ALLOWED_HOSTS "$WHALEDECK_ALLOWED_HOSTS"
    write_secret_setting WHALEDECK_AUTHENTIK_URL "$WHALEDECK_AUTHENTIK_URL"
    write_secret_setting WHALEDECK_GITLAB_URL "$WHALEDECK_GITLAB_URL"
    printf 'WHALEDECK_TITLE=Whale Deck\nWHALEDECK_BACKEND_VERSION=0.1.0\n'
  } > "$temporary"
  chown "$install_owner:$(id -gn "$install_owner")" "$temporary"
  chmod 0600 "$temporary"
  mv -T "$temporary" "$target"
}

log 'Stage 1/7: system preflight.'
database_dir="$install_root/database-platform"
source_dir="$install_root/whale-deck"
# Prebuilt modes require Python before staging. Source bootstrap can install
# that prerequisite first, before any Docker/service or credential changes.
if [[ $release_mode == true ]] || command -v python3 >/dev/null 2>&1; then
  resolve_repository_paths
  resolve_install_storage
fi

if [[ $release_mode == true ]]; then
  validate_release_storage
  stage_install_release
  check_release_layout
  # Account for the staged package before upgrade intent or service changes.
  validate_release_storage
  if [[ $recover_release == true ]]; then
    recover_previous_release
    exit 0
  fi
  resolve_instance_addresses
  if [[ $upgrade_release == true ]]; then
    check_running_mounts
    begin_release_upgrade
  fi
  log 'Stages 2–4/7: bundled prerequisites and Docker.'
  install_release_packages
else
  log 'Stage 2/7: package-source checks and latency probes.'
  install_base_tools
  resolve_repository_paths
  resolve_install_storage
  resolve_instance_addresses
  probe_url GitHub https://github.com/
  probe_url Docker https://download.docker.com/
  probe_url Microsoft https://packages.microsoft.com/
  [[ -n $registry_mirror ]] && probe_url RegistryMirror "$registry_mirror"
  if [[ $prepare_only == false ]]; then
    prepare_repository_parent
    log 'Verifying repository targets before starting Docker or creating credentials.'
    clone_or_update "$database_repository" "$database_branch" "$database_dir" database
    selected_database_revision=$(as_owner git -C "$database_dir" rev-parse HEAD)
    check_database_source_layout "$database_dir" "$selected_database_revision"
    if [[ $dependencies_only == false ]]; then
      clone_or_update "$source_repository" "$source_branch" "$source_dir" true
      selected_source_revision=$(as_owner git -C "$source_dir" rev-parse HEAD)
      check_source_layout "$source_dir" "$selected_source_revision"
    fi
    resolve_install_storage
  fi
  log 'Stage 3/7: required CLI and runtime installation.'
  ensure_toolchain
  log 'Stage 4/7: optional Docker accelerator configuration.'
  configure_registry_mirror
fi
[[ $prepare_only == true ]] && { log 'Preparation completed.'; exit 0; }

prepare_repository_parent

if [[ $upgrade_release != true ]]; then check_running_mounts; fi
log 'Stage 5/7: check repositories and prepare release images.'
if [[ $release_mode == true ]]; then
  if [[ $upgrade_release == true ]]; then
    advance_release_checkout "$database_repository" main "$database_dir" "$release_database_revision"
    advance_release_checkout "$source_repository" master "$source_dir" "$release_source_revision"
  else
    restore_release_checkout "$database_repository" main "$database_dir" database-platform.bundle "$release_database_revision"
    if [[ $dependencies_only == false ]]; then
      restore_release_checkout "$source_repository" master "$source_dir" whaledeck.bundle "$release_source_revision"
    fi
  fi
  log 'Repository checks passed.'
  load_release_images
else
  log 'Using the source targets verified before Docker preparation.'
fi
selected_database_revision=$(as_owner git -C "$database_dir" rev-parse HEAD)
check_database_source_layout "$database_dir" "$selected_database_revision"
if [[ $dependencies_only == false ]]; then
  selected_source_revision=$(as_owner git -C "$source_dir" rev-parse HEAD)
  check_source_layout "$source_dir" "$selected_source_revision"
fi

log 'Stage 6/7: database-platform dependency deployment.'
resolve_install_storage
deploy_dependencies "$database_dir"
[[ $dependencies_only == true ]] && { log 'All database-platform-* dependencies are healthy.'; exit 0; }

log 'Stage 7/7: Whale Deck host and service deployment.'
if [[ $release_mode == true ]]; then
  if [[ ! -e $source_dir/.images.env && ! -L $source_dir/.images.env ]]; then
    install -o "$install_owner" -g "$(id -gn "$install_owner")" -m 0600 "$source_dir/.images.env.example" "$source_dir/.images.env"
  fi
fi
# Tags in the example are for development. A release must supply immutable images.
[[ -r $source_dir/.images.env ]] || fail 'Create Whale Deck .images.env from .images.env.example and pin all base-image digests before deployment.'
for key in DOTNET_SDK_IMAGE ASPNET_IMAGE DOTNET_RUNTIME_IMAGE NODE_IMAGE NGINX_IMAGE; do
  image_reference=$(read_env_value "$key" "$source_dir/.images.env")
  [[ $image_reference =~ @sha256:[a-f0-9]{64}$ ]] || fail "$key must use an immutable sha256 digest in .images.env."
done
# Validate prerequisites before installing or restarting host services.
provisioned_environment="$authentik_state_dir/authentik-provision.env"
if [[ ! -r $source_dir/.env ]]; then
  if [[ -z ${WHALEDECK_OIDC_INTERNAL_CLIENT_ID:-} || -z ${WHALEDECK_OIDC_EXTERNAL_CLIENT_ID:-} || -z ${WHALEDECK_AUTHENTIK_API_TOKEN:-} ]]; then
    [[ ! -L ${provisioned_environment%/*} && ! -L $provisioned_environment ]] ||
      fail 'Authenticator provisioning state must use root-owned files.'
    install -d -o root -g root -m 0700 "${provisioned_environment%/*}"
    provision_options=(--defer-presentation)
    if [[ $release_mode == true && -f $authentik_state_dir/initial-authentik-password ]]; then
      provision_options+=(--bootstrap-oidc-defaults)
    fi
    for attempt in 1 2 3; do
      if timeout 120 "$source_dir/deploy/install/provision-authentik.sh" "${provision_options[@]}" "$provisioned_environment"; then
        break
      fi
      (( attempt < 3 )) || fail 'Authentik provisioning did not complete after three attempts. Rerun the same release to resume.'
      log "Authentik provisioning attempt $attempt failed. Retrying in 8 seconds."
      sleep 8
    done
    set -a
    # shellcheck disable=SC1090
    source "$provisioned_environment"
    set +a
  fi
  for key in WHALEDECK_OIDC_INTERNAL_AUTHORITY WHALEDECK_OIDC_INTERNAL_CLIENT_ID WHALEDECK_OIDC_INTERNAL_CLIENT_SECRET WHALEDECK_OIDC_EXTERNAL_AUTHORITY WHALEDECK_OIDC_EXTERNAL_CLIENT_ID WHALEDECK_OIDC_EXTERNAL_CLIENT_SECRET WHALEDECK_AUTHENTIK_API_TOKEN WHALEDECK_AUTHENTIK_ADMIN_GROUP_ID; do
    if [[ -z ${!key:-} && $non_interactive == false ]]; then
      read -r -s -p "$key: " "$key"
      printf '\n'
    fi
    [[ -n ${!key:-} ]] || fail "$key is required for the final stage. Use --dependencies-only to stop before Whale Deck deployment."
  done
fi
prepare_website_runtime_installation
WHALEDECK_BUILD_REVISION=$(git -c "safe.directory=$source_dir" -C "$source_dir" rev-parse HEAD)
export WHALEDECK_BUILD_REVISION
if [[ $release_mode == true ]]; then
  # Staged files are root-private. Installed libraries must be readable by the service users.
  chmod -R u=rwX,go=rX -- "$release_directory/host/agent" "$release_directory/host/maintenance"
  "$source_dir/deploy/host/install.sh" "$release_directory/host"
  install_release_runtimes
else
  "$source_dir/deploy/host/publish-and-install.sh"
fi
write_runtime_environment "$source_dir" "$database_dir"
if [[ -n ${WHALEDECK_SITE_ALLOCATION_JSON:-} ]]; then
  python3 -B -I "$source_dir/deploy/host/configure-site-runtime.py" enable-api
fi
compose=(docker compose --project-directory "$source_dir" --env-file "$source_dir/.env" --env-file "$source_dir/.images.env" -f "$source_dir/compose.yml")
https_gateway_env=/etc/whaledeck/https/gateway.env
if [[ -e $https_gateway_env || -L $https_gateway_env ]]; then
  if [[ ! -f $https_gateway_env || -L $https_gateway_env || ! -O $https_gateway_env ||
        $(stat -c '%a' "$https_gateway_env") != 600 ]]; then
    echo 'HTTPS Gateway settings must be a root-owned 0600 regular file.' >&2
    exit 2
  fi
  compose+=(--env-file "$https_gateway_env" -f "$source_dir/compose.workspace-ide.yml")
fi
"${compose[@]}" --profile tools config --quiet
if [[ $release_mode == true ]]; then
  "${compose[@]}" --profile tools run --rm --no-deps --pull never migrator
  "${compose[@]}" up -d --pull never --no-build --wait --wait-timeout 180
else
  bash "$source_dir/deploy/build-images.sh"
  "${compose[@]}" --profile tools run --rm --no-deps migrator
  "${compose[@]}" up -d --wait --wait-timeout 180
fi
if [[ -f $provisioned_environment ]]; then
  [[ ! -L ${provisioned_environment%/*} && ! -L $provisioned_environment && -O $provisioned_environment &&
     $(stat -c '%a' "$provisioned_environment") == 600 ]] ||
    fail 'Authentik provisioning state must be a root-owned 0600 regular file.'
  authentik_deadline=$((SECONDS + 180))
  until curl --fail --silent --max-time 20 --output /dev/null http://127.0.0.1:18081/-/health/ready/; do
    (( SECONDS < authentik_deadline )) || fail 'The local Authentik gateway did not become ready.'
    sleep 3
  done
  WHALEDECK_AUTHENTIK_INSTALL_GATEWAY=1 python3 "$source_dir/deploy/install/sync-authentik-presentation.py" --env-file "$provisioned_environment"
  WHALEDECK_AUTHENTIK_INSTALL_GATEWAY=1 python3 "$source_dir/deploy/install/sync-authentik-branding.py" --env-file "$provisioned_environment" --apply
  unlink "$provisioned_environment"
fi
if [[ $upgrade_release == true ]]; then finish_release_maintenance update; fi
log 'Whale Deck deployment completed. Host access remains HTTP/IP-only through the MaintenanceHost entry points.'
