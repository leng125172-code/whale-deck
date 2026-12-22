#!/usr/bin/env python3
"""Read-only image-cleanup preflight; never submits or executes a cleanup job."""

from __future__ import annotations

import json
from pathlib import Path
import re
import subprocess
from decimal import Decimal, ROUND_HALF_UP
from urllib.parse import quote

from validate_databases import Api
from validate_oidc import authenticate, required_environment


def docker_get(path: str) -> object:
    result = subprocess.run(
        ["curl", "--unix-socket", "/var/run/docker.sock", "--noproxy", "*",
         "--silent", "--show-error", "--fail", "--max-time", "10", f"http://localhost{path}"],
        check=True, text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=15,
    )
    return json.loads(result.stdout)


def inventory() -> tuple[list[str], list[str], list[str]]:
    images = sorted(item["Id"] for item in docker_get("/images/json?all=1"))
    volumes = sorted(item["Name"] for item in docker_get("/volumes").get("Volumes") or [])
    containers = sorted(item["Id"] for item in docker_get("/containers/json?all=1"))
    return images, volumes, containers


def bytes_text(value: int) -> str:
    size = Decimal(value)
    units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"]
    unit = 0
    while size >= 1024 and unit < len(units) - 1:
        size /= 1024
        unit += 1
    text = str(int(size)) if unit == 0 else format(size.quantize(Decimal("0.01"), rounding=ROUND_HALF_UP), "f").removesuffix("0")
    return f"{text} {units[unit]}"


def eligible_images(dangling: list[dict], containers: list[dict]) -> list[dict]:
    manifests = Path(__file__).resolve().parents[2] / "src/WhaleDeck.Contracts/Applications"
    purchase = json.loads((manifests / "purchase-list-generator.json").read_text())
    sites = json.loads((manifests / "site-examples.json").read_text())
    protected = {purchase["image"], *(site["manifest"] for site in sites["images"].values())}
    protected.update(container["ImageID"] for container in containers)
    result = []
    for image in dangling:
        labels = image.get("Labels") or {}
        if image["Id"] in protected or image.get("Containers", -1) > 0:
            continue
        if any(labels.get("io.whaledeck." + key, "false").lower() != "false"
               for key in ("protected", "keep", "retain")):
            continue
        if set(image.get("RepoTags") or []) - {"<none>:<none>"}:
            continue
        if set(image.get("RepoDigests") or []) - {"<none>@<none>"}:
            continue
        result.append(image)
    return sorted(result, key=lambda item: item["Id"])


def main() -> int:
    base = required_environment("WHALEDECK_URL").rstrip("/")
    session, _ = authenticate(base, required_environment("VALIDATION_USERNAME"), required_environment("VALIDATION_PASSWORD"))
    api = Api(base, session)
    before = inventory()
    query = quote(json.dumps({"dangling": {"true": True}}, separators=(",", ":")))
    dangling = docker_get(f"/images/json?all=1&filters={query}")
    eligible = eligible_images(dangling, docker_get("/containers/json?all=1"))
    total = sum(item["Size"] for item in eligible)
    plan = api.post("containers/prune/plan", {
        "resourceId": None, "parameters": {"images": "true", "volumes": "false"},
    }, 200).json()
    expected = f"清理未使用的悬空镜像，预计最多回收 {bytes_text(total)}"
    if plan.get("changes") != [expected, *(image["Id"] for image in eligible)] or not plan.get("planHash"):
        raise RuntimeError("Image-cleanup preflight did not match native dangling-only capacity")
    if not re.fullmatch(r".*\d+(?:\.\d+)? (?:B|KiB|MiB|GiB|TiB|PiB|EiB)", expected):
        raise RuntimeError("Cleanup capacity has an invalid unit")
    if inventory() != before:
        raise RuntimeError("Read-only preflight unexpectedly changed image, volume or container inventory")
    print(expected)
    print(f"PASS: native dangling-only estimate ({len(eligible)} of {len(dangling)} images); image/volume/container inventories unchanged; no cleanup job submitted")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
