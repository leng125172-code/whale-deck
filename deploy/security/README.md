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
