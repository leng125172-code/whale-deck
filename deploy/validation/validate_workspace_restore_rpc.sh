#!/usr/bin/env bash
# Run as the regular developer account. The Agent and client run only in the guest.
set -euo pipefail
if [[ $EUID == 0 || $# -lt 2 ]]; then
    echo "Usage: $0 CLOUD_IMAGE SHA256 [--qemu PATH --qemu-img PATH --firmware DIR]" >&2
    exit 2
fi
here=$(cd -- "$(dirname -- "$0")" && pwd -P)
work=$(mktemp -d "${TMPDIR:-/tmp}/wd-restore-publish.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
publish_restore_binary() {
    dotnet publish "$2" -c Release -r linux-x64 --self-contained true \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
        --artifacts-path "$work/build-$1" -o "$work/$1" >&2
}
publish_restore_binary agent "$here/../../src/WhaleDeck.Agent/WhaleDeck.Agent.csproj"
publish_restore_binary client "$here/DevelopmentRestoreRpcProbe/DevelopmentRestoreRpcProbe.csproj"
python3 -Bu "$here/validate_workspace_restore_vm.py" "$@" --rpc-dir "$work"
