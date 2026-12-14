# Disposable VM website installation component regression

Run these scripts only inside the owned, disposable KVM guest prepared for this scenario.
They install guest packages/accounts/services and request guest reboot/poweroff.
They are validation fixtures, not the user installation entry point.

The sealed read-only medium has label `WD_SITE_INSTALL`, mounted at `/mnt/site-media`.
It provides `packages/` (offline amd64 dependencies), `dotnet/` (runtime), `agent/`
and `probe/` (built from the frozen source), `source/`, `site-image.tar`,
`SOURCE.SHA256SUMS`, and these exact scripts as `run.sh` and `reboot.sh`.
Freeze and verify every medium file and the clean Ubuntu cloud-image digest before booting.
Use a new COW disk and `-net none`; the scenario checks the absent virtual NIC.
The scenario's two CPUs and 4 GiB are component QA conditions, not whole-product minimums.

The first boot runs actual Root tests under umask 077, uses actual NSS accounts,
registers policy through the CLI, and starts the unchanged production Agent systemd unit.
A distinct UID calls the private RPC and checks real publication HTTP. The Docker-owned
metadata of this exact QA container must keep `HasBeenManuallyStopped=false` after reload.
An actual Agent SIGKILL and systemd restart must preserve the runtime and receipt.

The second boot requires a changed kernel boot ID, the same runtime and network IDs,
the same receipt, HTTP generation/body, private environment and Root state bytes,
and the unchanged production service unit. The Docker stopped flag must still be false.
Require `SITE_INSTALL_VM_FIRST_PASS` followed by the independent second-boot
`SITE_INSTALL_VM_REBOOT_PASS` and `SITE_INSTALL_VM_REBOOT_EXIT=0` markers.
QEMU's own exit zero is insufficient. Preserve failed serial logs and disks.

This does not execute the complete common installer, real Authentik, the BFF/Worker
business workflow, public ingress or whole-release qualification.
