# Stopped website runtime recovery fixture

`execution.sh` is a **destructive guest QA script**, not a host installation or
operator maintenance command. Run it only in an owned, disposable, headless KVM
copy-on-write guest with **no virtual network adapter**. It checks those facts
before doing work. Never run it on the workstation or a production instance.

The backing fixture is the preserved failed second boot described in
`docs/qa/WEBSITE_RUNTIME_INSTALL_CONFIGURATION.md`. It contains the original
registered, cleanly exited website container and its independent Docker bridge,
root-owned installation metadata, private Agent state, and synthetic publication.
The fixture must provide `/srv/site-qa/{runtime,state}.json`, the real
`whaledeck-agent` NSS user/service, distinct `site-client` user, and the .NET
runtime at `/opt/site-dotnet`. A cloud-init seed disables only the old **QA proof
unit** so it does not consume or change the stopped fixture before this script.

Mount a frozen read-only `WD_SITE_DIAG` medium at `/mnt/site-diag`, with this script
as `run.sh`, the built `SiteRuntimeProvisionProbe` output under `probe/`, and the
same candidate's complete Agent output under `agent/`. `SHA256SUMS` covers all
those inputs. Preserve a manifest and backup of all candidate C# sources before
boot; verify it again afterward along with the backing disk's fixed metadata.
Keep the original installation medium attached for the existing guest fstab.

The script checks plan replay and refusals before any start, then explicitly
starts the registered original container. It verifies schema version 1,
completion, read-only observation and no-write replay. It installs the frozen
Agent binaries in this guest and checks its real private RPC from the distinct
client plus the website's host/internal HTTP probes.

For a second controlled attempt it stops that owned QA container, freezes a new
plan, and temporarily wraps the **guest's** Docker executable. The wrapper runs
exactly the original container's start and withholds its response. After the
container is actually running and its intent exists, the script sends SIGKILL to
the whole helper process group and restores the original Docker executable in a
`finally` block. Fresh processes must refuse another start, observe the intact
Prepared intent without writes, explicitly complete it without starting again,
and replay without writes. The held command count must remain exactly one.

Success requires `RESUME_EXECUTION_VERIFIED`,
`SITE_RUNTIME_RESUME_EXECUTION_COMPLETE`, `SITE_INSTALL_DIAGNOSTIC_EXIT=0` and an
actual controller exit 0. Serial output may repeat because both cloud-init and
tee write to the console. A printed success marker alone is insufficient.

This validates the Agent library and a validation CLI against real Docker and
systemd. It does not install a production operator CLI, exercise Authentik/BFF
maintenance authorization, reboot this recovered instance, or qualify a full
online/offline release. Preserve failed runs alongside successful ones.

`maintenance.sh` and `maintenance-reboot.sh` extend that fixture to the installed
Root operator command. Add `host/whaledeck-site-runtime.py`,
`validation/test_site_runtime_maintenance.py`, and the latter script as
`reboot.sh` to the frozen medium. The first script installs the actual wrapper
and candidate Agent, runs the 16 Root input checks, then uses only the operator
command for plans, starts, observation and completion. It also checks ignored
caller configuration, no CLI socket replacement, explicit confirmation and a
real response-held SIGKILL. It leaves a QA oneshot unit for a separate second
QEMU boot of the **same** overlay. The seed must disable the old proof unit only
when `/srv/site-qa/maintenance-reboot.ready` is absent, so it preserves the new
proof unit on that second boot. Do not recreate the overlay for the second run.

The reboot script checks a changed boot ID, Docker's cleared manual-stop flag,
the original automatically restored container/network/publication, identical
private records and Root policy, actual Agent RPC/HTTP and all three completed
observation/replay commands without another start. Keep separate actual process
exit records for both QEMU runs. These scripts still do not perform a complete
WhaleDeck release installation.
