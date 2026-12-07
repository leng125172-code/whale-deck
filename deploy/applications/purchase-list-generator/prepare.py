#!/usr/bin/env python3
"""Prepare a private installation from a read-only SQLite backup."""
import argparse
from contextlib import closing
import json
import os
from pathlib import Path
import re
import shutil
import sqlite3


REPORTS = (
    Path("note-cleanup/备注精简对照.xlsx"),
    Path("bom-reclassified/常用元器件清单-按功能重新分类.xlsx"),
)


def prepare(source, target, image, port):
    if not re.fullmatch(r"purchase-list-generator:local-[a-f0-9]{12}", image):
        raise ValueError("Use a local image tag pinned to the built image ID")
    if not 1024 <= port <= 65535 or os.getuid() == 0 or os.getgid() == 0:
        raise ValueError("Use an unprivileged data owner and an unprivileged TCP port")
    sources = [source / "data/purchase.sqlite3", *(source / "outputs" / name for name in REPORTS)]
    if any(not path.is_file() for path in sources):
        raise ValueError("The source database and both downloadable workbooks must exist")

    # Refuse an existing destination before writing any data or configuration.
    target.mkdir(mode=0o700)
    try:
        data = target / "data"
        data.mkdir(mode=0o700)
        database = data / "purchase.sqlite3"
        database.touch(mode=0o600, exist_ok=False)
        with closing(sqlite3.connect(sources[0].resolve().as_uri() + "?mode=ro", uri=True)) as current:
            with closing(sqlite3.connect(database)) as snapshot:
                current.backup(snapshot, pages=128)
                if (snapshot.execute("PRAGMA integrity_check").fetchall() != [("ok",)]
                        or snapshot.execute("PRAGMA foreign_key_check").fetchone() is not None):
                    raise ValueError("The SQLite snapshot failed its integrity checks")
        reports = data / "reports"
        reports.mkdir(mode=0o700)
        for name, original in zip(REPORTS, sources[1:]):
            copy = reports / name
            copy.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
            shutil.copyfile(original, copy)
            copy.chmod(0o600)
        shutil.copyfile(Path(__file__).with_name("compose.yml"), target / "compose.yml")
        (target / ".env").write_text(
            f"PURCHASE_IMAGE={image}\nPURCHASE_PORT={port}\nPURCHASE_UID={os.getuid()}\nPURCHASE_GID={os.getgid()}\n",
            encoding="utf-8",
        )
        (target / "manifest.json").write_text(json.dumps({
            "slug": "purchase-list-generator",
            "image": image,
            "autoUpdate": False,
            "versionPolicy": "pinned",
            "maintenanceWindow": "",
        }, indent=2) + "\n", encoding="utf-8")
        for name in ("compose.yml", ".env", "manifest.json"):
            (target / name).chmod(0o600)
    except BaseException:
        shutil.rmtree(target)
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("target", type=Path)
    parser.add_argument("--image", required=True)
    parser.add_argument("--port", type=int, default=18766)
    args = parser.parse_args()
    prepare(args.source, args.target, args.image, args.port)
    print(f"Prepared a private installation at {args.target}")


if __name__ == "__main__":
    main()
