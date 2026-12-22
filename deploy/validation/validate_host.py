#!/usr/bin/env python3
"""Validate read-only host APIs and the bounded diagnostic bundle flow."""

from __future__ import annotations

from datetime import datetime
import io
import json
import os
import re
import tarfile
import time

from validate_databases import Api
from validate_governance import request
from validate_oidc import authenticate, required_environment


def validate_storage_usage(storage: list[dict], rows: list[dict]) -> None:
    mounted = 0
    for item in storage:
        attrs = item["attributes"]
        if "usagePercent" not in attrs:
            continue
        used, available, size = (int(attrs[key]) for key in ("usedBytes", "availableBytes", "filesystemSizeBytes"))
        capacity = used + available
        if (not attrs["mountPoints"].startswith("/") or min(used, available) < 0
                or not 0 < capacity <= size or int(attrs["usagePercent"]) != (100 * used + capacity - 1) // capacity):
            raise RuntimeError("Inconsistent mounted filesystem usage")
        mounted += 1
    if not mounted:
        raise RuntimeError("No mounted filesystem reported usage")

    expected = {"/var/log", "/var/cache"}
    roots = {}
    children = {path: [] for path in expected}
    for row in rows:
        attrs = row["attributes"]
        name = row["name"]
        if row["isProtected"] is not True or row["state"] not in {"Complete", "Partial", "Limited"}:
            raise RuntimeError("Directory scan was unavailable or returned an unprotected result")
        size = int(attrs["allocatedBytes"])
        if size < 0 or size % 512:
            raise RuntimeError("Expected allocated disk blocks")
        if row["type"] == "StorageRoot" and name in expected and name not in roots:
            if not 0 <= int(attrs["skipped"]) <= int(attrs["entries"]) <= 20000:
                raise RuntimeError("Invalid directory scan counts")
            roots[name] = size
        elif row["type"] == "StorageDirectory" and attrs["root"] in expected:
            parent, _, leaf = name.rpartition("/")
            if parent != attrs["root"] or leaf in ("", ".", ".."):
                raise RuntimeError("Unexpected directory scope")
            children[parent].append(size)
        else:
            raise RuntimeError("Unexpected directory result")
    if roots.keys() != expected or len({row["name"] for row in rows}) != len(rows):
        raise RuntimeError("Incomplete or repeated directory results")
    for path, sizes in children.items():
        if len(sizes) > 8 or sizes != sorted(sizes, reverse=True) or sum(sizes) > roots[path]:
            raise RuntimeError("Invalid directory ranking")


def validate_docker_usage(rows: list[dict]) -> bool:
    if any(row.get("type") != "DockerUsage" or row.get("isProtected") is not True for row in rows):
        raise RuntimeError("Unexpected Docker storage resource")
    if len(rows) == 1 and rows[0]["name"] == "summary" and rows[0]["state"] == "Running":
        if rows[0]["attributes"]:
            raise RuntimeError("Unexpected data in pending Docker usage response")
        return False
    if len(rows) != 2 or {row["name"] for row in rows} != {"images", "build-cache"}:
        raise RuntimeError("Incomplete Docker storage response")
    timestamps = set()
    for row in rows:
        attrs = row["attributes"]
        required = {"count", "sizeBytes", "sampledAt"}
        optional = {"reclaimableBytes", "activeCount", "sharedBytes"}
        if row["state"] != "Complete" or not required <= attrs.keys() <= required | optional:
            raise RuntimeError("Invalid Docker usage fields")
        timestamp = datetime.fromisoformat(attrs["sampledAt"])
        if timestamp.tzinfo is None:
            raise RuntimeError("Docker usage timestamp must include timezone")
        timestamps.add(timestamp)
        values = {key: int(value) for key, value in attrs.items() if key != "sampledAt"}
        if min(values.values()) < 0 or values.get("activeCount", 0) > values["count"]:
            raise RuntimeError("Invalid Docker usage counts")
        if max(values.get("sharedBytes", 0), values.get("reclaimableBytes", 0)) > values["sizeBytes"]:
            raise RuntimeError("Docker estimate exceeds reported size")
    if len(timestamps) != 1:
        raise RuntimeError("Mixed Docker usage snapshots")
    return True


def check_docker_usage(api: Api) -> None:
    deadline = time.monotonic() + 135
    while time.monotonic() < deadline:
        response = request(api, "GET", "host/docker-usage")
        if "no-store" not in response.headers.get("Cache-Control", "").lower():
            raise RuntimeError("Docker usage response must disable HTTP caching")
        if validate_docker_usage(response.json()):
            return
        time.sleep(2)
    raise RuntimeError("Docker usage scan did not finish")


def main() -> int:
    base_url = required_environment("WHALEDECK_URL").rstrip("/")
    session, _ = authenticate(
        base_url,
        required_environment("VALIDATION_USERNAME"),
        required_environment("VALIDATION_PASSWORD"),
    )
    api = Api(base_url, session)

    interfaces = request(api, "GET", "host/network-interfaces").json()
    if not interfaces or not any(item.get("attributes", {}).get("addresses") for item in interfaces):
        raise RuntimeError("The host network inventory did not contain an addressed interface")

    storage = request(api, "GET", "host/storage-devices").json()
    if not storage or not any(item.get("type") == "BlockDevice" for item in storage):
        raise RuntimeError("The host storage inventory did not contain a block device")

    directories = request(api, "GET", "host/storage-directories")
    if "no-store" not in directories.headers.get("Cache-Control", "").lower():
        raise RuntimeError("Directory scan must disable response caching")
    validate_storage_usage(storage, directories.json())
    check_docker_usage(api)

    journal = request(api, "GET", "host/journal?take=20&sinceMinutes=1440").json()
    if not isinstance(journal, list):
        raise RuntimeError("The bounded journal query did not return a list")

    containers = request(api, "GET", "containers?includeStopped=true").json()
    running = next((item for item in containers if item.get("state") == "running"), None)
    if not running:
        raise RuntimeError("The Docker inventory did not contain a running container")
    container_id = running.get("id")
    if not isinstance(container_id, str) or not container_id:
        raise RuntimeError("The running container did not contain an id")
    stats = request(api, "GET", f"containers/{container_id}/stats").json()
    values = stats.get("values") if isinstance(stats, dict) else None
    if not isinstance(values, dict) or not {"cpu", "memory", "network", "block", "pids"}.issubset(values):
        raise RuntimeError("The bounded container statistics did not contain the expected values")
    logs = request(api, "GET", f"containers/{container_id}/logs?tail=20&sinceMinutes=60").json()
    if not isinstance(logs.get("lines"), list) or not isinstance(logs.get("truncated"), bool):
        raise RuntimeError("The bounded container log query did not return the expected shape")

    diagnostic_request = {
        "resourceId": None,
        "parameters": {},
        "planHash": None,
        "confirmed": False,
        "idempotencyKey": "host-validation-" + os.urandom(8).hex(),
    }
    submitted = request(
        api,
        "POST",
        "platform/diagnostic-bundle",
        payload=diagnostic_request,
        expected=202,
    ).json()
    job_id = submitted["id"]
    duplicate = request(
        api,
        "POST",
        "platform/diagnostic-bundle",
        payload=diagnostic_request,
        expected=202,
    ).json()
    if duplicate.get("id") != job_id:
        raise RuntimeError("The idempotency key created a duplicate job")
    deadline = time.monotonic() + 90
    job: dict[str, object] = submitted
    while time.monotonic() < deadline:
        job = request(api, "GET", f"jobs/{job_id}").json()
        if job.get("state") in {"Succeeded", "Failed", "Canceled"}:
            break
        time.sleep(2)
    if job.get("state") != "Succeeded":
        raise RuntimeError(f"Diagnostic bundle job ended in {job.get('state')} / {job.get('errorCode')}")

    event_url = f"{base_url}/api/v1/jobs/{job_id}/events"
    event_stream = session.get(event_url, headers={"Accept": "text/event-stream"}, timeout=20)
    event_stream.raise_for_status()
    if "text/event-stream" not in event_stream.headers.get("Content-Type", ""):
        raise RuntimeError("The job event endpoint did not return an SSE stream")
    event_ids = [int(value) for value in re.findall(r"^id:\s*(\d+)\s*$", event_stream.text, re.MULTILINE)]
    if not event_ids:
        raise RuntimeError("The job SSE stream did not contain progress events")
    replay = session.get(
        event_url,
        headers={"Accept": "text/event-stream", "Last-Event-ID": str(max(event_ids))},
        timeout=20,
    )
    replay.raise_for_status()
    if re.search(r"^id:\s*\d+\s*$", replay.text, re.MULTILINE):
        raise RuntimeError("Last-Event-ID replayed an already consumed job event")

    result = json.loads(str(job.get("resultJson") or "{}"))
    bundle_id = result.get("bundleId")
    if not isinstance(bundle_id, str) or len(bundle_id) != 32:
        raise RuntimeError("The diagnostic bundle result did not contain a valid bundle id")

    download = request(api, "GET", f"platform/diagnostics/{bundle_id}")
    if len(download.content) > 10 * 1024 * 1024:
        raise RuntimeError("The diagnostic bundle exceeded the size limit")
    with tarfile.open(fileobj=io.BytesIO(download.content), mode="r:gz") as archive:
        names = {name.removeprefix("./") for name in archive.getnames()}
        required = {"metadata.json", "kernel.txt", "storage.txt", "services.txt", "containers.jsonl", "docker-version.json", "recent-errors.txt"}
        if not required.issubset(names):
            raise RuntimeError(f"Diagnostic bundle is missing files: {sorted(required - names)}")

    print(
        f"Host validation passed: {len(interfaces)} interfaces, {len(storage)} storage records, "
        f"{len(journal)} journal entries, container telemetry, idempotent SSE jobs and a "
        f"{len(download.content)} byte diagnostic bundle"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
