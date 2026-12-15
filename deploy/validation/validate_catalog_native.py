"""Run the catalog worker against a disposable PostgreSQL instance and the public ranking."""
import argparse
import os
from pathlib import Path
import secrets
import subprocess
import tempfile
import time

IMAGE = "postgres:18.6-trixie@sha256:74935e72241653ca55e0414067e6d8763aceb8a810eb51b452253ec3dcfc4336"
PROBE = Path(__file__).resolve().parent / "CatalogSnapshotProbe"


def check(socket: Path, test_nginx: bool) -> None:
    password = secrets.token_hex(32)
    with (socket / "password").open("x", encoding="ascii") as stream:
        os.fchmod(stream.fileno(), 0o600)
        stream.write(password + "\n")
    user = os.getuid()
    group = os.getgid()
    name = "wd-catalog-qa-" + secrets.token_hex(10)
    container = subprocess.check_output([
        "docker", "create", "--name", name, "--pull=never", "--network", "none",
        "--user", f"{user}:{group}", "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
        "--memory", "768m", "--cpus", "1", "--pids-limit", "128",
        "--tmpfs", f"/var/lib/postgresql:rw,nosuid,nodev,uid={user},gid={group},mode=700",
        "--mount", f"type=bind,src={socket},dst=/var/run/postgresql",
        "-e", "POSTGRES_PASSWORD_FILE=/var/run/postgresql/password",
        "-e", "POSTGRES_DB=wd_catalog_qa", "-e", "POSTGRES_INITDB_ARGS=--auth-local=scram-sha-256",
        IMAGE, "postgres", "-c", "listen_addresses=",
    ], text=True).strip()
    try:
        subprocess.run(["docker", "start", container], stdout=subprocess.DEVNULL, check=True)
        for _ in range(90):
            time.sleep(0.5)
            if (socket / ".s.PGSQL.5432").is_socket() and subprocess.check_output(
                ["docker", "exec", container, "cat", "/proc/1/comm"], text=True
            ).strip() == "postgres":
                break
        else:
            raise RuntimeError("Temporary database did not start.")
        socket.chmod(0o700)
        subprocess.run([
            "dotnet", str(PROBE / "bin/Release/net10.0/CatalogSnapshotProbe.dll"), "--live",
            *(["--test-nginx"] if test_nginx else []),
        ], input=f"{socket}\n{password}\n", text=True, timeout=240, check=True)
    finally:
        subprocess.run(["docker", "rm", "-f", container], check=True, stdout=subprocess.DEVNULL)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--live", action="store_true", required=True, help="Fetch the public Xuanyuan ranking")
    parser.add_argument("--test-nginx", action="store_true", help="Check public tags and deploy the pinned local nginx:alpine on loopback")
    args = parser.parse_args()
    if os.getuid() == 0:
        parser.error("Use an ordinary Linux user with local Docker access.")
    subprocess.run(["dotnet", "build", str(PROBE), "-c", "Release"], check=True)
    with tempfile.TemporaryDirectory(prefix="wd-catalog-", dir="/var/tmp") as folder:
        check(Path(folder), args.test_nginx)
    print("Temporary database removed.")
