# Whale Deck installer

The root `install.sh` installs WhaleDeck on a supported Ubuntu/Debian host, from source or a complete release archive. It checks the host before changing packages or services. Existing Docker settings are preserved unless you choose a mirror change. Command-line options and environment variables support unattended installation.

The installer runs these steps:

1. verify OS, storage, Git, Docker/Compose and systemd;
2. verify or add official Docker and Microsoft package sources and report latency;
3. install the bounded CLI/toolchain set;
4. optionally merge one registry mirror into `daemon.json`, validate it, restart Docker and roll back on failure;
5. use the source targets already checked before Docker, or restore pinned release checkouts;
6. generate private environment files and start all `database-platform-*` dependencies (legacy migration is a separate explicit workflow);
7. publish/install Agent and MaintenanceHost, build images, migrate PostgreSQL, and start the platform.

For a full source installation, checkout selection and immutable layout checks run
before the Docker toolchain/service preparation. Source preflight may first
install the basic Python/Git prerequisites if missing. Prebuilt modes verify and
stage the archive, check both immutable capability declarations, and recheck
available storage before upgrade intent, packages, or services. Storage is
checked again before dependency credentials are prepared.

Full installations also run `deploy/install/validate-host.py` before Docker
toolchain preparation or release upgrade/package mutations. The current mandatory
database images require Linux amd64 and AVX (MongoDB 7); each configured container
CPU limit must fit the logical processors available to the host and, when already
running, its local Docker engine. Existing private resource limits and exported
Compose resource overrides are read without changing them. Resource expressions,
incomplete private resource settings, unsafe file metadata and remote Docker
contexts are refused with a public reason code. Public resource templates must
also have safe ownership, one link and mode 0600 or 0644.

`HOST_DOCKER_CONTEXT_TIMEOUT_RETRY` or `HOST_DOCKER_INFO_TIMEOUT_RETRY`
means the first read took more than eight seconds. The installer checks
the local context again and allows up to 20 seconds for each second read.
If it still cannot read the context or engine limits, installation stops.
Check `docker context inspect` and `docker info` on the host before retrying.
This step never starts Docker or repeats an installation.

The report lists physical memory and the sum of configured memory ceilings;
ceilings are not reservations, and their sum is not a whole-host RAM minimum.
This check does not establish performance or complete memory admission. A
preparation-only run does not claim eligibility for the complete service stack.
The pinned MongoDB AVX requirement is documented in its
[production notes](https://www.mongodb.com/docs/v7.0/administration/production-notes/);
Microsoft documents the SQL Server container's Linux x86-64 restriction in its
[container quickstart](https://learn.microsoft.com/sql/linux/quickstart-install-connect-docker).

The candidate shared storage entry accepts `--runtime-root`, `--backup-root`,
and `--storage-mode local-retention|separate-filesystems` in source, online and
offline modes. Existing root registration and private paths take precedence;
conflicts require an explicit migration. A genuinely fresh host defaults to
`/var/lib/whaledeck-storage/runtime` and
`/var/lib/whaledeck-storage/persistent` with `local-retention`. This mode describes
local version retention; different filesystem UUIDs alone do not prove separate
physical disks. An old unregistered private environment requires the explicit
`--initialize-existing-storage` option, which preserves its paths and secrets.
Missing private pairs or an installed guard with a lost registration are refused.

The installer bundles the database planning reader verbatim from the commit in
`database-storage-reader.json`, checks its SHA-256 before import and uses only
read-only planning. It attests persistent mounts, UUIDs and pinned namespaces,
rejects overlapping component/control paths and read-only destinations, and
retains the less-than-85-percent usage limit. The original 64GiB runtime and
8GiB archive outer reserves are combined on a shared filesystem. Development
image sizes, quota provisioning, Runner cache 56/40GiB preparation/replay checks,
archive limits and all later runtime attestations remain separate requirements;
these outer reserves are not a complete disk minimum or a supported-host claim.
The installer never partitions, formats or mounts a host disk to satisfy these
checks. Whole-release installation and the support matrix still require actual
same-version online/offline and physical-host acceptance.

Before downloading a release, run `bash whaledeck-install.sh --check-host` on the target host.
From a checkout, run `bash install.sh --check-host`. Use this option alone.
Match the distribution, version and architecture in `releaseTarget` to the release
before downloading it. The installer reads Ubuntu or Debian's `/etc/os-release`
and checks the native package architecture with `dpkg --print-architecture`.
It also checks Linux, systemd, amd64, AVX and CPU limits for both bundled profiles.
The check does not look up available releases.
If only compact fits, pass `--resource-profile compact` when installing.
Exit code 1 means neither profile fits or the check could not complete.
Check `defaultStorage.status` separately from the exit code. It estimates capacity
at the two fresh-install defaults, using the nearest existing directory for each.
`fits` means the filesystems are writable at mount level, below 85% usage after
rounding up, and have 64 GiB for runtime and 8 GiB for backups (72 GiB if shared).
For `insufficient`, inspect each filesystem's `issues`, `usagePercent`,
`availableBytes` and `requiredReserveBytes`. If the check reports `unknown`,
verify directory access and mounts. Allow separate space for staging and Docker.
Existing installations and custom roots are checked during installation.

This check reads no private settings and does not contact Docker. Memory ceilings
are reported separately. Installation still checks daemon limits, storage and existing settings.

To compare fresh storage locations before downloading, run

```bash
bash install.sh --check-storage --runtime-root /srv/db/runtime --backup-root /srv/db/backups --storage-mode local-retention
```

Put `--check-storage` first. Only the three options shown above are accepted.
Omitted options use fresh defaults. The command ignores storage environment
variables and existing registration, creates no data directories and saves no
selection. Repeat the location options when installing. Exit 0 means the
capacity check passed, 1 indicates a reported constraint, and 2 means invalid
options or paths, or an unavailable check. With `separate-filesystems`, two
paths on one filesystem fail even if enough space is available. Installation
still verifies persistent mounts, UUIDs and the actual instance paths.

To preview the installation steps without making changes, run

```bash
bash install.sh --dry-run
bash install.sh --dry-run --dependencies-only
```

### Prebuilt release archives

The installer can verify a release archive before any host changes. Use the complete SHA-256 checksum distributed with that release.

```bash
bash install.sh --verify-release /path/to/whaledeck-release.tar --release-sha256 "$release_checksum"
```

For `--verify-release`, `--online` and `--offline`, you can pass `--release-sha256-file ./release.sha256` instead of typing the digest. Choose one checksum option. The file must be a regular local file containing exactly 64 lowercase hexadecimal characters, optionally followed by LF or CRLF. Use a trusted checksum from the release publisher. The installer never downloads or selects a checksum file automatically.

```bash
bash install.sh --verify-release ./release.tar --release-sha256-file ./release.sha256
```

The verifier checks the target platform metadata, the pinned `master` and `main` Git bundle references, declared members, and every file checksum. Packaging and private extraction share that verifier. The archive format uses an uncompressed tar file with `release.json` as its first member.

For a complete release, both modes use the same archive and checksum. The release can include a standalone installer generated from its committed installer files.

```bash
python3 deploy/install/make-installer.py > whaledeck-install.sh
sudo bash whaledeck-install.sh --online "$release_url" --release-sha256 "$release_checksum" --host "$panel_host"
sudo bash whaledeck-install.sh --offline /path/to/whaledeck-release.tar --release-sha256 "$release_checksum" --host "$panel_host"
```

You can run your own Docker and Compose applications alongside WhaleDeck.
Keep their data in independent directories or volumes. For example, if the
database roots are `/srv/db/runtime` and `/srv/db/backup`, a bind mount of
`/srv/apps/wiki` is independent. A mount of `/srv` exposes both database roots.

An upgrade checks running container mounts before recording a pending revision.
Only container identity, Compose project and mount information count toward the
1 MiB inspection limit. Health logs and environment variables are excluded.
`DB_STORAGE_FOREIGN_CONTAINER` means a container outside the database stack
mounts part of the storage tree or one of its parent directories. A
`mount=host-root` warning means it mounts the entire host root. Review the
container with its operator before retrying. The installer leaves it running.
Database setup checks again in stage 6 because containers can start during
an upgrade. Healthy database containers alone cannot rule out a mount conflict.

For a trusted tool that binds a parent directory, add `--review-parent-mounts`
to an interactive installation or upgrade. Check the container, image, source,
destination and access mode. A writable parent bind can change or delete
database files. Even a read-only bind can expose their contents. Type the
displayed 12-character container ID for each tool you trust or press Enter
to cancel. Review does not change Docker permissions.

The database installer compares the reviewed roots, container IDs, image IDs,
start times and mount details with a new inspection before configuring storage.
A changed set requires a fresh review. The panel installer stores no exception.
Direct binds of a database root or its descendants remain blocked. Unattended
installs, preparation and rollback cannot request interactive review. Older
release bundles do not support this option.

Both release modes keep installed system packages at the bundled version or newer.
The installer compares Debian versions by package and architecture. It asks APT
to install missing or older packages from the archive with external sources
disabled. During an upgrade, APT first simulates that transaction before the
installer records a pending revision. If dependency resolution fails, check the
reported package conflict and use a compatible bundle. Do not force a downgrade
of Docker on a running host. Application images still require their locked digests.

`--online` retrieves the archive over HTTPS. Both modes check the archive and host platform before installing bundled packages, restoring Git snapshots, loading pinned images, and applying the database migration. Use a supported Linux/systemd host with Python 3 and a release matching its distribution, version and architecture. A fresh host without existing instance traces defaults to `/var/lib/whaledeck-data` for managed applications/files and `/var/lib/whaledeck-storage/{runtime,persistent}` for dependency storage. It does not require the Precision-7920-Tower model, an NVMe device or a second disk. `local-retention` on one filesystem provides version retention; an independent backup needs separate storage. Select `--storage-mode separate-filesystems` with explicit runtime/backup roots when that separation is required. Existing registrations and legacy instance traces retain their configuration and missing-mount protection; these options do not migrate data. Storage utilization must remain below 85%.

The stock database CPU limits include an eight-CPU service. That limit alone is not a complete minimum-resource specification: the release contains six database/cache engines, Authentik and the platform services. The ordinary-disk Ubuntu Server 26.04 amd64 QA used 16 vCPUs, 32 GiB RAM and a 160 GiB system disk; it is evidence for that tested configuration, not a minimum-resource or other-platform claim. Complete-release and bundled-application support must be checked together against the [portable-host acceptance](../../docs/PORTABLE_HOST_INSTALLATION.md), including its recorded failures. Online installation also needs curl and trusted CA certificates. For an interrupted install, rerun the same release with the original checkout and local configuration. Existing checkouts must be clean and match the release's exact commits. Release installation skips the database-platform operating-system update timer.

A fresh Authentik instance receives a generated initial `akadmin` credential. The installer prints the root-only file path after preparing it and passes a password hash to Authentik's worker. Existing configured accounts keep their credentials. Presentation and branding synchronize once the gateway is healthy.

Before creating an archive, build the four Whale Deck images with the release source revision. Give them the local names `whaledeck-release/gateway:<revision>`, `whaledeck-release/api:<revision>`, `whaledeck-release/worker:<revision>` and `whaledeck-release/migrator:<revision>`. Use the native Docker image store from Docker Engine 29, with all pinned database dependencies already available locally.

```bash
bash deploy/install/prepare-release-images.sh "$payload/images" "$database_checkout/.images.env.example" "$source_revision" amd64
```

When packaging the procurement app with a revision that includes the [site examples](../../docs/qa/SITE_RUNTIME_EXAMPLES.md), also build the three Linux amd64 archives in the staging directory. Install the locked web dependencies first. Add `--local` if the four base images are already available by digest.

```bash
python3 -B deploy/runtime-images/site-examples/build.py "$payload/images/site-examples"
```

Pass the exact commit and its repository to the packager. It reads the catalog from that commit and checks all three archives. Both installer modes import the images without starting any examples.

The generated lock records the registry digest and native image manifest for each dependency. The installer checks both against the archive and the pinned database configuration, then starts services with pulls and builds disabled. Only the registry digest references and manifest identities belong in the archive. Package files come from the target distribution's verified package sources. Keep credentials, application data and workstation configuration outside the archive.

To include development Runner images, place the native OCI archives under `runtimes/` in the payload. Add `runtimes/references.lock` as a JSON object mapping every archive path to its approved image reference. This example pins the PostgreSQL archive.

```json
{
  "runtimes/postgres.oci.tar": "docker.io/library/postgres@sha256:885953109528ad3dfc90362b1a6f50a78620b5315be19f187753d267e484dc5b"
}
```

Both installation modes import these archives into the private Runner image cache after installing the host service files. The cache validates the pinned manifest and its blobs for the host architecture and checks that its NVMe storage has enough free space. If an import fails, rerun the same release after correcting the cause. Previously imported images are reverified. Assign the images to workspace templates through the existing runtime policy.

Each release image import logs Docker root filesystem counters before and after
the load. An unreadable Docker report, a read-only mount, zero available bytes
or exhausted inodes stops the import sequence. A null inode count means the
filesystem does not report an inode limit. For the containerd snapshotter,
`containerdDefaultPath` describes only `/var/lib/containerd` when available.
Check any custom containerd root separately. Shared filesystems have one free
space budget. After each successful load, the installer checks the selected
runtime and backup reserves again. These checks cannot predict the expanded
size of the next image or how many layers Docker will reuse.

The installer takes the instance installation lock and checks the selected storage layout before downloading or unpacking the release. Each path must be below 85% utilization; `separate-filesystems` additionally requires different runtime and backup filesystems. `local-retention` permits the registered ordinary-system-disk layout and does not claim disk-failure protection. The online download budget is half the available staging space under `/var/tmp`, up to the 48 GiB archive limit. This reserves space for extracting the archive while the download still exists. Both modes check the blocks available for the verified files before extraction.

The same `dbd4acc8` application and `120ebcdd` database release passed clean installation, same-package reruns and the first reboot in Ubuntu Server 26.04 amd64 guests. The online guest downloaded the package over HTTPS. The offline guest ran with its virtual network adapter removed. Both runs verified service health, OIDC, the bundled PostgreSQL Runner image and persisted sample data. The disconnected guest also passed an upgrade from `39ae1289` and a separate manual recovery to it. The physical workstation, cross-version HTTPS upgrade and HTTPS recovery still need acceptance with the release package. See the [headless VM evidence](../../docs/qa/INSTALLATION_HEADLESS_VM.md).

### Upgrade an installed release

The candidate installer also accepts `--data-root` for the managed application/file namespace. It follows `/etc/whaledeck/managed-paths.json` on an existing instance and rejects conflicting locations; this option does not migrate data. The runtime/backup storage layout and whole-release acceptance are still in progress. See the [managed-root component evidence](../../docs/qa/PORTABLE_MANAGED_PATHS.md) before treating a custom layout as a supported full installation.

Release builders for this layout must pass `--source-repository /absolute/path/to/whale-deck` to `verify-release.py create`, together with the exact `--source` revision. The packager reads `deploy/host/managed-layout.json` from that immutable Git commit and generates the checksummed `capabilities/managed-layout.json`; it does not use a dirty checkout declaration. The new installer checks this capability before starting an upgrade ledger or installing packages. Maintenance checks the selected Git revision before recording update/rollback intent, and source installation checks a fetched revision before moving an existing checkout. A target without a declaration remains eligible only at the legacy managed root `/data/WhaleDeck`; custom roots require an explicit compatible declaration. This is a compatibility gate, not evidence of a complete custom-storage release installation.

When a database storage registration exists, the database target also needs an
explicit compatible declaration, including when its paths use the legacy
defaults. Release builders pass `--database-repository /absolute/path/to/database-platform`
with the exact `--database` revision. The packager reads
`bootstrap/storage-layout-support.json` from that immutable commit and emits
`capabilities/database-storage-layout.json`, bound to `databaseRevision` and
covered by the release checksum. Source updates check the fetched database
commit before moving HEAD; prebuilt installation checks before upgrade intent
or package/service changes. A missing registration alongside an installed
database storage boot helper is refused. Historical targets without a declaration
remain eligible only without a storage registration or installed storage guard.
These checks read only the compatibility requirement; the database component
retains responsibility for filesystem, directory, credential and mount validation.
Registered layouts additionally require `serviceMountNamespaceVersions: [1]`:
this reader capability covers the exact directory-FD attestation inside strict
Agent service mount namespaces. The private storage schema stays at version1.
A historical declaration of only `storageLayoutVersions: [1]` cannot satisfy
this requirement. Both immutable-source and checksummed-release checks enforce
it before checkout changes, upgrade intent, package/service installation, or
explicit recovery. The explicit fresh-layout preflight uses
`--require-database-layout` and enforces the same capability before registration.
An unregistered historical install retains its existing eligibility. Emitting a
release contract does not inspect or modify the build host's registration.
See the [database compatibility evidence](../../docs/qa/PORTABLE_DATABASE_LAYOUT_COMPATIBILITY.md)
and the remaining complete-storage integration work before treating a custom
database layout as a supported whole installation.

An installation at `/data/GitRepos` can upgrade with the standalone installer and the new release checksum. The same upgrade option works with an HTTPS URL or a local archive.

```bash
sudo bash whaledeck-install.sh --upgrade --offline /path/to/new-release.tar --release-sha256 "$release_checksum"
```

Include the full Git history bundle for each changed repository as `repositories/whaledeck-history.bundle` or `repositories/database-platform-history.bundle`. From a complete build checkout on the release branch, create the bundle with `git bundle create --version=2 "$bundle_path" master` for Whale Deck, or use `main` for database-platform. The branches and tip commits must agree with the ordinary release snapshots. Publish these bundles only from release branches whose history is suitable for distribution.

The installer checks both existing checkout origins and branches, verifies that each change is a Git fast-forward, and requires the installed database image settings to match the new package's dependency lock. Builds that change the database version must follow the database platform's upgrade procedures before deploying Whale Deck with those pins. The ordinary installer without `--upgrade` continues to require exact revision matches for existing checkouts.

An upgrade uses the platform maintenance lock and revision ledger. Git refuses to replace an ignored local configuration file. After a deployment failure, rerun the same release to resume, or recover the last successful release.

### Manual recovery from a prebuilt release

Keep the archive and checksum of each successfully deployed release. Review the previous application's compatibility with the installed database schema before restoring it. For a completed upgrade, select the package for the preceding successful revision. For an interrupted upgrade, select the package for the last successful revision.

```bash
sudo bash whaledeck-install.sh --recover-previous --offline /path/to/previous-release.tar \
  --release-sha256 "$previous_checksum"

sudo bash whaledeck-install.sh --recover-previous --online https://releases.example.com/previous-release.tar \
  --release-sha256 "$previous_checksum"
```

The installer verifies the archive, its match to the revision ledger, and the installed database image pins. It redeploys the bundled Whale Deck host services and application images with the existing runtime configuration. The installed Git branch, database services and schema stay in place. The installer verifies the live revision before recording a successful rollback. Rerun with the same package to resume an interrupted recovery or verify a completed one.

For dependency-only installation:

```bash
sudo ./install.sh --dependencies-only
```

For a reproducible unattended run, export the variables from `install.env.example`, then use `--non-interactive`. A populated environment file contains secrets and must remain outside Git with mode `0600`.

Before stage 7, create the cloned Whale Deck repository's `.images.env` from `.images.env.example`, with each base image pinned to an immutable SHA-256 digest. The .NET SDK and Node toolchain run only inside those build images; the workstation is not polluted with project-language SDK packages. When a private `.env` does not yet exist, the installer idempotently provisions two Authentik OIDC applications from the resolved instance panel and identity addresses, creates or reuses the management API token, and writes the generated credentials directly into the mode-0600 runtime environment without printing them. Existing applications, tokens and `.env` credentials are retained on rerun. The migrator is built explicitly with the `tools` profile and runs once before API/Worker start.

To enable development workspaces, provision a development storage root in the host Agent and make the matching policy available to API and Worker through the optional `/etc/whaledeck/development-workspaces.env` file. Use Docker Compose 2.24 or newer and keep the file owned by root with mode `0600`. Set `DevelopmentWorkspaces__StorageRootIds__0` to the approved root ID and `DevelopmentWorkspaces__CreateGroupIds__0` to the authorized Authentik group UUID. Set `DevelopmentWorkspaces__Runtimes__node__Version` and `DevelopmentWorkspaces__Runtimes__node__Image` for Node, or use the `dotnet` runtime key for .NET. Each image must use an immutable digest and be available to the Agent. `DevelopmentWorkspaces__ReportRetentionDays` accepts 1–365 days and defaults to 14. New runs pin the configured period when queued. Apply the same policy when recreating both services. Test jobs require Host Agent protocol 1.67 for artifact transfer and retirement. Build jobs require protocol 1.65 with signed run control.

The registration catalog offers .NET/C#, Node.js/Vue, Python, and C# with Vue templates when their respective runtimes and budgets are available. To publish an additional combination, add a key under `DevelopmentWorkspaces__Templates` in the same policy file.

```dotenv
DevelopmentWorkspaces__Templates__team-validation__Runtimes__0=dotnet
DevelopmentWorkspaces__Templates__team-validation__Runtimes__1=node
DevelopmentWorkspaces__Templates__team-validation__Budget__CpuMillis=1000
DevelopmentWorkspaces__Templates__team-validation__Budget__MemoryMiB=1024
DevelopmentWorkspaces__Templates__team-validation__Budget__DiskMiB=4096
```

Template entries refer to the approved runtime keys. Registration checks the version digest against the live catalog and stores the original template reference with the pinned environment and budget. Apply runtime and template policy changes through the standard platform update.

For projects that need PostgreSQL during builds or tests, use Agent 1.98 or later and import the approved PostgreSQL 18 OCI image into the Runner cache. Set the image and version in the same workspace policy used by the API and Worker.

```dotenv
DevelopmentWorkspaces__Postgres__Version=18.6
DevelopmentWorkspaces__Postgres__Image=docker.io/library/postgres@sha256:885953109528ad3dfc90362b1a6f50a78620b5315be19f187753d267e484dc5b
DevelopmentWorkspaces__Templates__team-validation__WithPostgres=true
```

The template requires at least 500 millicores and 512 MiB of memory. Each task gets a fresh test database and the private socket path in `PGHOST`. Select this template when registering the workspace to pin the dependency version and digest.

Git source imports require Agent protocol 1.70. Register each approved HTTPS repository in the [host Git registry](../../docs/qa/DEVELOPMENT_WORKSPACE_SOURCE_GIT_RPC.md). In the same API and Worker policy file, set `DevelopmentWorkspaces__GitRepositories__example__Subjects__0` to an authorized Authentik subject and add numbered entries for additional subjects. Replace `example` with the repository ID. For a private repository, set `DevelopmentWorkspaces__GitRepositories__example__CredentialRef` to the matching host registry reference. Keep the token in the host credential file. Recreate both API and Worker after changing the grant. The default empty policy grants access to zero repositories.

The optional workspace IDE HTTPS Gateway uses the root-owned mode-`0600` file `/etc/whaledeck/https/gateway.env` to enable its Compose overlay during installation and platform updates. Prepare the approved panel, IDE and private preview DNS names, browser certificate, internal API certificate and API trust chain before enabling it. The [HTTPS Gateway setup](../../docs/qa/DEVELOPMENT_WORKSPACE_IDE_GATEWAY.md) lists the certificate paths, instance registration and private preview settings.

For runner-managed IDE instances, configure a `ManagedTargets` entry under `DevelopmentWorkspaceIde`, pin `DevelopmentWorkspaces__Runtimes__code-server__Version` to `4.146.0`, and pin the image to `codercom/code-server@sha256:d79d40986afbbfc859d9879536f3e22f03135b69886d378b54067ab3a5d50d1f`. Import the pinned image into the host runner cache and assign it to the intended workspace. Managed IDE runs require Agent protocol 1.82 and the bounded registry mount installed with the host components. For a fresh registry, the path `/run/whaledeck/workspace-ide` must be empty before starting the mount. Coordinate any existing manually registered sockets before switching that path. Enable the mount before recreating the API so its read-only bind includes the registry.

The [Python debugging image](../runtime-images/code-server-python/README.md), the [.NET debugging image](../runtime-images/code-server-dotnet/README.md), and the [Node.js debugging image](../runtime-images/code-server-node/README.md) are alternate `code-server` runtimes for Linux x86-64. Their recipes document build, offline import and runtime version selection. For a C# and Vue workspace, use the [combined .NET and Node.js image](../runtime-images/code-server-dotnet/README.md#use-net-and-nodejs-in-the-same-ide) to make both toolchains available in the same managed IDE.

For managed pytest runs, use the [Python test runtime installer](../runtime-images/python-test/README.md) and apply the standard platform update. The installer prepares an optional `python` runtime policy for both API and Worker. Select `python` when registering the workspace. The same workspace can also include its selected `code-server` IDE. Pytest tasks require Agent 1.92 and produce JUnit and Cobertura evidence.

The [desktop VS Code extension](../local-ide/vscode/README.md) uses the same managed IDE run and HTTPS origin. The host installer supplies `whaledeck-local-ide` to the IDE workload. Start it in that workload before authorizing the extension from the run page. Desktop .NET debugging uses the pinned .NET Web IDE runtime and a project built with portable PDBs. Desktop Python debugging uses the pinned Python Web IDE runtime and its bundled debugpy.

```bash
sudo systemd-tmpfiles --create /etc/tmpfiles.d/whaledeck-workspace-ide.conf
sudo systemctl enable --now 'run-whaledeck-workspace\x2dide.mount'
findmnt --mountpoint /run/whaledeck/workspace-ide
```

On the workspace run page, select the Web IDE task. The launch button appears after the trusted host runner publishes the healthy instance. Confirming a workspace stop plan that names an IDE run revokes workspace sessions and requests cancellation of that run. The workspace remains in the stopping state until the run has settled and the host confirms the workspace stop.

The installer targets Ubuntu or Debian with systemd. New installations can use the default local storage or specify separate runtime and backup locations. Source checks report HTTP response latency; they do not automatically switch to an untrusted package mirror. An existing signed apt source is reused. A fresh Docker source is signed with the official key. Interactive mirror setup prompts `Y/n`; unattended runs preserve the current configuration unless explicitly configured. A mirror change merges unknown Docker settings, validates the candidate, waits for Docker and restores the original on failure.

The installer never accepts arbitrary commands or script paths. An existing repository must be clean and its origin must match before it is fast-forwarded. It does not delete database bind mounts, replace an existing Docker configuration wholesale, or expose database ports. Migration from the legacy running stack is an explicit separate operation; the dependency installer detects conflicting data mounts and stops.

The default source branch is `master`; unreleased development checkout requires `--source-branch dev`. The full install has **not** passed workstation acceptance yet. See [implementation status](../../docs/IMPLEMENTATION_STATUS.md) before attempting a production deployment.

Reference: [1Panel official installer](https://github.com/1Panel-dev/installer/blob/v2/install.sh). Whale Deck uses its own scripts and retains the project's HTTP/IP, Authentik and database-network boundaries.

The December 11 scope addition requires independent installation and application deployment on any host meeting the declared platform and resource requirements. This remains work in progress; see the [portable host requirements and gaps](../../docs/PORTABLE_HOST_INSTALLATION.md). Authentik application presentation now takes its panel origin from that instance's unique strict authorization callback, preserving its actual host, scheme and port. The initializer, API panel/identity selection and MaintenanceHost now consume the shared instance address profile. Storage layout, full package refresh and clean-machine acceptance still require further work; address validation alone does not establish portable installation acceptance.

Current scope and acceptance are defined by the [59-task goal and explicit additions](../../docs/GOAL_P0_P5.md). The C# Tavern/provider/Live2D dependencies are planned; this installer does not yet claim to install or validate them. The Docker mirror configuration rollback above is a connection/configuration safety mechanism, not automatic rollback of a dev application release; dev releases continue to be fixed and overwritten.

### Instance address selection

Set `--host HOST` (or `WHALEDECK_INSTALL_HOST`) to the concrete panel hostname/IP. The optional `--external-host HOST` supplies a second entrypoint; otherwise both use the same host. Fresh defaults use HTTP panel port 8080 and identity port 8081. Omit host only when read-only interface/route inspection can select a unique address. A guest without a network adapter needs an explicit host. This does not configure a NIC, DNS or TLS.

Existing private runtime addresses and credentials take precedence and are not rewritten by host flags. Custom panel origins and identity authorities may have different hosts, schemes and ports; use explicit configuration for a reverse proxy. A conflicting installation host is rejected. The installer embeds the common profile resolver and writes root:whaledeck/0640 public issuer metadata for MaintenanceHost. The [configuration and actual identity-service validation](../../docs/qa/INSTANCE_INSTALL_ADDRESSES.md) document the schema, compatibility behavior and remaining acceptance work. Call `provision-authentik.sh`, which supplies the shared validation source, rather than executing the provisioning body by itself.

### Repository installation directory

`--install-root PATH` selects the parent of `whale-deck` and `database-platform`. With no explicit flag or nonempty `WHALEDECK_INSTALL_ROOT`, installation follows the root-owned instance registration; an unregistered legacy instance uses `/data/GitRepos`. Existing registrations cannot be redirected by reinstall or maintenance flags. The host installer publishes public repository metadata, renders the matching registry path and release-scan isolation, and maintenance uses the live checkout even when building from a temporary recovery tree. Paths must be normalized absolute names without symbolic-link aliases, whitespace or shell/systemd special characters. See the [verified repository path behavior and remaining host adaptation](../../docs/qa/PORTABLE_REPOSITORY_PATHS.md). Data/backup filesystem and Unix-account constraints remain pending.


### Bundled procurement catalog identity

New source revisions embed the purchase application template identity in `src/WhaleDeck.Contracts/Applications/purchase-list-generator.json`. When creating a complete release, continue supplying `--source-repository` and the exact `--source` SHA. The packager reads the committed descriptor and rejects purchase payloads whose immutable image, source snapshot or platform differs. Dirty checkout changes cannot replace that identity. Earlier source revisions without this descriptor and the version-one seven-file payload reader retain compatibility. The catalog and native template require the exact local Linux amd64 image and create an owned retained data volume. Exact release 93591828 passed clean online and actual no-VNIC offline first installation, same-package replay and independent reboot. Its verified online installation snapshot separately passed real native-catalog UI installation with the automatic data volume, persisted lists/XLSX, expected failed configuration with explicit repair, and actual reboot followed by a new login. That UI guest used a restricted QA adapter. This establishes the recorded Ubuntu Server 26.04 amd64 QA configuration, not a minimum-resource or other-platform claim; the outer command-retirement discrepancy and original failures remain recorded. See [versioned acceptance evidence](../../docs/qa/BUNDLED_PURCHASE_CATALOG.md).


## Fresh resource profiles

`--resource-profile legacy|compact` and `WHALEDECK_INSTALL_RESOURCE_PROFILE` select
one fresh-install template across source, online and offline installation. Empty
selection retains an installed profile; a fresh instance defaults to `legacy`.
The `compact` template is a candidate configuration awaiting complete smaller-host
qualification. Parameter availability does not establish a host RAM minimum.

The installer ships a read-only planner, the exact database resource reader and
`resource-profiles.json`. The latter records the pinned database revision and 25
production-file hashes. Selected database code is inspected through immutable Git
objects, not imported or executed for early planning. New releases emit
`capabilities/resource-profiles.json`, bound to both actual source revisions and
the database contract digest. Compact installation refuses an absent, mismatched
or old capability before release package installation, upgrade intent or service
changes. The standalone installer carries the same reader and checks.

Planning covers all six database/cache containers, both Authentik services and
WhaleDeck gateway/API/Worker, including caches that must fit their respective
container limits. It checks an uncreated checkout without creating directories,
credentials or storage registration. Existing private files retain their values;
a missing marker in an older file means `legacy`. A conflicting explicit profile,
missing half of a private environment pair, contradictory component marker or
unsafe private-file metadata is refused. New database/identity exports that their
generators would not preserve are refused; core resource exports are saved in a
fresh WhaleDeck private file. Replays do not silently convert profiles.

```bash
python3 -B -I deploy/install/resource-plan.py plan \
  --database-repository /srv/whaledeck/database-platform \
  --source-repository /srv/whaledeck/whale-deck --profile compact
```

Use the same flag with `--online` or `--offline` and the corresponding published
archive checksum. Stock legacy limits and old archives remain separate from a
compact qualification; an old release without resource capability cannot install
or recover a compact instance. Exact package, first/replay/reboot, actual business
and physical-workstation evidence are still required before promotion to master.
