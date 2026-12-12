#!/usr/bin/env python3
"""Prepare an optional, verified purchase application payload for a core release."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import tarfile


ROOT = Path(__file__).resolve().parents[3]
CONTRACT = runpy.run_path(str(ROOT / "deploy/install/verify-release.py"))
MAX_SOURCE_BYTES = 32 * 1024 * 1024
DEPENDENCIES = {"openpyxl", "Pillow", "defusedxml", "et-xmlfile"}


def canonical(value):
    return json.dumps(value, ensure_ascii=True, separators=(",", ":"), sort_keys=True).encode("utf-8")


def read_sources(source):
    names = set(CONTRACT["PURCHASE_SOURCE_ROOTS"])
    for directory in ("assets", "web", "outputs/database-schema"):
        selected = source / directory
        if selected.is_symlink() or not selected.is_dir():
            raise ValueError("Purchase runtime source directories must be real directories")
        for parent, directories, files in os.walk(selected):
            if any((Path(parent) / name).is_symlink() for name in directories):
                raise ValueError("Linked purchase runtime directory")
            names.update((Path(parent) / name).relative_to(source).as_posix() for name in files)
    if len(names) > 512 or any(not CONTRACT["purchase_source_name"](name) for name in names):
        raise ValueError("Unexpected purchase runtime source path")
    root = os.open(source, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        result = {}
        total = 0
        for name in sorted(names):
            with CONTRACT["payload_file"](root, name) as stream:
                version = CONTRACT["file_version"](stream)
                if version[2] > 16 * 1024 * 1024:
                    raise ValueError("A purchase runtime source file exceeds its size limit")
                total += version[2]
                if total > MAX_SOURCE_BYTES:
                    raise ValueError("Purchase runtime source exceeds its size limit")
                data = stream.read()
                if CONTRACT["file_version"](stream) != version:
                    raise ValueError("Purchase runtime source changed while reading")
                result[name] = data
        return result
    finally:
        os.close(root)


def source_archive(files):
    output = io.BytesIO()
    with tarfile.open(fileobj=output, mode="w", format=tarfile.USTAR_FORMAT) as archive:
        for name, value in files.items():
            entry = tarfile.TarInfo(name)
            entry.size = len(value)
            entry.mode = 0o644
            archive.addfile(entry, io.BytesIO(value))
    return output.getvalue()


def dependencies(lock):
    result = {}
    for line in lock.decode("utf-8").splitlines():
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        match = re.fullmatch(r"([A-Za-z0-9_-]+)==([0-9]+(?:\.[0-9]+){1,3}) --hash=sha256:[a-f0-9]{64}", line)
        if not match or match[1] in result:
            raise ValueError("Purchase Python dependencies must use the fixed hashed lock format")
        result[match[1]] = match[2]
    if set(result) != DEPENDENCIES:
        raise ValueError("Unexpected purchase Python dependency set")
    return result


def inspect_runtime(image, expected):
    def docker(*args, timeout=60):
        return subprocess.run(["docker", *args], check=True, capture_output=True, timeout=timeout).stdout

    if not re.fullmatch(r"sha256:[a-f0-9]{64}", image):
        raise ValueError("Use a complete already-built local image ID")
    info = json.loads(docker("image", "inspect", "--platform", "linux/amd64", image))[0]
    config = info["Config"]
    if (not re.fullmatch(r"sha256:[a-f0-9]{64}", info["Id"]) or info["Os"] != "linux" or info["Architecture"] != "amd64"
            or config["WorkingDir"] != "/app" or config["User"] != "1000:1000"
            or config["Entrypoint"] != ["python", "app.py", "--bind", "0.0.0.0"]
            or config["Cmd"] != ["--port", "18766"]):
        raise ValueError("The purchase image configuration does not match its deployment contract")
    # Fixed metadata-only code, read-only root, no network/host mounts, no application startup.
    code = r'''
import hashlib,importlib.metadata,json,os,pathlib,stat,sys
if (os.getuid(),os.getgid())!=(1000,1000):raise ValueError('Wrong default runtime identity')
for name in ['/var/lib/purchase-list-generator','/var/lib/purchase-list-generator/reports']:
 p=pathlib.Path(name);info=p.lstat()
 if (not stat.S_ISDIR(info.st_mode) or info.st_uid!=1000 or info.st_gid!=1000
     or stat.S_IMODE(info.st_mode)!=0o750):
  raise ValueError('Default purchase data directory is unavailable or unsafe')
root=pathlib.Path('/app');names=set(['requirements.container.txt','app.py','workbook.py','bom_sheets.py'])
for directory in ['assets','web','outputs/database-schema']:
 p=root/directory
 if not p.is_dir() or p.is_symlink():raise ValueError('Runtime directory is unavailable')
 for item in p.rglob('*'):
  if item.is_symlink():raise ValueError('Linked runtime source')
  if item.is_file():names.add(item.relative_to(root).as_posix())
files={}
for name in sorted(names):
 p=root/name
 if p.is_symlink():raise ValueError('Linked runtime file')
 data=p.read_bytes();files[name]={'bytes':len(data),'sha256':hashlib.sha256(data).hexdigest()}
notices=[];versions={}
for name in ['openpyxl','Pillow','defusedxml','et-xmlfile']:
 dist=importlib.metadata.distribution(name);versions[name]=dist.version;found=[]
 for entry in dist.files or []:
  if '.dist-info/' not in str(entry) or not any(term in str(entry).lower() for term in ['license','licence','copying','notice']):continue
  p=dist.locate_file(entry)
  if p.is_file() and p.stat().st_size<=1024*1024:found.append((str(entry),p.read_text(encoding='utf-8')))
 if not found:raise ValueError('Dependency license is missing')
 for path,text in found:notices.append({'package':name,'version':dist.version,'path':path,'text':text})
for name in ['web/vendor/vue-LICENSE','web/vendor/element-plus-LICENSE']:
 notices.append({'package':name,'version':'vendored-source-sha256','path':name,'text':(root/name).read_text()})
if sys.version_info[:2]!=(3,12):raise ValueError('Wrong Python runtime')
print(json.dumps({'files':files,'dependencies':versions,'notices':notices}))
'''
    # An index ID can change when save --platform omits other descriptors.
    # Freeze the selected native manifest ID before probing and exporting.
    native_image = info["Id"]
    result = json.loads(docker("run", "--rm", "--network", "none", "--read-only", "--cap-drop", "ALL",
                               "--security-opt", "no-new-privileges:true", "--memory", "128m", "--pids-limit", "32",
                               "--user", "1000:1000", "--entrypoint", "python", native_image, "-c", code))
    if result["files"] != {name: item for name, item in expected.items() if name != "Dockerfile"}:
        raise ValueError("Purchase image runtime files differ from the selected source snapshot")
    result["imageId"] = native_image
    return result


def prepare(source, image, output):
    source = source.resolve(strict=True)
    contents = read_sources(source)
    files = {name: {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()} for name, data in contents.items()}
    locked = dependencies(contents["requirements.container.txt"])
    runtime = inspect_runtime(image, files)
    image = runtime["imageId"]
    if runtime["dependencies"] != locked:
        raise ValueError("Purchase image dependencies differ from the selected hashed lock")
    output.mkdir(mode=0o700)
    try:
        selected = output / "applications/purchase-list-generator"
        selected.mkdir(parents=True, mode=0o700)
        (output / "images").mkdir(mode=0o700)
        recipe = ROOT / "deploy/applications/purchase-list-generator"
        for name in ("compose.yml", "prepare.py", "README.md"):
            path = recipe / name
            if path.is_symlink():
                raise ValueError("Linked purchase deployment recipe")
            (selected / name).write_bytes(path.read_bytes())
        (selected / "source.tar").write_bytes(source_archive(contents))
        notices = "Purchase application dependency notices\n\n"
        for item in runtime["notices"]:
            notices += "\n" + item["package"] + " " + item["version"] + "\n" + item["path"] + "\n\n" + item["text"] + "\n"
        (selected / "THIRD-PARTY-NOTICES.txt").write_text(notices, encoding="utf-8")
        metadata = {"schemaVersion": 1, "applicationId": "purchase-list-generator", "imageId": image,
                    "platform": "linux/amd64", "sourceFiles": files,
                    "sourceSnapshotSha256": hashlib.sha256(canonical(files)).hexdigest(),
                    "recipeSha256": {name: hashlib.sha256((selected / name).read_bytes()).hexdigest() for name in ("compose.yml", "prepare.py")},
                    "pythonDependencies": locked, "productionDatabaseBundled": False, "historicalReportsBundled": False}
        (selected / "metadata.json").write_bytes(canonical(metadata) + b"\n")
        if shutil.disk_usage(output).free < 5 * 1024**3:
            raise ValueError("Insufficient free space for the bounded purchase image export")
        subprocess.run(["docker", "image", "save", "--platform", "linux/amd64", "--output",
                        str(output / CONTRACT["PURCHASE_IMAGE"]), image], check=True, capture_output=True, timeout=300)
        for path in output.rglob("*"):
            if path.is_file():
                if not 0 < path.stat().st_size <= (4 * 1024**3 if path.name == "purchase-list-generator.tar" else 64 * 1024**2 if path.name == "source.tar" else 1024**2):
                    raise ValueError("Purchase release output exceeds its size limit")
                path.chmod(0o600)
        CONTRACT["check_purchase_metadata"]((selected / "metadata.json").read_bytes(),
            CONTRACT["check_purchase_source"]((selected / "source.tar").read_bytes()),
            {CONTRACT["PURCHASE_ROOT"] + name: {"sha256": hashlib.sha256((selected / name).read_bytes()).hexdigest()}
             for name in ("compose.yml", "prepare.py")})
        return metadata
    except BaseException:
        shutil.rmtree(output)
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--image", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    result = prepare(args.source, args.image, args.output)
    print(json.dumps({"applicationId": result["applicationId"], "imageId": result["imageId"],
                      "sourceSnapshotSha256": result["sourceSnapshotSha256"], "sourceFiles": len(result["sourceFiles"]),
                      "output": str(args.output), "installed": False}))


if __name__ == "__main__":
    main()
