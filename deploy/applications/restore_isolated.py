#!/usr/bin/env python3
"""Restore one trusted application backup copy into a new private inspection directory."""
import argparse
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import re
import resource
import shutil
import signal
import stat
import sys
import tarfile
import tempfile
import zlib

CONFIG = ('compose.yml', '.env', 'manifest.json')
MAX_BYTES = 100 * 1024**3
RESERVE = 1024**3


class Refused(ValueError):
    pass


def require(condition, code='RESTORE_INVALID_ARCHIVE'):
    if not condition:
        raise Refused(code)


def unique(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs), 'RESTORE_DUPLICATE_FIELD')
    return result


def private_input(path, maximum):
    info = path.lstat()
    require(stat.S_ISREG(info.st_mode) and info.st_uid == os.geteuid() and info.st_nlink == 1
            and not info.st_mode & 0o077 and 0 < info.st_size <= maximum, 'RESTORE_INPUT_NOT_PRIVATE')
    stream = os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), 'rb')
    if not os.path.samestat(info, os.fstat(stream.fileno())):
        stream.close()
        raise Refused('RESTORE_INPUT_CHANGED')
    return stream


def write_member(archive, member, path):
    with archive.extractfile(member) as source:
        copy_exact(source, member.size, path)


def copy_exact(source, size, path):
    digest = hashlib.sha256()
    written = 0
    with path.open('xb') as out:
        os.fchmod(out.fileno(), 0o600)
        while written < size:
            block = source.read(min(1024 * 1024, size - written))
            require(block, 'RESTORE_READBACK_MISMATCH')
            if written % (16 * 1024**2) == 0:
                require(shutil.disk_usage(path.parent).free >= RESERVE + 16 * 1024**2, 'RESTORE_SPACE_LOW')
            out.write(block)
            digest.update(block)
            written += len(block)
        out.flush()
        os.fsync(out.fileno())
    with path.open('rb') as check:
        require(written == size and hashlib.file_digest(check, 'sha256').digest() == digest.digest(),
                'RESTORE_READBACK_MISMATCH')


def inspect_or_unpack(stream, directory, metadata, block_size):
    volumes = metadata['namedVolumes']
    slug = metadata['slug']
    require(isinstance(volumes, list) and len(volumes) <= 1024 and len(set(volumes)) == len(volumes))
    for name in volumes:
        require(re.fullmatch(r'[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}', name) and
                (name.startswith('whaledeck-app-' + slug + '-') or re.fullmatch('[a-f0-9]{64}', name)))
    roots = {'volumes/' + name for name in volumes}
    if metadata['dataIncluded']:
        roots.add('data')
    config = {'configuration/' + name for name in CONFIG}
    if directory is not None:
        (directory / 'configuration').mkdir(mode=0o700)
        if volumes:
            (directory / 'volumes').mkdir(mode=0o700)
    # Account for the private output directory, configuration, receipt and optional volume parent.
    base_entries = 3 + int(bool(volumes))
    allocated = base_entries * block_size
    seen = {}
    manifest = None
    size = name_bytes = count = 0
    with gzip.GzipFile(fileobj=stream, mode='rb') as decoded, tarfile.open(fileobj=decoded, mode='r|') as archive:
        for member in archive:
            name = member.name
            parts = name.split('/')
            name_bytes += len(name.encode('utf-8'))
            size += member.size
            require(len(seen) < 200000 and name_bytes <= 64 * 1024**2 and 0 <= member.size and size <= MAX_BYTES)
            require(name not in seen and len(name) <= 4096 and len(parts) <= 128 and
                    not any(p in ('', '.', '..') for p in parts) and '\\' not in name)
            require(member.type in (tarfile.REGTYPE, tarfile.AREGTYPE, tarfile.DIRTYPE)
                    and member.sparse is None and not member.linkname, 'RESTORE_UNSUPPORTED_MEMBER')
            if name in config:
                require(member.isfile() and member.size <= 65536)
            else:
                root = '/'.join(parts[:2]) if parts[0] == 'volumes' else parts[0]
                require(root in roots and (member.isdir() if name == root else seen.get(name.rpartition('/')[0])))
            seen[name] = member.isdir()
            require(not member.isdir() or member.size == 0)
            allocated += max(1, (member.size + block_size - 1) // block_size) * block_size
            if member.isfile():
                count += 1
            if directory is None:
                if name == 'configuration/manifest.json':
                    with archive.extractfile(member) as data:
                        manifest = json.load(data, object_pairs_hook=unique)
                continue
            if len(seen) % 128 == 1:
                require(shutil.disk_usage(directory).free >= RESERVE + 16 * 1024**2, 'RESTORE_SPACE_LOW')
            path = directory / name
            if member.isdir():
                path.mkdir(mode=0o700)
            else:
                write_member(archive, member, path)
        # tarfile stops at the first zero block. Drain its own buffer, including
        # the second block and any record padding, to check the gzip trailer.
        tail = archive.fileobj.read(tarfile.RECORDSIZE + 1)
        require(512 <= len(tail) <= tarfile.RECORDSIZE and len(tail) % 512 == 0 and not tail.strip(b'\0'))
    require(config | roots <= seen.keys())
    if directory is not None:
        manifest = json.loads((directory / 'configuration/manifest.json').read_bytes(), object_pairs_hook=unique)
    require(isinstance(manifest, dict) and manifest.get('slug') == slug, 'RESTORE_WRONG_APPLICATION')
    return dict(files=count, bytes=size, namedVolumes=len(volumes), dataIncluded=metadata['dataIncluded'],
                estimatedDiskBytes=allocated, requiredEntries=len(seen) + base_entries)


def checked_folder(folder, slug, backup_id, checksum):
    require(os.geteuid() != 0, 'RESTORE_USE_UNPRIVILEGED_ACCOUNT')
    require(re.fullmatch('[a-z0-9][a-z0-9-]{0,62}', slug) and re.fullmatch('[a-f0-9]{32}', backup_id)
            and re.fullmatch('[a-f0-9]{64}', checksum), 'RESTORE_INVALID_IDENTITY')
    folder = folder.absolute()
    info = folder.lstat()
    require(folder.resolve(strict=True) == folder and stat.S_ISDIR(info.st_mode)
            and info.st_uid == os.geteuid() and stat.S_IMODE(info.st_mode) == 0o700, 'RESTORE_PRIVATE_FOLDER_REQUIRED')
    return folder


def bundle_size(source, name, maximum):
    # The exporter emits a normal header or a single PAX size record for large files.
    # Never let a bogus extension length make the parser consume the payload.
    start = source.tell()
    prefix = source.read(3 * tarfile.BLOCKSIZE)
    with tarfile.open(fileobj=io.BytesIO(prefix), mode='r:') as archive:
        item = archive.next()
        require(item is not None and 0 < item.size <= maximum, 'RESTORE_INVALID_BUNDLE')
        expected = tarfile.TarInfo(name)
        expected.mode, expected.size = 0o600, item.size
        header = expected.tobuf(format=tarfile.PAX_FORMAT)
        require(item.offset_data == len(header) and prefix.startswith(header), 'RESTORE_INVALID_BUNDLE')
        source.seek(start + len(header))
        return item.size


def bundle_members(source, backup_id, total):
    require(total % tarfile.RECORDSIZE == 0, 'RESTORE_INVALID_BUNDLE')
    members = []
    for suffix, maximum in (('.tar.gz', MAX_BYTES), ('.json', 65536)):
        name = backup_id + suffix
        size = bundle_size(source, name, maximum)
        require(size <= total - source.tell(), 'RESTORE_INVALID_BUNDLE')
        members.append((name, source.tell(), size))
        source.seek(size, os.SEEK_CUR)
        padding = -size % tarfile.BLOCKSIZE
        require(source.read(padding) == bytes(padding), 'RESTORE_INVALID_BUNDLE')
    tail = total - source.tell()
    require(1024 <= tail < 1024 + tarfile.RECORDSIZE and source.read(tail) == bytes(tail),
            'RESTORE_INVALID_BUNDLE')
    return members


class ArchiveReader(io.RawIOBase):
    """Read only the compressed member, never its TAR padding or the metadata after it."""
    def __init__(self, source, offset, size):
        self.source = source
        self.remaining = size
        source.seek(offset)

    def readable(self):
        return True

    def readinto(self, buffer):
        if not self.remaining or not buffer:
            return 0
        count = self.source.readinto(memoryview(buffer)[:self.remaining])
        require(count, 'RESTORE_INPUT_CHANGED')
        self.remaining -= count
        return count


def import_bundle(bundle, slug, backup_id, checksum, *, direct=False, plan_only=False):
    bundle = bundle.absolute()
    parent = checked_folder(bundle.parent, slug, backup_id, checksum)
    with private_input(bundle, MAX_BYTES + 128 * 1024) as source:
        before = os.fstat(source.fileno())
        members = bundle_members(source, backup_id, before.st_size)
        if direct:
            _, offset, size = members[0]
            _, meta_offset, meta_size = members[1]
            source.seek(meta_offset)
            metadata = json.loads(source.read(meta_size), object_pairs_hook=unique)
            return restore_archive(parent, slug, backup_id, checksum, metadata, source, bundle,
                                   before, offset, size, plan_only)
        require(shutil.disk_usage(parent).free >= before.st_size + RESERVE + 16 * 1024**2,
                'RESTORE_SPACE_LOW')
        directory = Path(tempfile.mkdtemp(prefix='copy-', dir=parent))
        try:
            for name, offset, size in members:
                source.seek(offset)
                copy_exact(source, size, directory / name)
            after = os.fstat(source.fileno())
            require(before.st_ctime_ns == after.st_ctime_ns and os.path.samestat(after, bundle.lstat()),
                    'RESTORE_INPUT_CHANGED')
            report = restore(directory, slug, backup_id, checksum, plan_only=True)
            return dict(report, copyDirectory=directory.name)
        except BaseException:
            shutil.rmtree(directory)
            raise


def restore(folder, slug, backup_id, checksum, *, plan_only=False):
    folder = checked_folder(folder, slug, backup_id, checksum)
    filename = backup_id + '.tar.gz'
    for entry in folder.iterdir():
        require(entry.name in (filename, backup_id + '.json'), 'RESTORE_DEDICATED_FOLDER_REQUIRED')
    with private_input(folder / (backup_id + '.json'), 65536) as meta:
        metadata = json.load(meta, object_pairs_hook=unique)
    path = folder / filename
    with private_input(path, MAX_BYTES) as source:
        before = os.fstat(source.fileno())
        return restore_archive(folder, slug, backup_id, checksum, metadata, source, path,
                               before, 0, before.st_size, plan_only)


def restore_archive(folder, slug, backup_id, checksum, metadata, source, path, before, offset, size, plan_only):
    filename = backup_id + '.tar.gz'
    require(isinstance(metadata, dict) and metadata['slug'] == slug and metadata['backupId'] == backup_id
            and metadata['relativePath'] == slug + '/' + filename and metadata['verified'] is True
            and metadata['checksumAlgorithm'] == 'SHA256' and metadata['checksum'] == checksum
            and metadata['consistency'] in ('live', 'quiesced') and metadata['compression'] == 'gzip' and metadata['configurationIncluded'] == list(CONFIG)
            and type(metadata['dataIncluded']) is bool and type(metadata['sizeBytes']) is int,
            'RESTORE_METADATA_MISMATCH')
    def reader():
        return io.BufferedReader(ArchiveReader(source, offset, size))

    def unchanged():
        after = os.fstat(source.fileno())
        require((before.st_size, before.st_ctime_ns) == (after.st_size, after.st_ctime_ns)
                and os.path.samestat(after, path.lstat()), 'RESTORE_INPUT_CHANGED')

    with reader() as compressed:
        require(size == metadata['sizeBytes'] and hashlib.file_digest(compressed, 'sha256').hexdigest() == checksum,
                'RESTORE_CHECKSUM_MISMATCH')
    unchanged()
    block_size = os.statvfs(folder).f_frsize
    require(block_size > 0, 'RESTORE_STORAGE_UNKNOWN')
    with reader() as compressed:
        inventory = inspect_or_unpack(compressed, None, metadata, block_size)
    unchanged()
    capacity = os.statvfs(folder)
    free = capacity.f_bavail * capacity.f_frsize
    reserve = RESERVE + 16 * 1024**2
    fits = free >= reserve + inventory['estimatedDiskBytes']
    inodes_fit = not capacity.f_files or capacity.f_favail >= inventory['requiredEntries']
    if plan_only:
        return dict(**inventory, backupId=backup_id, checksum=checksum, sourceConsistency=metadata['consistency'],
                    freeBytes=free, reserveBytes=reserve, availableEntries=capacity.f_favail if capacity.f_files else None,
                    spaceAvailable=fits, entriesAvailable=inodes_fit, planOnly=True)
    require(fits, 'RESTORE_SPACE_LOW')
    require(inodes_fit, 'RESTORE_INODES_LOW')
    directory = Path(tempfile.mkdtemp(prefix='isolated-', dir=folder))
    try:
        with reader() as compressed:
            result = inspect_or_unpack(compressed, directory, metadata, block_size)
        unchanged()
        require(inventory == result, 'RESTORE_INPUT_CHANGED')
        result.update(directory=directory.name, backupId=backup_id, checksum=checksum,
                      sourceConsistency=metadata['consistency'], applicationStarted=False, liveDataReplaced=False)
        pending = directory / '.pending'
        with pending.open('x') as receipt:
            os.fchmod(receipt.fileno(), 0o600)
            json.dump(result, receipt)
            receipt.flush()
            os.fsync(receipt.fileno())
        pending.rename(directory / 'verified.json')
        return result
    except BaseException:
        shutil.rmtree(directory)
        raise


def cancel(*_):
    raise Refused('RESTORE_CANCELLED')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    action = parser.add_mutually_exclusive_group()
    action.add_argument('--import-bundle', action='store_true', help='Check a private export tar and create a verified backup pair')
    action.add_argument('--from-bundle', action='store_true', help='Restore directly from an export tar without copying its members')
    parser.add_argument('--plan', action='store_true', help='Verify the archive and estimate space without writing files')
    parser.add_argument('folder', type=Path, help='Private copy directory, or the export tar for --import-bundle or --from-bundle')
    parser.add_argument('slug')
    parser.add_argument('backup_id')
    parser.add_argument('checksum')
    args = parser.parse_args()
    if args.import_bundle and args.plan:
        parser.error('--plan cannot be combined with --import-bundle')
    os.umask(0o077)
    signal.signal(signal.SIGTERM, cancel)
    signal.signal(signal.SIGINT, cancel)
    try:
        soft, hard = resource.getrlimit(resource.RLIMIT_AS)
        limit = 768 * 1024**2
        resource.setrlimit(resource.RLIMIT_AS, (min(soft, limit) if soft != resource.RLIM_INFINITY else limit, hard))
        if args.import_bundle or args.from_bundle:
            report = import_bundle(args.folder, args.slug, args.backup_id, args.checksum,
                                   direct=args.from_bundle, plan_only=args.plan)
        else:
            report = restore(args.folder, args.slug, args.backup_id, args.checksum, plan_only=args.plan)
        print(json.dumps(report))
        if args.plan and not (report['spaceAvailable'] and report['entriesAvailable']):
            sys.exit(1)
    except Refused as error:
        sys.exit(str(error))
    except (OSError, ValueError, KeyError, TypeError, EOFError, MemoryError, RecursionError, OverflowError, zlib.error, tarfile.TarError):
        sys.exit('RESTORE_UNAVAILABLE')
