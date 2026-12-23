#!/usr/bin/env bash
# Build a read-only NoCloud test disk and run the probe on a private qcow2 overlay.
set -euo pipefail
umask 077
verify_log() {
    LC_ALL=C awk -v legacy="${2:-0}" -v build="${3:-0}" -v pinned="${4:-0}" '
        BEGIN {
            marker[1]="WD_TAG_VERIFIED"
            marker[2]="WD_RECEIPT_VERIFIED"
            last=legacy==1 ? 3 : (legacy>=2 ? 5 : 4)
            marker[3]="WD_CACHE_VERIFIED"
            marker[4]="WD_PULL_VERIFIED"
            marker[last]="WD_IMAGE_LIFECYCLE_DONE"
        }
        { sub(/\r$/, "") }
        { sub(/^\033\[0m\033\[\?25hWD_CACHE_VERIFIED$/, "WD_CACHE_VERIFIED") }
        /WD_DRIVER=/ {
            if (driver || step || $0 !~ /(^|login: )WD_DRIVER=(overlayfs|overlay2|vfs)$/) exit 1
            driver=$0
            sub(/^.*WD_DRIVER=/,"",driver)
        }
        build>=2 && $0=="Failed COPY step and replay verified." {
            if (step != 2 || failed || copied++) { bad=1; exit 1 }
        }
        build && $0=="Build failure verified." {
            if (build>=2 && !copied) { bad=1; exit 1 }
            if (step != 2 || failed++ || built) { bad=1; exit 1 }
        }
        build==4 && $0=="Active RUN canceled and replay verified." {
            if (step != 2 || !failed || running || canceled++) { bad=1; exit 1 }
        }
        build==4 && $0=="Canceled build cleanup verified." {
            if (!canceled || running || cleaned++) { bad=1; exit 1 }
        }
        build>=3 && $0=="Running step 2/2 observed." {
            if (build==4 && !cleaned) { bad=1; exit 1 }
            if (step != 2 || !failed || built || running++) { bad=1; exit 1 }
        }
        build && $0=="Build receipt and existing tag verified." {
            if (build>=3 && !running) { bad=1; exit 1 }
            if (step != 2 || !failed || built++) { bad=1; exit 1 }
        }
        legacy==3 && $0=="Registry manifest digest verified." {
            if (step != 3 || pushed++) { bad=1; exit 1 }
        }
        pinned && $0=="Digest pull and replay without a tag verified." {
            if (step != 3 || !pushed || downloaded++) { bad=1; exit 1 }
        }
        /^WD_/ && !/^WD_DRIVER=/ {
            if (!driver || step >= last || $0 != marker[step+1]) { bad=1; exit 1 }
            step++
        }
        /reboot: Power down$/ { if (step==last) stopped=1 }
        END {
            if ((pinned && !downloaded) || (build && !built) || (legacy==3 && !pushed) || bad || step != last || !stopped) exit 1
            print "WD_DRIVER=" driver
            for (i=1; i<=last; i++) print marker[i]
        }' "$1"
}

# Only called in the private directory created by this run, after QEMU exits.
finish_guest() {
    local item result=0
    [[ ${PWD##*/} =~ ^image-lifecycle\.[a-zA-Z0-9]{8}$ && -O . && ! -L media && -d media ]] || return 1
    [[ $(stat -c %a .) == 700 && -f guest.log && ! -L guest.log ]] || return 1
    # A failed assertion does not require keeping a disposable disk. Never
    # turn the cleanup status into a successful test result.
    verify_log guest.log "${1:-0}" "${2:-0}" "${3:-0}" || result=$?
    LC_ALL=C tail -n 1 guest.log | grep -Eq 'reboot: Power down[[:space:]]*$' || return 1
    [[ -f media/meta-data && ! -L media/meta-data ]] || return 1
    grep -Fxq "instance-id: ${PWD##*/}" media/meta-data || return 1
    for item in seed.iso root.qcow2 media/sdk media/docker registry; do
        [[ ! -L $item ]] || return 1
    done
    # Keep the exact Agent, probe, checksums, cloud-init instructions and serial log.
    rm -f -- seed.iso root.qcow2 || return 1
    rm -rf --one-file-system -- media/sdk media/docker registry || return 1
    return "$result"
}

# Bash reads the whole function before starting the guest.
run_vm() {
if [[ $# == 2 && $1 == --verify-digest-pull-log ]]; then
    verify_log "$2" 3 4 1
    return
fi
if [[ $# == 2 && $1 == --verify-build-cancel-push-log ]]; then
    verify_log "$2" 3 4
    return
fi
if [[ $# == 2 && $1 == --verify-build-progress-push-log ]]; then
    verify_log "$2" 3 3
    return
fi
if [[ $# == 2 && $1 == --verify-build-step-push-log ]]; then
    verify_log "$2" 3 2
    return
fi
if [[ $# == 2 && $1 == --verify-build-log ]]; then
    verify_log "$2" 0 1
    return
fi
if [[ $# == 2 && $1 == --verify-build-push-log ]]; then
    verify_log "$2" 3 1
    return
fi
if [[ $# == 2 && $1 == --verify-push-log ]]; then
    verify_log "$2" 3
    return
fi
if [[ $# == 2 && $1 == --verify-pull-log ]]; then
    verify_log "$2" 2
    return
fi
if [[ $# == 2 && $1 == --verify-legacy-log ]]; then
    verify_log "$2" 1
    return
fi
if [[ $# == 2 && $1 == --verify-log ]]; then
    verify_log "$2"
    return
fi
if (( $# != 3 && $# != 4 )); then
    echo "Usage: $0 UBUNTU_AMD64_QCOW2 VERIFIED_PACKAGE_DIRECTORY QA_DIRECTORY [DOCKER_REGISTRY_DEB]" >&2
    exit 2
fi
base=$(realpath -e "$1")
packages=$(realpath -e "$2")
work=$(realpath -e "$3")
registry=
if (( $# == 4 )); then
    registry=$(realpath -e "$4")
    [[ $(sha256sum <"$registry" | cut -d' ' -f1) == 7668b4f4c0858691b45992cac2eaf95d62584c151e225a035ee11b7f05b49706 ]] || exit 2
fi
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
if [[ -n $registry ]]; then
    dpkg-deb -x "$registry" ../registry
    cp ../registry/usr/bin/docker-registry docker/usr/bin/
fi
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
    mirror=
    if test -x docker/usr/bin/docker-registry; then
      printf '%s\n' 'version: 0.1' 'storage:' '  filesystem:' '    rootdirectory: /root/qa-registry' 'http:' '  addr: 127.0.0.1:5000' >/root/registry.yml
      docker-registry serve /root/registry.yml >/root/registry.log 2>&1 &
      registry_pid=$!
      curl -fsS --retry 10 --retry-connrefused --retry-delay 1 http://127.0.0.1:5000/v2/ >/dev/null
      mirror=--registry-mirror=http://127.0.0.1:5000
    fi
    dockerd $mirror --iptables=false --ip6tables=false --bridge=none --ip-forward=false --ip-masq=false >/root/docker.log 2>&1 &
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
    mkdir -p /etc/whaledeck/image-builds /usr/libexec/docker/cli-plugins
    ln -s /mnt/qa/docker/usr/bin/docker /usr/bin/docker
    ln -s /mnt/qa/docker/usr/libexec/docker/cli-plugins/docker-buildx /usr/libexec/docker/cli-plugins/docker-buildx
    groupadd wd-build-test
    chgrp wd-build-test /var/run/docker.sock
    build_probe() {
      checksum=$(sha256sum /etc/whaledeck/image-builds/demo.tar | cut -d' ' -f1)
      setpriv --reuid=nobody --regid=wd-build-test --clear-groups --no-new-privs env HOME=/tmp sdk/dotnet exec --runtimeconfig agent/WhaleDeck.Agent.runtimeconfig.json --depsfile agent/WhaleDeck.Agent.deps.json agent/check.dll "$1" "$checksum"
    }
    tar -C /root/cache-test -cf /etc/whaledeck/image-builds/demo.tar Dockerfile
    build_probe --failed-build
    if docker image inspect localtest:cache >/dev/null 2>&1; then exit 1; fi
    # A real, silent step after COPY. Use only the guest's sleep and its runtime.
    mkdir /root/cache-test/rootfs
    cp /root/cache-test/payload /root/cache-test/rootfs/payload
    cp -L --parents /usr/bin/sleep /root/cache-test/rootfs
    ldd /usr/bin/sleep | awk '{for (i=1;i<=NF;i++) if ($i ~ /^\//) print $i}' | while read -r lib; do
      cp -L --parents "$lib" /root/cache-test/rootfs
    done
    printf '%s\n' 'FROM scratch' 'COPY rootfs /' 'RUN ["/usr/bin/sleep", "91"]' >/root/cache-test/Dockerfile
    tar -C /root/cache-test -cf /etc/whaledeck/image-builds/demo.tar Dockerfile rootfs
    build_probe --cancel-build
    for attempt in $(seq 1 15); do
      if pgrep -f '^/usr/bin/sleep 91$|^/usr/bin/docker buildx build ' >/dev/null || pgrep -x docker-buildx >/dev/null; then
        sleep 1
      else
        break
      fi
    done
    pgrep -f '^/usr/bin/sleep 91$|^/usr/bin/docker buildx build ' >/dev/null && exit 1 || test "$?" -eq 1
    pgrep -x docker-buildx >/dev/null && exit 1 || test "$?" -eq 1
    test -z "$(find /tmp -maxdepth 1 -name 'wd-build-*' -print -quit)"
    docker image ls --filter reference=localtest:cache -q >/root/post-cancel-images
    test ! -s /root/post-cancel-images
    echo 'Canceled build cleanup verified.'
    printf '%s\n' 'FROM scratch' 'COPY rootfs /' 'RUN ["/usr/bin/sleep", "6"]' >/root/cache-test/Dockerfile
    tar -C /root/cache-test -cf /etc/whaledeck/image-builds/demo.tar Dockerfile rootfs
    build_probe --build
    test -z "$(find /tmp -maxdepth 1 -name 'wd-build-*' -print -quit)"
    docker image inspect localtest:cache >/dev/null
    docker system df --format '{{.Type}} {{.TotalCount}}' >/root/usage
    count=$(awk '/^Build Cache / {print $3}' /root/usage)
    test "$count" -gt 0
    sdk/dotnet exec --runtimeconfig agent/WhaleDeck.Agent.runtimeconfig.json --depsfile agent/WhaleDeck.Agent.deps.json agent/check.dll --cache "$count"
    if test -n "$mirror"; then
      fixture=127.0.0.1:5000/library/wd-guest-fixture:verified
      docker tag localtest:cache "$fixture"
      sdk/dotnet exec --runtimeconfig agent/WhaleDeck.Agent.runtimeconfig.json --depsfile agent/WhaleDeck.Agent.deps.json agent/check.dll --push
      curl -fsS -H 'Accept: application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json' http://127.0.0.1:5000/v2/library/wd-guest-fixture/manifests/verified -o /root/manifest
      test "sha256:$(sha256sum /root/manifest | cut -d' ' -f1)" = "$(cat /root/confirmed-digest)"
      echo 'Registry manifest digest verified.'
      docker image rm "$fixture" localtest:cache
      if docker image inspect wd-guest-fixture:verified >/dev/null 2>&1; then exit 1; fi
      docker tag "$tagged" wd-guest-fixture:missing
      sdk/dotnet exec --runtimeconfig agent/WhaleDeck.Agent.runtimeconfig.json --depsfile agent/WhaleDeck.Agent.deps.json agent/check.dll --pull
      docker image inspect wd-guest-fixture:verified >/dev/null
      docker create --name pulled --network none wd-guest-fixture:verified /bin/false
      docker cp pulled:/payload /root/downloaded
      cmp /root/cache-test/payload /root/downloaded
      test "$(docker image inspect --format '{{.Id}}' wd-guest-fixture:missing)" = "$tagged"
      kill -TERM "$registry_pid"
      wait "$registry_pid" || test "$?" -eq 143
      echo WD_PULL_VERIFIED
    fi
    cd /
    kill -TERM "$daemon"
    wait "$daemon"
    umount /mnt/qa
    echo WD_IMAGE_LIFECYCLE_DONE
END
chmod -R a+rX agent sdk docker
chmod a+rx .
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
    -smbios type=1,product=wd-disposable-image-qa,serial=wd-disposable-image-qa \
    -drive file=root.qcow2,format=qcow2,if=virtio -drive file=seed.iso,media=cdrom,readonly=on,format=raw -serial file:guest.log
if [[ -n $registry ]]; then finish_guest 3 4 1; else finish_guest 0 4; fi
}
if [[ ${BASH_SOURCE[0]} == "$0" ]]; then run_vm "$@"; fi
