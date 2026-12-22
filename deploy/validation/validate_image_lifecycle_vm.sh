#!/usr/bin/env bash
# Build a read-only NoCloud test disk and run the probe on a private qcow2 overlay.
set -euo pipefail
umask 077
verify_log() {
    LC_ALL=C awk -v legacy="${2:-0}" '
        BEGIN {
            marker[1]="WD_TAG_VERIFIED"
            marker[2]="WD_RECEIPT_VERIFIED"
            last=legacy ? 3 : 4
            marker[3]="WD_CACHE_VERIFIED"
            marker[last]="WD_IMAGE_LIFECYCLE_DONE"
        }
        { sub(/\r$/, "") }
        { sub(/^\033\[0m\033\[\?25hWD_CACHE_VERIFIED$/, "WD_CACHE_VERIFIED") }
        /WD_DRIVER=/ {
            if (driver || step || $0 !~ /(^|login: )WD_DRIVER=(overlayfs|overlay2|vfs)$/) exit 1
            driver=$0
            sub(/^.*WD_DRIVER=/,"",driver)
        }
        /^WD_/ && !/^WD_DRIVER=/ {
            if (!driver || step >= last || $0 != marker[step+1]) { bad=1; exit 1 }
            step++
        }
        /reboot: Power down$/ { if (step==last) stopped=1 }
        END {
            if (bad || step != last || !stopped) exit 1
            print "WD_DRIVER=" driver
            for (i=1; i<=last; i++) print marker[i]
        }' "$1"
}

# Bash reads the whole function before starting the guest.
run_vm() {
if [[ $# == 2 && $1 == --verify-legacy-log ]]; then
    verify_log "$2" 1
    return
fi
if [[ $# == 2 && $1 == --verify-log ]]; then
    verify_log "$2"
    return
fi
if (( $# != 3 )); then
    echo "Usage: $0 UBUNTU_AMD64_QCOW2 VERIFIED_PACKAGE_DIRECTORY QA_DIRECTORY" >&2
    exit 2
fi
base=$(realpath -e "$1")
packages=$(realpath -e "$2")
work=$(realpath -e "$3")
repo=$(realpath "$(dirname "$0")/../..")
test -r /dev/kvm && test -w /dev/kvm || exit 2
[[ $base != *,* && $work != *,* ]] || exit 2
d=$(mktemp -d "$work/image-lifecycle.XXXXXXXX")
echo "QA: $d"
cd "$repo"
dotnet build src/WhaleDeck.Agent --no-restore -m:2
sdk=$(dotnet --list-sdks | awk -F'[][]' '/^10\./ {path=$2} END{print path}')
version=$(dotnet --version)
[[ -n $sdk && $version == 10.* ]] || exit 2
runtime=$(dirname "$sdk")
mkdir "$d/media"
cp -r src/WhaleDeck.Agent/bin/Debug/net10.0 "$d/media/agent"
cp deploy/validation/ImageLifecycleProbe.cs "$d/check.cs"
git rev-parse HEAD > "$d/source.txt"
cd "$d/media"
mkdir sdk
cp -a "$runtime"/{dotnet,host,shared} sdk/
refs=()
for file in sdk/shared/*/10.*/*.dll agent/*.dll; do refs+=("-r:$file"); done
dotnet "$sdk/$version/Roslyn/bincore/csc.dll" -nologo -nullable:enable -t:exe -out:agent/check.dll "${refs[@]}" ../check.cs
for pkg in docker-ce docker-ce-cli docker-buildx-plugin containerd.io; do
    dpkg-deb -x "$packages/${pkg}_amd64.deb" docker
done
find agent sdk docker/usr/bin docker/usr/libexec/docker/cli-plugins -type f -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS
printf 'instance-id: %s\nlocal-hostname: wd-images\n' "$(basename "$d")" >meta-data
printf 'version: 2\nethernets: {}\n' >network-config
cat >user-data <<'END'
#cloud-config
ssh_pwauth: false
runcmd:
  - |
    exec >/dev/ttyS0 2>&1
    set -eu
    test "$(cat /sys/class/dmi/id/product_serial)" = wd-disposable-image-qa
    test "$(ls /sys/class/net)" = lo
    trap 'systemctl poweroff' EXIT
    mkdir /mnt/qa
    mount -o ro,nosuid,nodev /dev/sr0 /mnt/qa
    cd /mnt/qa
    sha256sum --quiet -c SHA256SUMS
    export PATH="/mnt/qa/docker/usr/bin:$PATH"
    test ! -e /var/run/docker.sock
    test ! -d /var/lib/docker
    if ! modprobe overlay || ! grep -qw overlay /proc/filesystems; then
      mkdir -p /etc/docker
      echo '{"features":{"containerd-snapshotter":false},"storage-driver":"vfs"}' >/etc/docker/daemon.json
    fi
    dockerd --iptables=false --ip6tables=false --bridge=none --ip-forward=false --ip-masq=false >/root/docker.log 2>&1 &
    daemon=$!
    for i in $(seq 1 90); do if docker info >/dev/null 2>&1; then break; fi; sleep 1; done
    docker info --format 'WD_DRIVER={{.Driver}}' || { tail -20 /root/docker.log; exit 1; }
    makeimg() { echo "$1" >/root/file; shift; tar -C /root -cf - file | docker import "$@" -; }
    del=$(makeimg remove)
    keep=$(makeimg keep --change 'LABEL io.whaledeck.keep=true')
    busy=$(makeimg busy)
    tagged=$(makeimg tagged)
    docker tag "$tagged" localtest:reserved
    docker create --name stopped --network none "$busy" /bin/false
    docker volume create preserved
    sdk/dotnet exec --runtimeconfig agent/WhaleDeck.Agent.runtimeconfig.json --depsfile agent/WhaleDeck.Agent.deps.json agent/check.dll "$del" "$keep" "$busy" "$tagged"
    if docker image inspect "$del" >/dev/null 2>&1; then exit 1; fi
    docker image inspect "$keep" "$busy" "$tagged" >/dev/null
    for tag in localtest:reserved localtest:second; do
      test "$(docker image inspect --format '{{.Id}}' "$tag")" = "$tagged"
    done
    test "$(docker container inspect --format '{{.Image}}' stopped)" = "$busy"
    docker volume inspect preserved >/dev/null
    sdk/dotnet exec --runtimeconfig agent/WhaleDeck.Agent.runtimeconfig.json --depsfile agent/WhaleDeck.Agent.deps.json agent/check.dll --cache 0
    mkdir -p /root/.docker/cli-plugins /root/cache-test
    ln -s /mnt/qa/docker/usr/libexec/docker/cli-plugins/docker-buildx /root/.docker/cli-plugins/docker-buildx
    echo 'FROM scratch' >/root/cache-test/Dockerfile
    echo 'COPY payload /payload' >>/root/cache-test/Dockerfile
    dd if=/dev/urandom of=/root/cache-test/payload bs=1024 count=256 status=none
    docker buildx build --progress=plain --network none --load --provenance=false -t localtest:cache /root/cache-test
    docker image inspect localtest:cache >/dev/null
    docker system df --format '{{.Type}} {{.TotalCount}}' >/root/usage
    count=$(awk '/^Build Cache / {print $3}' /root/usage)
    test "$count" -gt 0
    sdk/dotnet exec --runtimeconfig agent/WhaleDeck.Agent.runtimeconfig.json --depsfile agent/WhaleDeck.Agent.deps.json agent/check.dll --cache "$count"
    cd /
    kill -TERM "$daemon"
    wait "$daemon"
    umount /mnt/qa
    echo WD_IMAGE_LIFECYCLE_DONE
END
genisoimage -quiet -output ../seed.iso -volid cidata -joliet -rock .
isoinfo -R -i ../seed.iso -f > ../iso-files
awk '{print "/" $2}' SHA256SUMS > ../expected-files
printf '%s\n' /user-data /meta-data /network-config /SHA256SUMS >> ../expected-files
LC_ALL=C sort -u ../iso-files -o ../iso-files
LC_ALL=C sort -u ../expected-files -o ../expected-files
LC_ALL=C comm -23 ../expected-files ../iso-files > ../missing-files
if [[ -s ../missing-files ]]; then
    echo 'Missing files on the test disk' >&2
    head ../missing-files >&2
    exit 1
fi
cd "$d"
qemu-img create -f qcow2 -F qcow2 -b "$base" root.qcow2 32G
firmware=()
if [[ -n ${QEMU_DATA_DIR:-} ]]; then firmware=(-L "$QEMU_DATA_DIR" -bios "${QEMU_BIOS:?}"); fi
timeout 1800 qemu-system-x86_64 -name wd-image-check -machine q35,accel=kvm -cpu host -m 3072 -smp 2 \
    -display none -vga none -nodefaults -no-reboot -nic none "${firmware[@]}" \
    -smbios type=1,serial=wd-disposable-image-qa \
    -drive file=root.qcow2,format=qcow2,if=virtio -drive file=seed.iso,media=cdrom,readonly=on,format=raw -serial file:guest.log
verify_log guest.log
}
run_vm "$@"
