#!/usr/bin/env python3
"""Check environment input between the API and Worker with a disposable local Valkey."""
import os
from pathlib import Path
import secrets
import subprocess
import tempfile
import time
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "tests/WhaleDeck.IntegrationTests"
IMAGE = "valkey/valkey:9.1.2-alpine3.24@sha256:48332870af354a799964c0012ae1194a0bf2bf894eb508f945810596dc2d8d11"


def verify() -> None:
    if os.getuid() == 0:
        raise RuntimeError("Run as a regular Linux user with local Docker access.")
    subprocess.run(["dotnet", "build", str(PROJECT), "-c", "Release"], cwd=ROOT, check=True)
    suffix = secrets.token_hex(8)
    folder = Path("/tmp") / ("wd-env-" + suffix)
    folder.mkdir(mode=0o700)
    socket = folder / "s.sock"
    cid = None
    try:
        cid = subprocess.check_output([
            "docker", "create", "--name", "wd-env-" + suffix, "--pull=never", "--network", "none",
            "--read-only", "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
            "--user", f"{os.getuid()}:{os.getgid()}", "--memory", "160m", "--pids-limit", "64",
            "--mount", f"type=bind,src={folder},dst=/fixture", "--workdir", "/fixture",
            "--entrypoint", "/usr/local/bin/valkey-server", IMAGE, "--port", "0",
            "--unixsocket", "/fixture/s.sock", "--unixsocketperm", "600", "--save", "",
            "--appendonly", "no", "--dir", "/fixture", "--maxmemory", "32mb",
            "--maxmemory-policy", "noeviction", "--loglevel", "warning",
        ], text=True).strip()
        subprocess.run(["docker", "start", cid], check=True, stdout=subprocess.DEVNULL)
        for _ in range(100):
            if socket.is_socket() and socket.stat().st_mode & 0o777 == 0o600:
                break
            time.sleep(0.2)
        else:
            raise RuntimeError("No private Valkey socket.")
        with tempfile.TemporaryDirectory(prefix="wd-env-results-") as out:
            subprocess.run([
                "dotnet", "test", str(PROJECT), "-c", "Release", "--no-build",
                "--filter", "FullyQualifiedName~EnvironmentTicketTests",
                "--results-directory", out, "--logger", "trx;LogFileName=environment.trx",
            ], cwd=ROOT, check=True, timeout=180,
                env={**os.environ, "WHALEDECK_QA_ENVIRONMENT_SOCKET": str(socket)})
            rows = ElementTree.parse(Path(out) / "environment.trx").findall(".//{*}UnitTestResult")
            if not any("RealValkeyPreservesTypedInput" in r.attrib["testName"] for r in rows) or any(
                r.attrib["outcome"] != "Passed" for r in rows
            ):
                raise RuntimeError("Expected every fixture case to run and pass.")
    finally:
        if cid:
            subprocess.run(["docker", "rm", "-f", "-v", cid], check=True, stdout=subprocess.DEVNULL)
        socket.unlink(missing_ok=True)
        folder.rmdir()
    print("API staging and Worker input handoff over two Valkey connections PASS")


if __name__ == "__main__":
    verify()
