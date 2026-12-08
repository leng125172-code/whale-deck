# Release image software inventories and vulnerability reports

Generate CycloneDX and native Syft reports for the application, dependency and optional Runner images in a prepared Whale Deck release. The command uses the complete release checksum, the dependency and Runner locks, and the application revision from the release manifest. It reads local archives and runs without a Docker daemon or root privileges.

Download the Linux archive for the scanning machine from the [pinned Syft release](https://github.com/anchore/syft/releases/tag/v1.57.2). Keep that archive alongside the release media for offline use. The command checks its pinned checksum before extracting the executable.

```bash
python3 -I deploy/security/release-sbom.py /path/to/release.tar \
  --release-sha256 "$(cat /path/to/release.sha256)" \
  --syft-archive /path/to/syft_1.57.2_linux_amd64.tar.gz \
  --output /path/to/release-image-inventory.zip
```

Use an existing output directory with enough temporary space for the verified release and OCI contents. The command publishes the new ZIP after every catalog has succeeded. Each CycloneDX and Syft JSON pair is bound in `inventory.json` to its OCI manifest digest and file checksums. The inventory also contains the archive checksum, the source and database revisions, and the pinned generator version.

Syft uses two catalog workers per image to fit the offline scan service's resource budget. All catalogers selected by the pinned scanner still run.

## Vulnerability reports

Use the Linux archive from the [pinned Grype release](https://github.com/anchore/grype/releases/tag/v0.122.1) and a local schema v6 database. To prepare that cache, verify the Grype release archive against the checksum pinned in `release-sbom.py`, extract the executable into a private tools directory, then update the cache from [Anchore's official database source](https://oss.anchore.com/docs/guides/vulnerability/database/).

```bash
GRYPE_CHECK_FOR_APP_UPDATE=false \
  GRYPE_DB_CACHE_DIR=/path/to/grype-db \
  GRYPE_DB_UPDATE_URL=https://grype.anchore.io/databases \
  /path/to/verified/grype db update
```

Transfer the prepared cache and tool archives together for offline use. The following command rejects a missing, invalid, or more than five-day-old database. It generates the inventories, raw Grype reports, scanner diagnostics, remediation findings and database provenance in the same ZIP without refreshing the cache.

```bash
python3 -I deploy/security/release-sbom.py /path/to/release.tar \
  --release-sha256 "$(cat /path/to/release.sha256)" \
  --syft-archive /path/to/syft_1.57.2_linux_amd64.tar.gz \
  --grype-archive /path/to/grype_0.122.1_linux_amd64.tar.gz \
  --grype-db /path/to/grype-db \
  --output /path/to/release-image-audit.zip
```

The remediation report records installed and fixed versions when the advisory supplies them. An optional `--exceptions` JSON document contains an `exceptions` array. Each exception has `manifestDigest`, `vulnerability`, `packageUrl`, `expires` (UTC date in YYYY-MM-DD), and `reason`. An applicable exception marks the finding and preserves it in both reports. Expired exceptions leave the finding open.

## Publish a completed report to the administrator panel

The host installer creates the root-owned catalog at `/var/lib/whaledeck-release-audits`. Compose mounts only that directory into the API in read-only mode. Publish a verified ZIP under its full SHA-256 so the panel can identify the exact bytes. The command below publishes an independent copy without replacing an existing report.

```bash
report=/path/to/release-image-audit.zip
report_sha256=$(sha256sum -- "$report" | awk '{print $1}')
sudo bash -s -- "$report" "$report_sha256" <<'PUBLISH'
set -Eeuo pipefail
catalog=/var/lib/whaledeck-release-audits
[[ $2 =~ ^[a-f0-9]{64}$ ]]
temporary=$(mktemp "$catalog/.pending.XXXXXXXX")
trap 'if [[ -e $temporary ]]; then unlink -- "$temporary"; fi' EXIT
install -T -o root -g whaledeck -m 0640 -- "$1" "$temporary"
printf '%s  %s\n' "$2" "$temporary" | sha256sum -c -
mv -T --no-clobber -- "$temporary" "$catalog/$2.zip"
[[ ! -e $temporary ]]
PUBLISH
```

Administrators can open **镜像审计报告** from **运行与监控**. The panel shows the newest published reports and verifies the archive digest when opening or downloading one. Downloads record the administrator, report hash, release hash and trace ID before returning the archive. Accepted ZIP files are at most 256 MiB. The scanner runs separately from the panel publication step.

## Queue an offline scan from the administrator panel

The host installer provides a separate systemd service for scanning. Prepare these inputs on the host before opening **镜像审计报告**:

| Input | Location below `/var/lib/whaledeck-release-audit-inputs` |
| --- | --- |
| Verified release archive | `releases/<release SHA-256>.tar` |
| Pinned Syft Linux archive | `syft.tar.gz` |
| Pinned Grype Linux archive | `grype.tar.gz` |
| Prepared Grype database | `grype-db/6/vulnerability.db` and `grype-db/6/import.json` |
| Optional approved exception policy | `exceptions/<release SHA-256>.json` |

Use root ownership and the `whaledeck-release-scan` group, mode `0750` for release and scanner input directories and `0640` for their files. Copy each release archive to a temporary file in the releases directory, verify its SHA-256, and rename it to the digest-based name after the copy finishes. Refresh the database or scanner archives between scans. The exception policy uses the JSON format above and can be installed as a `root:root` file with mode `0600`. The scanner snapshots the file when the host starts the job. The report and download audit carry the policy's SHA-256. Expired rules leave their findings open while keeping the recorded exception and fix versions.

Enter the verified archive digest and select **扫描发布包**. The existing task page follows the job and offers cancellation. A terminal failure can be retried as a new job for the same release digest. The service uses a dedicated account, a private network namespace and a single scan slot. It checks scanner and release digests and requires scratch space of at least four times the archive size plus the database size and 1 GiB. Grype uses a private copy of the prepared database. A successful scan publishes its ZIP by report digest to the administrator catalog and records the result with the job. The job's **下载扫描报告** link returns the published ZIP through the audited download endpoint.

The task distinguishes an unverifiable database cache from a valid cache whose build is more than five days old. Refresh the staged cache from the approved feed and retry the task with the same release digest. Both database failures stop before image cataloging and preserve existing reports.

If an image scanner fails, the scan service journal records the scanner, image target, and whether the process exited, received a signal, or timed out. The recorded message excludes scanner output and image metadata.
