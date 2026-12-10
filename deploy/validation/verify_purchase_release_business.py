#!/usr/bin/env python3
"""Exercise the actual bundled purchase app using a new private data directory."""
import argparse
from contextlib import closing
import hashlib
import http.client
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import runpy
import secrets
import shutil
import socket
import sqlite3
import subprocess
import tarfile
import zipfile
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
CONTRACT = runpy.run_path(str(ROOT / "deploy/install/verify-release.py"))


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def database_digest(path):
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as db:
        if db.execute("PRAGMA integrity_check").fetchall() != [("ok",)]:
            raise RuntimeError("The private source database is not intact")
        return hashlib.sha256("\n".join(db.iterdump()).encode()).hexdigest()


def xlsx_values(raw):
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        if archive.testzip() is not None or "xl/workbook.xml" not in archive.namelist():
            raise RuntimeError("The real app did not return a valid workbook")
        return [element.text for name in archive.namelist()
                if name.startswith("xl/") and name.endswith(".xml")
                for element in ET.fromstring(archive.read(name)).iter()
                if element.tag.endswith("}t") and element.text is not None]


def verify(archive, checksum, output):
    if os.getuid() == 0 or os.getgid() == 0:
        raise ValueError("Run as an unprivileged installation owner")
    if not re.fullmatch(r"[a-f0-9]{64}", checksum) or archive.is_symlink():
        raise ValueError("Use a regular release archive and its complete checksum")
    if shutil.disk_usage(output.parent).free < 6 * 1024**3:
        raise ValueError("Insufficient private QA staging capacity")
    output.mkdir(mode=0o700)
    proof = {"passed": False, "releaseSha256": checksum, "productionDataRead": False,
             "workstationDeployment": False, "whaleDeckUiAcceptance": False,
             "sourceSha256": digest(Path(__file__))}
    nonce = secrets.token_hex(8)
    project = "whaledeck-qa-purchase-release-" + nonce
    created = False
    seed_container = None
    install = output / "installation"

    def docker(*args, timeout=90):
        result = subprocess.run(["docker", *args], capture_output=True, text=True, timeout=timeout)
        if result.returncode:
            (output / "docker-failure.stderr").write_text(result.stderr[:32768])
            result.check_returncode()
        return result.stdout.strip()

    def compose(*args, timeout=100):
        return docker("compose", "--project-name", project, "--project-directory", str(install), *args, timeout=timeout)

    try:
        before = archive.stat()
        manifest = CONTRACT["verify"](archive, checksum)
        proof["source"] = manifest["source"]
        if not CONTRACT["PURCHASE_FILES"] <= manifest["files"].keys():
            raise ValueError("The verified release does not include the complete purchase payload")
        payload = output / "payload"
        payload.mkdir(mode=0o700)
        # Copy only the seven fixed regular payload files after whole-release
        # verification. Never use archive-controlled extraction paths or links.
        with tarfile.open(archive) as release:
            for name in sorted(CONTRACT["PURCHASE_FILES"]):
                member = release.getmember(name)
                if not member.isfile() or member.size != manifest["files"][name]["bytes"]:
                    raise ValueError("The release payload changed after verification")
                target = payload / name
                target.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
                with release.extractfile(member) as source, target.open("xb") as destination:
                    shutil.copyfileobj(source, destination)
                target.chmod(0o600)
                if digest(target) != manifest["files"][name]["sha256"]:
                    raise ValueError("The copied release payload checksum differs")
        after = archive.stat()
        if (before.st_dev, before.st_ino, before.st_size, before.st_mtime_ns, before.st_ctime_ns) != (
                after.st_dev, after.st_ino, after.st_size, after.st_mtime_ns, after.st_ctime_ns):
            raise ValueError("The release archive changed while staging")
        recipe = payload / "applications/purchase-list-generator"
        metadata = json.loads((recipe / "metadata.json").read_text())
        image = metadata["imageId"]
        proof["imageId"] = image
        docker("image", "load", "--input", str(payload / "images/purchase-list-generator.tar"), timeout=300)
        if docker("image", "inspect", "--platform", "linux/amd64", "--format", "{{.Id}} {{.Os}}/{{.Architecture}}", image) != image + " linux/amd64":
            raise RuntimeError("The actual loaded purchase image differs from the release")
        if docker("ps", "--all", "--filter", "label=com.docker.compose.project=" + project, "--quiet"):
            raise RuntimeError("The private QA project already exists")
        if docker("network", "ls", "--filter", "label=com.docker.compose.project=" + project, "--quiet"):
            raise RuntimeError("The private QA network already exists")
        source = output / "source"
        source.mkdir(mode=0o700)
        seed = r'''
import app,pathlib
from openpyxl import Workbook
app.setup()
root=pathlib.Path('/qa/source/outputs')
for name in ['note-cleanup/备注精简对照.xlsx','bom-reclassified/常用元器件清单-按功能重新分类.xlsx']:
 p=root/name;p.parent.mkdir(parents=True,exist_ok=True)
 book=Workbook();book.active['A1']='private-release-business-QA';book.save(p);book.close()
'''
        seed_container = docker("create", "--pull", "never", "--network", "none", "--read-only", "--cap-drop", "ALL",
               "--security-opt", "no-new-privileges:true", "--memory", "192m", "--pids-limit", "32",
               "--tmpfs", "/tmp:size=16m,mode=1777,nosuid,nodev", "--label", "whaledeck.qa.purchase-seed=" + nonce,
               "--user", f"{os.getuid()}:{os.getgid()}", "--env", "PURCHASE_DB=/qa/source/data/purchase.sqlite3",
               "--env", "PURCHASE_REPORTS=/qa/source/outputs", "--mount", f"type=bind,src={source},dst=/qa/source",
               "--entrypoint", "python", image, "-c", seed)
        if not re.fullmatch(r"[a-f0-9]{64}", seed_container):
            raise RuntimeError("Docker did not return the private seed container identity")
        docker("start", "--attach", seed_container)
        source_database = source / "data/purchase.sqlite3"
        logical_before = database_digest(source_database)
        volatile = {"data/purchase.sqlite3-wal", "data/purchase.sqlite3-shm"}

        def input_digests():
            return {str(path.relative_to(source)): digest(path) for path in source.rglob("*")
                    if path.is_file() and str(path.relative_to(source)) not in volatile}

        inputs = input_digests()
        proof["inputSha256"] = inputs
        proof["sourceDatabaseLogicalSha256"] = logical_before
        spec = importlib.util.spec_from_file_location("private_release_prepare", recipe / "prepare.py")
        prepare = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(prepare)
        with socket.socket() as available:
            available.bind(("127.0.0.1", 0))
            port = available.getsockname()[1]
        prepare.prepare(source, install, image, port)
        origin = f"http://127.0.0.1:{port}"

        def request(path, payload=None, headers=None):
            data = json.dumps(payload).encode() if payload is not None else None
            selected = {"Content-Type": "application/json", "Origin": origin} if payload is not None else {}
            selected.update(headers or {})
            with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=15)) as connection:
                connection.request("POST" if payload is not None else "GET", path, body=data, headers=selected)
                response = connection.getresponse()
                body = response.read()
                return response.status, body

        def read_json(path, payload=None, expected=200, headers=None):
            status, body = request(path, payload, headers)
            if status != expected:
                raise RuntimeError(f"Purchase QA expected HTTP {expected}, received {status}")
            return json.loads(body)

        created = True
        compose("up", "--detach", "--wait", "--wait-timeout", "75")
        container = compose("ps", "--quiet", "purchase-list-generator")
        actual = json.loads(docker("inspect", container))[0]
        if (actual["Image"] != image or actual["Config"]["User"] != f"{os.getuid()}:{os.getgid()}"
                or not actual["HostConfig"]["ReadonlyRootfs"] or actual["HostConfig"]["CapDrop"] != ["ALL"]
                or "no-new-privileges:true" not in actual["HostConfig"]["SecurityOpt"]):
            raise RuntimeError("The running purchase container differs from the recipe contract")
        ports = [item for entries in actual["NetworkSettings"]["Ports"].values() if entries for item in entries]
        if ports != [{"HostIp": "127.0.0.1", "HostPort": str(port)}]:
            raise RuntimeError("The private purchase app is not restricted to the chosen loopback port")
        if read_json("/healthz") != {"status": "ok"}:
            raise RuntimeError("The actual app failed its database health check")
        for path in ["/", "/database-schema", "/api/materials", "/api/bom-sheets"]:
            if request(path)[0] != 200:
                raise RuntimeError("A packaged purchase read endpoint failed")
        read_json("/healthz", expected=403, headers={"Host": "outside.invalid"})
        overview = read_json("/api/overview")
        version = next(item["versionId"] for item in overview["templates"] if item["count"] > 0)
        title = "隔离发布清单-" + nonce
        submission = {"versionId": version, "meta": {"title": title},
                      "selections": {"0": {"qty": 3}}, "special": []}
        read_json("/api/lists", submission, expected=403, headers={"Origin": "http://outside.invalid"})
        if read_json("/api/overview")["history"] != overview["history"]:
            raise RuntimeError("A rejected cross-origin write changed purchase history")
        saved = read_json("/api/lists", submission, expected=201)
        path = f"/api/lists/{saved['id']}"
        initial = read_json(path)
        if initial["meta"]["title"] != title or initial["items"][0]["qty"] != 3:
            raise RuntimeError("The actual purchase app did not persist the submitted list")
        status, workbook = request(path + "/xlsx")
        if status != 200 or title not in xlsx_values(workbook):
            raise RuntimeError("The actual purchase workbook differs from the saved list")
        for path in ["/downloads/note-cleanup-audit.xlsx", "/downloads/reclassified-bom.xlsx"]:
            status, workbook = request(path)
            if status != 200 or "private-release-business-QA" not in xlsx_values(workbook):
                raise RuntimeError("A prepared workbook did not survive actual serving")
        compose("up", "--detach", "--force-recreate", "--wait", "--wait-timeout", "75")
        replacement = compose("ps", "--quiet", "purchase-list-generator")
        if replacement == container:
            raise RuntimeError("The purchase persistence check did not actually replace the container")
        persisted = read_json(f"/api/lists/{saved['id']}")
        if persisted != initial:
            raise RuntimeError("The saved purchase list changed across container recreation")
        status, workbook = request(f"/api/lists/{saved['id']}/xlsx")
        if status != 200 or title not in xlsx_values(workbook):
            raise RuntimeError("Purchase XLSX export failed after actual recreation")
        compose("stop")
        with closing(sqlite3.connect((install / "data/purchase.sqlite3").as_uri() + "?mode=ro", uri=True)) as db:
            if db.execute("PRAGMA integrity_check").fetchall() != [("ok",)] or db.execute("PRAGMA foreign_key_check").fetchall():
                raise RuntimeError("The actual purchase SQLite database failed integrity checks")
            if db.execute("SELECT title FROM lists WHERE id=?", (saved["id"],)).fetchone() != (title,):
                raise RuntimeError("The stopped app did not retain the list in the data directory")
        if inputs != input_digests() or database_digest(source_database) != logical_before:
            raise RuntimeError("The original private source snapshot changed")
        wal = source / "data/purchase.sqlite3-wal"
        if wal.exists() and wal.stat().st_size != 0:
            raise RuntimeError("The private source WAL acquired writes during read-only preparation")
        proof.update(featureAssertionsPassed=True, source=manifest["source"], imageId=image,
                     sourceSnapshotSha256=metadata["sourceSnapshotSha256"], bundledFiles=7,
                     databaseCreatedFromBundledRuntime=True, businessInputsSynthetic=True,
                     originalSnapshotUnchanged=True, containerRecreated=True, listAndRevisionPreserved=True,
                     sourceSQLiteReadCoordinationSidecarsAllowed=True, sourceWalContainsNoWrites=True,
                     xlsxBeforeAndAfterRecreation=True, twoPreparedWorkbooksServed=True,
                     sqliteIntegrityAndForeignKeysPassed=True, hostAndOriginRejectionsPassed=True,
                     recipeIsolationVerified=True, qaProject=project)
    finally:
        try:
            if seed_container:
                docker("rm", "--force", seed_container)
            if created:
                compose("down", "--remove-orphans")
            if docker("ps", "--all", "--filter", "label=com.docker.compose.project=" + project, "--quiet"):
                raise RuntimeError("A private QA container remains after cleanup")
            if docker("network", "ls", "--filter", "label=com.docker.compose.project=" + project, "--quiet"):
                raise RuntimeError("A private QA network remains after cleanup")
            proof["privateContainersAndNetworksRemoved"] = True
        finally:
            proof["passed"] = proof.get("featureAssertionsPassed", False) and proof.get("privateContainersAndNetworksRemoved", False)
            (output / "receipt.json").write_text(json.dumps(proof, indent=2) + "\n")
    return proof


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--release", type=Path, required=True)
    parser.add_argument("--sha256", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    proof = verify(args.release.absolute(), args.sha256, args.output.absolute())
    print(json.dumps({"passed": proof["passed"], "receipt": str(args.output / "receipt.json"),
                      "workstationDeployment": False, "whaleDeckUiAcceptance": False}))


if __name__ == "__main__":
    main()
