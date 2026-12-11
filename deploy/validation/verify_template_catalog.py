"""Verify all pinned preset bytes and inventory, optionally against the full upstream tree."""
import argparse
import hashlib
import json
from pathlib import Path
import uuid


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--upstream-tree", type=Path)
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[2]
    manifest = json.loads((root / "src/WhaleDeck.Infrastructure/Vendor/SillyTavern/template-catalog.json").read_text())
    inventory = json.loads((root / "tests/WhaleDeck.IntegrationTests/Fixtures/TavernTemplateCatalog.inventory.json").read_text())
    assert manifest["revision"] == inventory["revision"] == "7e8663cd9c184a550b37238218bdd32c6efc68e9"
    files = {row["path"]: row for row in inventory["files"]}
    assert len(files) == len(inventory["files"]) == len(manifest["entries"]) == 85
    assert sum(row["kind"] == "context" for row in manifest["entries"]) == 34
    assert sum(row["kind"] == "instruct" for row in manifest["entries"]) == 38
    assert sum(row["kind"] == "sysprompt" for row in manifest["entries"]) == 13
    seen, ids = set(), set()
    for row in manifest["entries"]:
        path, kind = row["path"], row["kind"]
        assert kind in ("context", "instruct", "sysprompt")
        assert path == "default/content/presets/" + kind + "/" + row["name"] + ".json"
        assert path not in seen and row["id"] not in ids
        seen.add(path)
        ids.add(row["id"])
        raw = row["source"].encode("utf-8")
        expected = files[path]
        assert len(raw) == expected["bytes"]
        assert hashlib.sha256(raw).hexdigest() == row["sha256"] == expected["sha256"]
        # Git object identity only; never used for credentials or trust decisions.
        assert hashlib.sha1(b"blob " + str(len(raw)).encode("ascii") + b"\0" + raw, usedforsecurity=False).hexdigest() == row["gitBlob"] == expected["gitBlob"]
        assert str(uuid.UUID(hashlib.sha256(("SillyTavern/" + path).encode()).hexdigest()[:32])) == row["id"]
        assert json.loads(raw)["name"] == row["name"]
    assert seen == files.keys()
    if args.upstream_tree:
        tree = json.loads(args.upstream_tree.read_text())
        assert not tree.get("truncated")
        upstream = {row["path"]: row for row in tree["tree"] if row["type"] == "blob" and row["path"].startswith((
            "default/content/presets/context/", "default/content/presets/instruct/", "default/content/presets/sysprompt/"))}
        assert upstream.keys() == files.keys()
        for path, row in files.items():
            assert upstream[path]["sha"] == row["gitBlob"] and upstream[path]["size"] == row["bytes"]
    print(json.dumps({"revision": manifest["revision"], "context": 34, "instruct": 38, "sysprompt": 13,
                      "bytes": sum(row["bytes"] for row in files.values()), "fullTreeChecked": bool(args.upstream_tree)}))


if __name__ == "__main__":
    main()
