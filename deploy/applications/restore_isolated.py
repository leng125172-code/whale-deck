#!/usr/bin/env python3
"""Restore one trusted application backup copy into a new private inspection directory."""
import argparse
import gzip
import hashlib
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
    digest = hashlib.sha256()
    written = 0
    with archive.extractfile(member) as source, path.open('xb') as out:
        os.fchmod(out.fileno(), 0o600)
        while block := source.read(1024 * 1024):
            if written % (16 * 1024**2) == 0:
                require(shutil.disk_usage(path.parent).free >= RESERVE + 16 * 1024**2, 'RESTORE_SPACE_LOW')
            out.write(block)
            digest.update(block)
            written += len(block)
        out.flush()
        os.fsync(out.fileno())
    with path.open('rb') as check:
        require(written == member.size and hashlib.file_digest(check, 'sha256').digest() == digest.digest(),
                'RESTORE_READBACK_MISMATCH')


def unpack(stream, directory, metadata):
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
    (directory / 'configuration').mkdir(mode=0o700)
    if volumes:
        (directory / 'volumes').mkdir(mode=0o700)
    seen = set()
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
                require(root in roots and (member.isdir() if name == root else name.rpartition('/')[0] in seen))
            seen.add(name)
            if len(seen) % 128 == 1:
                require(shutil.disk_usage(directory).free >= RESERVE + 16 * 1024**2, 'RESTORE_SPACE_LOW')
            path = directory / name
            if member.isdir():
                require(member.size == 0)
                path.mkdir(mode=0o700)
            else:
                write_member(archive, member, path)
                count += 1
        # tarfile stops at the first zero block. Drain its own buffer, including
        # the second block and any record padding, to check the gzip trailer.
        tail = archive.fileobj.read(tarfile.RECORDSIZE + 1)
        require(512 <= len(tail) <= tarfile.RECORDSIZE and len(tail) % 512 == 0 and not tail.strip(b'\0'))
    require(config | roots <= seen)
    manifest = json.loads((directory / 'configuration/manifest.json').read_bytes(), object_pairs_hook=unique)
    require(isinstance(manifest, dict) and manifest.get('slug') == slug, 'RESTORE_WRONG_APPLICATION')
    return dict(files=count, bytes=size, namedVolumes=len(volumes), dataIncluded=metadata['dataIncluded'])


def restore(folder, slug, backup_id, checksum):
    require(os.geteuid() != 0, 'RESTORE_USE_UNPRIVILEGED_ACCOUNT')
    require(re.fullmatch('[a-z0-9][a-z0-9-]{0,62}', slug) and re.fullmatch('[a-f0-9]{32}', backup_id)
            and re.fullmatch('[a-f0-9]{64}', checksum), 'RESTORE_INVALID_IDENTITY')
    folder = folder.absolute()
    info = folder.lstat()
    require(folder.resolve(strict=True) == folder and stat.S_ISDIR(info.st_mode)
            and info.st_uid == os.geteuid() and stat.S_IMODE(info.st_mode) == 0o700, 'RESTORE_PRIVATE_FOLDER_REQUIRED')
    filename = backup_id + '.tar.gz'
    for entry in folder.iterdir():
        require(entry.name in (filename, backup_id + '.json'), 'RESTORE_DEDICATED_FOLDER_REQUIRED')
    with private_input(folder / (backup_id + '.json'), 65536) as meta:
        metadata = json.load(meta, object_pairs_hook=unique)
    require(isinstance(metadata, dict) and metadata['slug'] == slug and metadata['backupId'] == backup_id
            and metadata['relativePath'] == slug + '/' + filename and metadata['verified'] is True
            and metadata['checksumAlgorithm'] == 'SHA256' and metadata['checksum'] == checksum
            and metadata['consistency'] in ('live', 'quiesced') and metadata['compression'] == 'gzip' and metadata['configurationIncluded'] == list(CONFIG)
            and type(metadata['dataIncluded']) is bool and type(metadata['sizeBytes']) is int,
            'RESTORE_METADATA_MISMATCH')
    with private_input(folder / filename, MAX_BYTES) as archive:
        before = os.fstat(archive.fileno())
        require(before.st_size == metadata['sizeBytes'] and hashlib.file_digest(archive, 'sha256').hexdigest() == checksum,
                'RESTORE_CHECKSUM_MISMATCH')
        archive.seek(0)
        directory = Path(tempfile.mkdtemp(prefix='isolated-', dir=folder))
        try:
            result = unpack(archive, directory, metadata)
            after = os.fstat(archive.fileno())
            require((before.st_size, before.st_ctime_ns) == (after.st_size, after.st_ctime_ns), 'RESTORE_INPUT_CHANGED')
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
    parser.add_argument('folder', type=Path)
    parser.add_argument('slug')
    parser.add_argument('backup_id')
    parser.add_argument('checksum')
    args = parser.parse_args()
    os.umask(0o077)
    signal.signal(signal.SIGTERM, cancel)
    signal.signal(signal.SIGINT, cancel)
    try:
        soft, hard = resource.getrlimit(resource.RLIMIT_AS)
        limit = 768 * 1024**2
        resource.setrlimit(resource.RLIMIT_AS, (min(soft, limit) if soft != resource.RLIM_INFINITY else limit, hard))
        print(json.dumps(restore(args.folder, args.slug, args.backup_id, args.checksum)))
    except Refused as error:
        sys.exit(str(error))
    except (OSError, ValueError, KeyError, TypeError, EOFError, MemoryError, RecursionError, OverflowError, zlib.error, tarfile.TarError):
        sys.exit('RESTORE_UNAVAILABLE')
