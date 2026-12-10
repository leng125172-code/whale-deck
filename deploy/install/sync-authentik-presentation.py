#!/usr/bin/env python3
"""Sync only Whale Deck's two Authentik entries, icons and full logout flow.

Use the running API's private environment in memory, or the freshly provisioned
private fragment during installation. Never print credentials or API responses.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import shlex
import subprocess
import time
from pathlib import Path
from urllib.parse import urlsplit, urlunsplit

import requests

ORIGIN = (
    "http://127.0.0.1:18081"
    if os.environ.get("WHALEDECK_AUTHENTIK_INSTALL_GATEWAY") == "1"
    else "http://127.0.0.1:8081"
)


class SyncProgress:
    """Keep bounded operation names and timings, never request or exception text."""

    def __init__(self) -> None:
        self.stage = "configuration"
        self.elapsed_ms = 0
        self.status = None

    def request(self, stage, session, method, url, **kwargs):
        self.stage = stage
        self.status = None
        started = time.monotonic()
        try:
            response = session.request(method, url, **kwargs)
            self.status = response.status_code
            response.raise_for_status()
            return response
        finally:
            self.elapsed_ms = round((time.monotonic() - started) * 1000)

    def failure(self, error: Exception) -> str:
        if isinstance(error, requests.HTTPError):
            kind = "http"
        elif isinstance(error, requests.Timeout):
            kind = "timeout"
        elif isinstance(error, requests.ConnectionError):
            kind = "connection"
        elif isinstance(error, requests.RequestException):
            kind = "request"
        elif isinstance(error, (ValueError, KeyError, TypeError)):
            kind = "invalid-data"
        else:
            kind = "operation"
        status = f", HTTP={self.status}" if type(self.status) is int else ""
        return ("Authentik presentation synchronization failed "
                f"(stage={self.stage}, kind={kind}{status}, elapsedMs={self.elapsed_ms}); "
                "check connectivity, API permissions and flow availability.")


def main(progress: SyncProgress) -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--env-file", type=Path)
    arguments = parser.parse_args()
    if arguments.env_file:
        values = {}
        for line in arguments.env_file.read_text().splitlines():
            fields = shlex.split(line)
            if len(fields) == 1 and "=" in fields[0]:
                key, value = fields[0].split("=", 1)
                values[key] = value
        token = values["WHALEDECK_AUTHENTIK_API_TOKEN"]
    else:
        result = subprocess.run(
            ["docker", "inspect", "--format", "{{json .Config.Env}}", "whaledeck-api"],
            check=True, capture_output=True, text=True, timeout=20,
        )
        values = dict(line.split("=", 1) for line in json.loads(result.stdout) if "=" in line)
        token = values["Authentication__Authentik__ApiToken"]
    session = requests.Session()
    session.trust_env = False
    session.headers["Authorization"] = f"Bearer {token}"
    api = ORIGIN + "/api/v3/"
    flow = progress.request("invalidation-flow", session, "GET", api + "flows/instances/",
                            params={"slug": "default-invalidation-flow"}, timeout=20)
    flows = [item for item in flow.json()["results"] if item["slug"] == "default-invalidation-flow"]
    if len(flows) != 1:
        raise RuntimeError("The full-session invalidation flow is missing.")
    assets = Path(__file__).resolve().parents[2] / "web/public/images"
    mark = base64.b64encode((assets / "whaledeck-mark.png").read_bytes()).decode("ascii")
    for slug, address, title, description in [
        ("internal", "192.168.22.19", "Whale Deck · 内网", "内网入口 · 192.168.22.19"),
        ("external", "192.168.100.13", "Whale Deck · 外网侧局域网", "外网侧局域网入口 · 192.168.100.13（非公网开放）"),
    ]:
        icon = (assets / f"whaledeck-{slug}.svg").read_text().replace(
            'href="whaledeck-mark.png"', f'href="data:image/png;base64,{mark}"',
        ).encode()
        # Content-addressed files make repeated sync safe without overwriting
        # or deleting files that might be referenced by another application.
        filename = f"whaledeck-{slug}-{hashlib.sha256(icon).hexdigest()[:12]}.svg"
        files = progress.request(f"{slug}-icon-list", session, "GET", api + "admin/file/",
                                 params={"usage": "media", "search": filename}, timeout=20)
        if not any(item["name"] == filename for item in files.json()):
            progress.request(f"{slug}-icon-upload", session, "POST", api + "admin/file/",
                             data={"usage": "media", "name": filename},
                             files={"file": (filename, icon, "image/svg+xml")}, timeout=30)
        app_url = api + f"core/applications/whaledeck-{slug}/"
        application = progress.request(f"{slug}-application-read", session, "GET", app_url, timeout=20)
        app = application.json()
        provider_id = app["provider"]
        if not provider_id:
            raise RuntimeError("Whale Deck has no OIDC provider.")
        progress.request(f"{slug}-provider-update", session, "PATCH", api + f"providers/oauth2/{provider_id}/",
                         json={"invalidation_flow": flows[0]["pk"]}, timeout=20)
        changed = progress.request(f"{slug}-application-update", session, "PATCH", app_url, json={
            "name": title, "meta_description": description, "meta_icon": filename,
            "meta_launch_url": f"http://{address}:8080/api/v1/auth/login?returnUrl=%2F",
        }, timeout=20)
        updated = changed.json()
        icon_url = updated["meta_icon_url"]
        if not icon_url or updated["meta_launch_url"] != f"http://{address}:8080/api/v1/auth/login?returnUrl=%2F":
            raise RuntimeError("Application presentation verification failed.")
        media = urlsplit(icon_url)
        if media.scheme not in ("", "http", "https") or not media.path.startswith("/") or media.path.startswith("//"):
            raise RuntimeError("Unexpected Authentik icon URL.")
        local_media = urlunsplit(("http", urlsplit(ORIGIN).netloc, media.path, media.query, ""))
        with requests.Session() as anonymous:
            anonymous.trust_env = False
            verified = progress.request(f"{slug}-icon-verify", anonymous, "GET", local_media,
                                        timeout=30, allow_redirects=False)
            if verified.status_code != 200 or hashlib.sha256(verified.content).digest() != hashlib.sha256(icon).digest():
                raise RuntimeError("Uploaded application icon differs from source.")
        print(f"Configured whaledeck-{slug}: {address}, uploaded icon verified, full logout enabled.")


if __name__ == "__main__":
    progress = SyncProgress()
    try:
        main(progress)
    except Exception as error:
        # Requests exceptions can include remote response content; keep errors
        # intentionally bounded and free of credentials.
        raise SystemExit(progress.failure(error)) from None
