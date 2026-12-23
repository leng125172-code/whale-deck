#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

[[ $EUID -eq 0 ]] || { echo 'Run this validator with sudo.' >&2; exit 1; }
python3 "$(dirname "$0")/validate-runtime.py" --installed /opt

assert_metadata() {
  local path=$1 expected=$2 actual
  actual=$(stat -c '%a:%U:%G' "$path")
  [[ $actual == "$expected" ]] || {
    printf 'Unexpected metadata for %s: expected %s, got %s\n' "$path" "$expected" "$actual" >&2
    exit 1
  }
}

assert_metadata /etc/whaledeck/repositories.json 640:root:whaledeck
assert_metadata /usr/local/libexec/whaledeck-repository-paths.py 750:root:root
python3 -I /usr/local/libexec/whaledeck-repository-paths.py validate
assert_metadata /etc/whaledeck/managed-paths.json 640:root:whaledeck
assert_metadata /usr/local/libexec/whaledeck-managed-paths.py 750:root:root
python3 -I /usr/local/libexec/whaledeck-managed-paths.py validate

for unit in whaledeck-agent.service whaledeck-maintenance.service; do
  systemctl is-enabled --quiet "$unit"
  systemctl is-active --quiet "$unit"
  [[ $(systemctl show "$unit" -p NRestarts --value) == 0 ]]
done
systemctl is-enabled --quiet whaledeck-maintenance.socket
systemctl is-active --quiet whaledeck-maintenance.socket
assert_metadata /etc/systemd/system/whaledeck-maintenance.socket '644:root:root'
[[ ! -L /etc/systemd/system/whaledeck-maintenance.socket ]]
cmp --silent "$(dirname "$0")/whaledeck-maintenance.socket" /etc/systemd/system/whaledeck-maintenance.socket
[[ $(systemctl show whaledeck-maintenance.socket -p Accept --value) == no ]]
[[ $(systemctl show whaledeck-maintenance.socket -p FileDescriptorName --value) == whaledeck-maintenance-http ]]
[[ " $(systemctl show whaledeck-maintenance.service -p TriggeredBy --value) " == *' whaledeck-maintenance.socket '* ]]
python3 - <<'PY'
from pathlib import Path
import os
import socket
import subprocess
import time

def sockets(pid):
    result = set()
    for path in Path('/proc', str(pid), 'fd').iterdir():
        try:
            result.add(os.readlink(path))
        except FileNotFoundError:
            pass
    return result

for attempt in range(30):
    pid = int(subprocess.check_output(['systemctl', 'show', 'whaledeck-maintenance.service',
        '-p', 'MainPID', '--value'], text=True).strip())
    listeners = {}
    if pid > 1:
        for line in Path('/proc', str(pid), 'net/tcp').read_text().splitlines()[1:]:
            fields = line.split()
            if fields[3] == '0A' and fields[1] in ('00000000:1F90', '00000000:1F91'):
                port = int(fields[1].split(':')[1], 16)
                assert port not in listeners, 'duplicate maintenance listener'
                listeners[port] = 'socket:[' + fields[9] + ']'
        if len(listeners) == 2 and set(listeners.values()) <= sockets(1) & sockets(pid):
            break
    time.sleep(1)
else:
    raise SystemExit('MAINTENANCE_INHERITED_LISTENERS_UNPROVEN')
for port in (8080, 8081):
    with socket.create_connection(('127.0.0.1', port), timeout=5):
        pass
print('Maintenance: PID 1 and live host share both accepting wildcard TCP listeners.')
PY

for attempt in {1..30}; do
  [[ -S /run/whaledeck/agent.sock ]] && break
  sleep 1
done
[[ -S /run/whaledeck/agent.sock ]]
assert_metadata /run/whaledeck '770:whaledeck-agent:whaledeck'
assert_metadata /run/whaledeck/agent.sock '660:whaledeck-agent:whaledeck'
assert_metadata /run/whaledeck/maintenance '770:whaledeck-agent:whaledeck'
assert_metadata /etc/whaledeck '750:root:whaledeck'
assert_metadata /etc/whaledeck/agent-capability.key '640:root:whaledeck'
assert_metadata /etc/whaledeck/resources.json '640:root:whaledeck'
assert_metadata /etc/whaledeck/agent.env '640:root:whaledeck'
assert_metadata /usr/local/libexec/whaledeck-privileged '750:root:root'
assert_metadata /var/lib/whaledeck-container-recycle-archives '700:root:root'
[[ ! -L /var/lib/whaledeck-container-recycle-archives ]]
assert_metadata /var/lib/whaledeck-container-recycle-restores/claims '700:root:root'
[[ ! -L /var/lib/whaledeck-container-recycle-restores/claims ]]
for archive_module in plan fences copies transport; do
  archive_path="/usr/local/libexec/whaledeck-container-recycle-archive-$archive_module.py"
  assert_metadata "$archive_path" '750:root:root'
  [[ ! -L $archive_path && $(stat -c %h "$archive_path") == 1 ]]
done
for retirement_state in /var/lib/whaledeck-container-recycle-archive-retirements /var/lib/whaledeck-container-recycle-archive-retirements/claims; do
  assert_metadata "$retirement_state" '700:root:root'
  [[ ! -L $retirement_state && $(realpath -e -- "$retirement_state") == "$retirement_state" ]]
  for retirement_original in /var/lib/whaledeck-container-recycling /var/lib/whaledeck-container-recycle-restores /var/lib/whaledeck-container-recycle-restores/claims /var/lib/whaledeck-container-recycle-purges /var/lib/whaledeck-container-recycle-archives; do
    [[ ! $retirement_state -ef $retirement_original ]]
  done
done
[[ ! /var/lib/whaledeck-container-recycle-archive-retirements -ef /var/lib/whaledeck-container-recycle-archive-retirements/claims ]]
for retirement_module in whaledeck-container-recycle-archive-retention.py whaledeck-container-recycle-archive-retirement-fences.py whaledeck-container-recycle-archive-retirements.py whaledeck-container-recycle-archive-retirement-transport.py whaledeck-container-recycle-retired-history.py whaledeck-container-recycle-archive-retirement-stop.py; do
  retirement_path="/usr/local/libexec/$retirement_module"
  assert_metadata "$retirement_path" '750:root:root'
  [[ -f $retirement_path && ! -L $retirement_path && $(stat -c %h "$retirement_path") == 1 ]]
  [[ $(sha256sum "$retirement_path" | cut -d ' ' -f1) == $(sha256sum "$(dirname "$0")/$retirement_module" | cut -d ' ' -f1) ]]
done
# End independent retirement validation.
assert_metadata /usr/local/libexec/whaledeck-platform-maintenance '750:root:root'
assert_metadata /usr/local/libexec/whaledeck-platform-revisions.py '750:root:root'
assert_metadata /usr/local/libexec/whaledeck-platform-control-recovery.py '750:root:root'
for maintenance_control in /usr/local/libexec/whaledeck-platform-maintenance /usr/local/libexec/whaledeck-platform-revisions.py /usr/local/libexec/whaledeck-platform-control-recovery.py; do
  [[ ! -L $maintenance_control && $(stat -c %h "$maintenance_control") == 1 ]]
done
assert_metadata /etc/systemd/system/whaledeck-platform-control-recovery.service '644:root:root'
assert_metadata /etc/systemd/system/whaledeck-platform-control-recovery.timer '644:root:root'
assert_metadata /etc/tmpfiles.d/whaledeck-platform-control.conf '644:root:root'
systemctl is-enabled --quiet whaledeck-platform-control-recovery.service
systemctl is-enabled --quiet whaledeck-platform-control-recovery.timer
systemctl is-active --quiet whaledeck-platform-control-recovery.timer
assert_metadata /usr/local/libexec/whaledeck-container-files.py '750:root:root'
[[ ! -L /usr/local/libexec/whaledeck-container-files.py && $(stat -c %h /usr/local/libexec/whaledeck-container-files.py) == 1 ]]
assert_metadata /var/lib/whaledeck-container-files '700:root:root'
[[ ! -L /var/lib/whaledeck-container-files ]]
for module in /usr/local/libexec/whaledeck-container-directories.py /usr/local/libexec/whaledeck-container-directory-transport.py /usr/local/libexec/whaledeck-container-file-write.py /usr/local/libexec/whaledeck-container-upload.py /usr/local/libexec/whaledeck-container-backups.py /usr/local/libexec/whaledeck-container-publish.py /usr/local/libexec/whaledeck-container-history.py /usr/local/libexec/whaledeck-container-history-transport.py /usr/local/libexec/whaledeck-container-restore.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L $module && $(stat -c %h "$module") == 1 ]]
done
assert_metadata /var/lib/whaledeck-container-uploads '700:root:root'
assert_metadata /var/lib/whaledeck-container-directories '700:root:root'
[[ ! -L /var/lib/whaledeck-container-directories ]]
assert_metadata /var/lib/whaledeck-container-permissions '700:root:root'
[[ ! -L /var/lib/whaledeck-container-permissions ]]
[[ ! -L /var/lib/whaledeck-container-recycling ]]
assert_metadata /var/lib/whaledeck-container-recycling '700:root:root'
for recycle_restore_state in /var/lib/whaledeck-container-recycle-restores /var/lib/whaledeck-container-recycle-restores/claims; do
  [[ ! -L $recycle_restore_state ]]
  assert_metadata "$recycle_restore_state" '700:root:root'
done
for module in /usr/local/libexec/whaledeck-container-permissions.py /usr/local/libexec/whaledeck-container-permission-transport.py /usr/local/libexec/whaledeck-container-recycling.py /usr/local/libexec/whaledeck-container-recycle-restores.py /usr/local/libexec/whaledeck-container-recycle-transport.py /usr/local/libexec/whaledeck-container-recycle-restore-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
assert_metadata /var/lib/whaledeck-container-recursive-permissions '700:root:root'
[[ ! -L /var/lib/whaledeck-container-recursive-permissions ]]
for module in /usr/local/libexec/whaledeck-container-recursive-permissions.py /usr/local/libexec/whaledeck-container-recursive-permission-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
assert_metadata /var/lib/whaledeck-container-recursive-ownership '700:root:root'
[[ ! -L /var/lib/whaledeck-container-recursive-ownership ]]
for module in /usr/local/libexec/whaledeck-container-recursive-ownership.py /usr/local/libexec/whaledeck-container-recursive-ownership-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
assert_metadata /var/lib/whaledeck-container-recursive-acl '700:root:root'
[[ ! -L /var/lib/whaledeck-container-recursive-acl ]]
for module in /usr/local/libexec/whaledeck-container-recursive-acl.py /usr/local/libexec/whaledeck-container-recursive-acl-transport.py /usr/local/libexec/whaledeck-container-recursive-acl-history.py /usr/local/libexec/whaledeck-container-recursive-acl-history-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
assert_metadata /var/lib/whaledeck-container-recursive-acl-restore '700:root:root'
[[ ! -L /var/lib/whaledeck-container-recursive-acl-restore ]]
for module in /usr/local/libexec/whaledeck-container-recursive-acl-restore.py /usr/local/libexec/whaledeck-container-recursive-acl-restore-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
assert_metadata /var/lib/whaledeck-container-acl '700:root:root'
[[ ! -L /var/lib/whaledeck-container-acl ]]
for module in /usr/local/libexec/whaledeck-container-acl.py /usr/local/libexec/whaledeck-container-acl-history.py /usr/local/libexec/whaledeck-container-acl-history-transport.py /usr/local/libexec/whaledeck-container-acl-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
# Read-only dependency probe: exact FD mount identity, initial user namespace,
# and actual POSIX ACL xattr support. A missing syscall is never assumed safe.
python3 -B -I - <<'ACL_DEPENDENCIES'
import errno, importlib.util, os
from pathlib import Path
spec = importlib.util.spec_from_file_location('whaledeck_acl_dependency_check', '/usr/local/libexec/whaledeck-container-acl-transport.py')
module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
assert os.stat('/proc/1/ns/user').st_ino == os.stat('/proc/self/ns/user').st_ino
paths_spec = importlib.util.spec_from_file_location('whaledeck_acl_managed_paths', '/usr/local/libexec/whaledeck-managed-paths.py')
paths = importlib.util.module_from_spec(paths_spec); paths_spec.loader.exec_module(paths)
fd = os.open(Path(paths.resolve()['dataRoot']) / 'apps', os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
try:
    module.require_unmapped(fd)
    try: os.getxattr(fd, 'system.posix_acl_access')
    except OSError as error:
        if error.errno != errno.ENODATA: raise
finally: os.close(fd)
ACL_DEPENDENCIES

assert_metadata /var/lib/whaledeck-container-ownership '700:root:root'
[[ ! -L /var/lib/whaledeck-container-ownership ]]
for module in /usr/local/libexec/whaledeck-container-ownership.py /usr/local/libexec/whaledeck-container-ownership-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
assert_metadata /var/lib/whaledeck-container-copies '700:root:root'
[[ ! -L /var/lib/whaledeck-container-copies ]]
for module in /usr/local/libexec/whaledeck-container-copy-scope.py /usr/local/libexec/whaledeck-container-copies.py /usr/local/libexec/whaledeck-container-copy-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
assert_metadata /var/lib/whaledeck-container-moves '700:root:root'
[[ ! -L /var/lib/whaledeck-container-moves ]]
for module in /usr/local/libexec/whaledeck-container-move-scope.py /usr/local/libexec/whaledeck-container-moves.py /usr/local/libexec/whaledeck-container-move-transport.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L "$module" && $(stat -c %h "$module") == 1 ]]
done
[[ ! -L /var/lib/whaledeck-container-uploads ]]
assert_metadata /usr/local/libexec/whaledeck-files.py '750:root:root'
for development_module in whaledeck-development-backing-check.py whaledeck-development-paths.py whaledeck-runtime-cache-paths.py whaledeck-development-storage.py whaledeck-development-lifecycle.py whaledeck-development-archives.py whaledeck-development-archive-operations.py whaledeck-development-archive-control.py whaledeck-development-archive-guard.py whaledeck-development-archive-transport.py whaledeck-development-retirement.py whaledeck-development-retirement-execution.py whaledeck-development-retirement-operations.py whaledeck-development-retirement-transport.py whaledeck-development-storage-transport.py whaledeck-development-project-quota.py whaledeck-development-quota-guard.py whaledeck-development-runner.py whaledeck-development-runner-control.py whaledeck-development-runner-postgres.py whaledeck-development-runner-ide.py whaledeck-development-runner-isolation.py whaledeck-development-rootfs.py whaledeck-development-unpack.py whaledeck-development-source.py whaledeck-development-provision.py whaledeck-development-images.py; do
  development_path="/usr/local/libexec/$development_module"
  assert_metadata "$development_path" '750:root:root'
  [[ -f $development_path && ! -L $development_path && $(stat -c %h "$development_path") == 1 ]]
  cmp -s -- "$development_path" "$(dirname "$0")/$development_module"
done
assert_metadata /var/lib/whaledeck-development '700:root:root'
for ide_command in whaledeck-development-preview.cjs whaledeck-development-local-ide.cjs; do
  ide_path="/usr/local/libexec/$ide_command"
  assert_metadata "$ide_path" '755:root:root'
  [[ -f $ide_path && ! -L $ide_path && $(stat -c %h "$ide_path") == 1 ]]
  cmp -s -- "$ide_path" "$(dirname "$0")/$ide_command"
done
ide_debug_path=/usr/local/libexec/whaledeck-development-local-ide-debug.cjs
assert_metadata "$ide_debug_path" '644:root:root'
[[ -f $ide_debug_path && ! -L $ide_debug_path && $(stat -c %h "$ide_debug_path") == 1 ]]
cmp -s -- "$ide_debug_path" "$(dirname "$0")/${ide_debug_path##*/}"
restore_operations=/var/lib/whaledeck-development-restore-operations
[[ -d $restore_operations && ! -L $restore_operations ]]
assert_metadata "$restore_operations" '700:root:root'
for other in /var/lib/whaledeck-development{,-archive-operations,-retirement-operations}; do
  [[ ! $restore_operations -ef $other ]]
done
[[ -d /var/lib/whaledeck-development-archive-operations && ! -L /var/lib/whaledeck-development-archive-operations ]]
assert_metadata /var/lib/whaledeck-development-archive-operations '700:root:root'
[[ -d /var/lib/whaledeck-development-retirement-operations && ! -L /var/lib/whaledeck-development-retirement-operations ]]
assert_metadata /var/lib/whaledeck-development-retirement-operations '700:root:root'
[[ ! /var/lib/whaledeck-development-retirement-operations -ef /var/lib/whaledeck-development-archive-operations && ! /var/lib/whaledeck-development-retirement-operations -ef /var/lib/whaledeck-development ]]
development_git=/usr/local/libexec/whaledeck-development-git.py
assert_metadata "$development_git" '755:root:root'
[[ -f $development_git && ! -L $development_git && $(stat -c %h "$development_git") == 1 ]]
cmp -s -- "$development_git" "$(dirname "$0")/whaledeck-development-git.py"
assert_metadata /etc/whaledeck/development-git.json '600:root:root'
[[ -f /etc/whaledeck/development-git.json && ! -L /etc/whaledeck/development-git.json &&
   $(stat -c %h /etc/whaledeck/development-git.json) == 1 ]]
assert_metadata /etc/whaledeck/development-git-credentials '700:root:root'
[[ -d /etc/whaledeck/development-git-credentials && ! -L /etc/whaledeck/development-git-credentials ]]
[[ ! -L /var/lib/whaledeck-development && -d /var/lib/whaledeck-development ]]
assert_metadata /usr/local/libexec/whaledeck-file-operations.py '750:root:root'
assert_metadata /usr/local/libexec/whaledeck-file-backups.py '750:root:root'
assert_metadata /usr/local/libexec/whaledeck-storage-paths.py '750:root:root'
[[ ! -L /usr/local/libexec/whaledeck-storage-paths.py && $(stat -c %h /usr/local/libexec/whaledeck-storage-paths.py) == 1 ]]
cmp -s -- /usr/local/libexec/whaledeck-storage-paths.py "$(dirname "$0")/whaledeck-storage-paths.py"
assert_metadata /usr/local/libexec/whaledeck-database-paths.py '750:root:root'
[[ ! -L /usr/local/libexec/whaledeck-database-paths.py && $(stat -c %h /usr/local/libexec/whaledeck-database-paths.py) == 1 ]]
cmp -s -- /usr/local/libexec/whaledeck-database-paths.py "$(dirname "$0")/whaledeck-database-paths.py"
assert_metadata /usr/local/libexec/whaledeck-file-archives.py '750:root:root'
for module in /usr/local/libexec/whaledeck-file-tree.py /usr/local/libexec/whaledeck-tree-copies.py /usr/local/libexec/whaledeck-tree-moves.py /usr/local/libexec/whaledeck-tree-archive.py /usr/local/libexec/whaledeck-tree-packing.py /usr/local/libexec/whaledeck-tree-unpacking.py /usr/local/libexec/whaledeck-tree-backups.py /usr/local/libexec/whaledeck-tree-recycling.py /usr/local/libexec/whaledeck-tree-restoring.py /usr/local/libexec/whaledeck-tree-overwrite-restoring.py; do
  assert_metadata "$module" '750:root:root'
  [[ ! -L $module && $(stat -c %h "$module") == 1 ]]
done
[[ ! -L /etc/whaledeck/file-backups.json && $(stat -c %u /etc/whaledeck/file-backups.json) == 0 && $(stat -c %h /etc/whaledeck/file-backups.json) == 1 ]]
assert_metadata /usr/local/libexec/whaledeck-tree-purging.py '750:root:root'
[[ ! -L /usr/local/libexec/whaledeck-tree-purging.py && $(stat -c %h /usr/local/libexec/whaledeck-tree-purging.py) == 1 ]]
[[ $(stat -c %a /etc/whaledeck/file-backups.json) =~ ^(600|640|644)$ ]]
backup_environment=$(python3 -B -I /usr/local/libexec/whaledeck-file-backups.py --environment)
[[ $backup_environment == $'WHALEDECK_FILE_BACKUP_ROOT\t/'* && $backup_environment != *$'\n'* ]]
backup_root=${backup_environment#*$'\t'}
assert_metadata "$backup_root" '700:root:root'
python3 "$(dirname "$0")/configure-file-backups.py" --check
assert_metadata /usr/local/libexec/whaledeck-restore-isolated.py '644:root:root'
[[ -f /usr/local/libexec/whaledeck-restore-isolated.py && ! -L /usr/local/libexec/whaledeck-restore-isolated.py && $(stat -c %h /usr/local/libexec/whaledeck-restore-isolated.py) == 1 ]]
cmp -s -- /usr/local/libexec/whaledeck-restore-isolated.py "$(dirname "$0")/../applications/restore_isolated.py"
assert_metadata /usr/local/libexec/whaledeck-application-storage.py '750:root:root'
[[ ! -L /usr/local/libexec/whaledeck-application-storage.py && $(stat -c %h /usr/local/libexec/whaledeck-application-storage.py) == 1 ]]
cmp -s -- /usr/local/libexec/whaledeck-application-storage.py "$(dirname "$0")/whaledeck-application-storage.py"
assert_metadata /etc/whaledeck/application-backups.json '600:root:root'
[[ ! -L /etc/whaledeck/application-backups.json && $(stat -c %h /etc/whaledeck/application-backups.json) == 1 ]]
python3 -B -I "$(dirname "$0")/configure-application-backups.py" --check
python3 -B -I "$(dirname "$0")/configure-runtime-cache.py" --check
application_backup_environment=$(/usr/bin/python3 -B -I /usr/local/libexec/whaledeck-application-backup.py --environment)
[[ $application_backup_environment == $'WHALEDECK_APPLICATION_BACKUP_ROOT\t/'* && $application_backup_environment != *$'\n'* ]]
application_backup_root=${application_backup_environment#*$'\t'}
application_backup_sandbox=/etc/systemd/system/whaledeck-application-backup-recovery.service.d/storage.conf
assert_metadata "$application_backup_sandbox" '644:root:root'
[[ ! -L $application_backup_sandbox && $(stat -c %h "$application_backup_sandbox") == 1 ]]
printf '[Service]\nReadWritePaths=\nReadWritePaths=/var/lib/whaledeck-application-backup -%s\n' "$application_backup_root" | cmp -s - "$application_backup_sandbox"
assert_metadata /var/lib/whaledeck-files '700:root:root'
[[ ! -L /etc/whaledeck/file-roots.json && $(stat -c %u /etc/whaledeck/file-roots.json) == 0 ]]
[[ $(stat -c %a /etc/whaledeck/file-roots.json) =~ ^(600|640|644)$ ]]
assert_metadata /etc/sudoers.d/whaledeck-agent '440:root:root'
visudo -cf /etc/sudoers.d/whaledeck-agent >/dev/null

[[ $(runuser -u whaledeck-agent -- sudo -n /usr/local/libexec/whaledeck-privileged self-check) == ok ]]
runuser -u whaledeck-agent -- docker version --format '{{.Server.Version}}' >/dev/null
runuser -u whaledeck-agent -- test -r /etc/whaledeck/agent-capability.key
runuser -u whaledeck-agent -- test ! -w /etc/whaledeck/agent-capability.key
runuser -u whaledeck-agent -- test ! -w /etc/whaledeck/file-roots.json

temporary=$(mktemp -d /tmp/whaledeck-validate.XXXXXX)
cleanup() {
  rm -f -- "$temporary/grpc-headers" "$temporary/grpc-body" "$temporary/status.json"
  rmdir -- "$temporary"
}
trap cleanup EXIT

probe_status() {
  local address=$1 port=$2 code attempt
  for attempt in {1..30}; do
    if code=$(curl --noproxy '*' --max-time 5 --silent \
      --output "$temporary/status.json" --write-out '%{http_code}' \
      "http://$address:$port/maintenance/status") && \
      [[ $code == 200 || $code == 503 ]] && \
      jq -e '.state | type == "string"' "$temporary/status.json" >/dev/null; then
      return 0
    fi
    sleep 0.2
  done

  printf 'Maintenance status probe failed for %s:%s (last HTTP status: %s).\n' \
    "$address" "$port" "${code:-unreachable}" >&2
  return 1
}

printf '\0\0\0\0\0' | curl --http2-prior-knowledge --unix-socket /run/whaledeck/agent.sock \
  --silent --show-error --dump-header "$temporary/grpc-headers" --output "$temporary/grpc-body" \
  --header 'Content-Type: application/grpc' --header 'TE: trailers' --data-binary @- \
  http://localhost/whaledeck.agent.v1.AgentService/GetHealth
grep -Eqi '^grpc-status: *0' "$temporary/grpc-headers"
(( $(stat -c '%s' "$temporary/grpc-body") >= 5 ))

# A process that reaches the socket through whaledeck as a supplementary group
# must still be rejected when its effective primary group does not match.
set +e
whaledeck_gid=$(getent group whaledeck | cut -d: -f3)
nobody_uid=$(id -u nobody)
nobody_gid=$(id -g nobody)
setpriv --reuid="$nobody_uid" --regid="$nobody_gid" --groups="$whaledeck_gid" \
  curl --fail --http2-prior-knowledge --unix-socket /run/whaledeck/agent.sock \
  --silent --output /dev/null --header 'Content-Type: application/grpc' \
  --header 'TE: trailers' --data-binary '' \
  http://localhost/whaledeck.agent.v1.AgentService/GetHealth
untrusted_status=$?
set -e
(( untrusted_status != 0 ))

mapfile -t active_entry_addresses < <(
  ip -o -4 address show scope global up |
    awk '$2 !~ /^(docker0|br-|veth|virbr|cni|flannel|tun|tap)/ {sub(/\/.*/, "", $4); print $4}' |
    sort -u
)
(( ${#active_entry_addresses[@]} > 0 )) || {
  echo 'No active non-container IPv4 entry point was discovered.' >&2
  exit 1
}

for address in "${active_entry_addresses[@]}"; do
  for port in 8080 8081; do
    probe_status "$address" "$port"
  done
  printf 'Validated active entry point %s on ports 8080 and 8081.\n' "$address"
done

# Loopback remains available for local health checks, while Docker bridge
# addresses must not expose the maintenance endpoint.
for port in 8080 8081; do
  probe_status 127.0.0.1 "$port"
done

bridge_address=$(ip -o -4 address show | awk '$2 ~ /^(docker0|br-)/ {sub(/\/.*/, "", $4); print $4; exit}')
if [[ -n ${bridge_address:-} ]]; then
  code=$(curl --noproxy '*' --max-time 5 --silent --show-error \
    --output /dev/null --write-out '%{http_code}' \
    "http://$bridge_address:8080/maintenance/status")
  [[ $code == 403 ]]
fi

echo 'Whale Deck host services passed: systemd, permissions, UDS gRPC, restricted helper, Docker access and dynamically discovered entry points.'
