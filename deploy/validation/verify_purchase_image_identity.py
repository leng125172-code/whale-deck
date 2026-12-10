#!/usr/bin/env python3
"""Verify local image pinning with disposable Docker images, never live app data."""
import argparse
from contextlib import closing
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import secrets
import sqlite3
import subprocess


ROOT = Path(__file__).resolve().parents[2]


def verify(base_image, output):
    if os.getuid() == 0 or os.getgid() == 0:
        raise ValueError("Run as the unprivileged installation owner")
    if not re.fullmatch(r"sha256:[a-f0-9]{64}", base_image):
        raise ValueError("Supply the complete already-available purchase image ID")
    output.mkdir(mode=0o700)
    spec = importlib.util.spec_from_file_location(
        "purchase_install_prepare", ROOT / "deploy/applications/purchase-list-generator/prepare.py"
    )
    prepare = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(prepare)
    images, containers = [], []
    alias = None
    proof = {"baseImage": base_image, "passed": False, "featureAssertionsPassed": False, "businessAcceptance": False,
             "workstationDeployment": False, "productionDataRead": False,
             "sourceSha256": {str(path.relative_to(ROOT)): hashlib.sha256(path.read_bytes()).hexdigest()
                              for path in [ROOT / "deploy/applications/purchase-list-generator/prepare.py", Path(__file__)]}}

    def docker(*args):
        return subprocess.run(["docker", *args], check=True, capture_output=True,
                              text=True, timeout=60).stdout.strip()

    def cleanup():
        for container in reversed(containers):
            docker("rm", "-f", container)
        if alias is not None:
            # Only remove the private alias if it still identifies our own image.
            if docker("image", "inspect", "--format", "{{.Id}}", alias) not in images:
                raise RuntimeError("The QA image alias changed outside this verifier")
            docker("image", "rm", alias)
        # Removing the last tag can already remove its otherwise-unused image.
        # Query the daemon rather than treating a second deletion as a failure.
        remaining = set(docker("image", "ls", "--all", "--quiet", "--no-trunc").splitlines())
        for image in reversed(dict.fromkeys(images)):
            if image in remaining:
                docker("image", "rm", image)
        remaining = set(docker("image", "ls", "--all", "--quiet", "--no-trunc").splitlines())
        if remaining.intersection(images):
            raise RuntimeError("A private QA image remains after cleanup")

    try:
        if docker("image", "inspect", "--format", "{{.Id}}", base_image) != base_image:
            raise ValueError("The supplied local base image was not found")
        nonce = secrets.token_hex(12)
        proof["qaIdentity"] = nonce
        seed = docker("create", "--network", "none", "--read-only", "--cap-drop", "ALL",
                      "--security-opt", "no-new-privileges:true", "--user", f"{os.getuid()}:{os.getgid()}",
                      "--label", "whaledeck.qa.purchase-image=" + nonce,
                      "--entrypoint", "python", base_image, "-c", "print('purchase image identity QA')")
        containers.append(seed)
        for variant in ["a", "b"]:
            image = docker("commit", "--change", f"LABEL whaledeck.qa.purchase-image={nonce}-{variant}", seed)
            if not re.fullmatch(r"sha256:[a-f0-9]{64}", image) or image == base_image:
                raise RuntimeError("Docker did not return a private complete image identity")
            images.append(image)
        if images[0] == images[1]:
            raise RuntimeError("The private images must be distinct")
        proposed_alias = "purchase-list-generator:local-" + images[0][7:19]
        existing = subprocess.run(["docker", "image", "inspect", proposed_alias],
                                  capture_output=True, timeout=15, check=False)
        if existing.returncode == 0:
            raise RuntimeError("The private test image alias already exists")
        docker("image", "tag", images[0], proposed_alias)
        alias = proposed_alias
        source = output / "synthetic-source"
        (source / "data").mkdir(parents=True)
        database = source / "data/purchase.sqlite3"
        with closing(sqlite3.connect(database)) as db:
            db.execute("CREATE TABLE qa_identity (id INTEGER PRIMARY KEY, value TEXT NOT NULL)")
            db.execute("INSERT INTO qa_identity VALUES (1, 'source preserved')")
            db.commit()
        # Copy-only markers: no procurement workbook or production database is read.
        for name in prepare.REPORTS:
            path = source / "outputs" / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"image-identity-copy-marker")
        inputs = {str(path.relative_to(source)): hashlib.sha256(path.read_bytes()).hexdigest()
                  for path in source.rglob("*") if path.is_file()}
        installation = output / "installation"
        prepare.prepare(source, installation, alias, 18767)
        manifest = json.loads((installation / "manifest.json").read_text())
        if manifest["image"] != images[0] or manifest["sourceImageReference"] != alias:
            raise RuntimeError("The prepared manifest retained a mutable image reference")
        docker("image", "tag", images[1], alias)
        if docker("image", "inspect", "--format", "{{.Id}}", alias) != images[1]:
            raise RuntimeError("The private alias did not change to the second image")
        model = json.loads(docker("compose", "--project-directory", str(installation), "config", "--format", "json"))
        selected = model["services"]["purchase-list-generator"]["image"]
        if selected != images[0]:
            raise RuntimeError("Compose did not preserve the prepared complete image ID")
        pinned = docker("create", "--network", "none", "--read-only", "--cap-drop", "ALL",
                        "--security-opt", "no-new-privileges:true", "--memory", "64m", "--pids-limit", "16",
                        "--user", f"{os.getuid()}:{os.getgid()}", "--entrypoint", "python", selected,
                        "-c", "print('purchase image identity QA')")
        containers.append(pinned)
        result = docker("start", "-a", pinned)
        actual = json.loads(docker("inspect", "--format", '{"image":{{json .Image}},"exitCode":{{.State.ExitCode}}}', pinned))
        if actual != {"image": images[0], "exitCode": 0} or result != "purchase image identity QA":
            raise RuntimeError("The actual container did not run the originally prepared image")
        rejected = output / "rejected-installation"
        try:
            prepare.prepare(source, rejected, alias, 18768)
        except ValueError:
            pass
        else:
            raise RuntimeError("Preparation accepted the retargeted build-specific alias")
        if rejected.exists():
            raise RuntimeError("Rejected preparation created a destination")
        if inputs != {str(path.relative_to(source)): hashlib.sha256(path.read_bytes()).hexdigest()
                      for path in source.rglob("*") if path.is_file()}:
            raise RuntimeError("Preparation changed a source input")
        if docker("image", "inspect", "--format", "{{.Id}}", base_image) != base_image:
            raise RuntimeError("The existing base image changed")
        proof.update(featureAssertionsPassed=True, privateImageIds=images.copy(), preparedImage=selected,
                     currentAliasImage=images[1], actualContainer=actual,
                     composeResolvedFullIdentity=True, retargetedAliasRejected=True,
                     rejectedDestinationAbsent=True, sourceInputsUnchanged=True,
                     baseImageUnchanged=True)
    finally:
        try:
            cleanup()
            proof["privateContainersAndImagesRemoved"] = True
        finally:
            proof["passed"] = proof["featureAssertionsPassed"] and proof.get("privateContainersAndImagesRemoved", False)
            (output / "receipt.json").write_text(json.dumps(proof, indent=2) + "\n")
    return proof


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base-image", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    result = verify(args.base_image, args.output)
    print(json.dumps({"passed": result["passed"], "receipt": str(args.output / "receipt.json"),
                      "businessAcceptance": False, "productionDataRead": False}))


if __name__ == "__main__":
    main()
