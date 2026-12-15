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
import ipaddress
import re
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

    def __init__(self, *, retry_install_read: bool = False) -> None:
        self.read_retry_available = retry_install_read
        self.stage = "configuration"
        self.elapsed_ms = 0
        self.status = None

    def request(self, stage, session, method, url, **kwargs):
        self.stage = stage
        self.status = None
        started = time.monotonic()
        try:
            try:
                response = session.request(method, url, **kwargs)
            except requests.Timeout:
                # One extra read for the entire installation. Never repeat a write or a completed HTTP response.
                if not self.read_retry_available or method != "GET":
                    raise
                self.read_retry_available = False
                elapsed = round((time.monotonic() - started) * 1000)
                print(f"Authentik read timed out (stage={stage}, elapsedMs={elapsed}). Retrying once.", flush=True)
                time.sleep(2)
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

def panel_origin(provider: dict, slug: str) -> str:
    """Use this instance's explicit authorization callback; never guess a host."""
    redirects = provider.get("redirect_uris")
    if not isinstance(redirects, list) or len(redirects) > 128:
        raise ValueError("OIDC callback configuration requires review.")
    origins = set()
    for redirect in redirects:
        if not isinstance(redirect, dict):
            raise ValueError("Invalid OIDC callback configuration.")
        if (redirect.get("matching_mode") != "strict"
                or redirect.get("redirect_uri_type") != "authorization"):
            continue
        url = redirect.get("url")
        if (not isinstance(url, str) or len(url) > 2048 or "\\" in url
                or any(ord(char) < 33 or ord(char) > 126 for char in url)):
            raise ValueError("Invalid OIDC callback address.")
        parsed = urlsplit(url)
        if (parsed.scheme not in ("http", "https") or not parsed.hostname
                or parsed.username is not None or parsed.password is not None
                or parsed.query or parsed.fragment or parsed.port == 0 or parsed.netloc.endswith(":")):
            raise ValueError("Invalid OIDC callback address.")
        host = parsed.hostname
        if "%" in host:
            raise ValueError("Invalid OIDC callback host.")
        try:
            ipaddress.ip_address(host)
        except ValueError:
            if (len(host) > 253 or any(not re.fullmatch(
                    r"[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?", label)
                    for label in host.split("."))):
                raise ValueError("Invalid OIDC callback host.") from None
        if parsed.path == f"/signin-oidc/{slug}":
            origins.add(urlunsplit((parsed.scheme, parsed.netloc, "", "", "")))
    if len(origins) != 1:
        raise ValueError("One explicit panel callback origin is required.")
    return origins.pop()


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
    for slug, title in [
        ("internal", "Whale Deck · 内网"),
        ("external", "Whale Deck · 备用入口"),
    ]:
        app_url = api + f"core/applications/whaledeck-{slug}/"
        application = progress.request(f"{slug}-application-read", session, "GET", app_url, timeout=20)
        provider_id = application.json()["provider"]
        if type(provider_id) is not int or not 0 < provider_id <= 2147483647:
            raise ValueError("Whale Deck has no valid OIDC provider.")
        configured = progress.request(f"{slug}-provider-read", session, "GET",
                                      api + f"providers/oauth2/{provider_id}/", timeout=20)
        origin = panel_origin(configured.json(), slug)
        description = f"本机入口 · {origin}"
        launch_url = origin + "/api/v1/auth/login?returnUrl=%2F"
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
        progress.request(f"{slug}-provider-update", session, "PATCH", api + f"providers/oauth2/{provider_id}/",
                         json={"invalidation_flow": flows[0]["pk"]}, timeout=20)
        changed = progress.request(f"{slug}-application-update", session, "PATCH", app_url, json={
            "name": title, "meta_description": description, "meta_icon": filename,
            "meta_launch_url": launch_url,
        }, timeout=20)
        updated = changed.json()
        icon_url = updated["meta_icon_url"]
        if not icon_url or updated["meta_launch_url"] != launch_url:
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
        print(f"Configured whaledeck-{slug}: {origin}, uploaded icon verified, full logout enabled.")


if __name__ == "__main__":
    progress = SyncProgress(retry_install_read=os.environ.get("WHALEDECK_AUTHENTIK_INSTALL_GATEWAY") == "1")
    try:
        main(progress)
    except Exception as error:
        # Requests exceptions can include remote response content; keep errors
        # intentionally bounded and free of credentials.
        raise SystemExit(progress.failure(error)) from None
