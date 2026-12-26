#!/usr/bin/env python3
"""Internal stopped-workspace capture into the bounded development HDD.

No CLI, privilege grant, RPC, source deletion, source quota release or general file
root. The future authorized workflow supplies a registered storage request.
Only the provisioner's ready, fully reserved HDD image is accepted. Complete
private tar content is inspected independently before a durable receipt exists.
Partial evidence is retained; a retry never truncates or recopies an object.
"""
import contextlib
import fcntl
import hashlib
import os
from pathlib import Path
import re
import stat
import struct

LAYOUT = Path('/var/lib/whaledeck-development-disks/layout.json')
NAMESPACE = 'workspace-archives-v1'
MAX_CAPTURES = 10000
MAX_BYTES = 16 * 1024**3
MAX_ARCHIVE_BYTES = 17 * 1024**3
RESERVE_BYTES = 512 * 1024**2
UUID = r'[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}'
ZERO = '00000000-0000-0000-0000-000000000000'
DIR = os.O_RDONLY | os.O_DIRECTORY
READ = os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW
GET_FLAGS = 0x80086601  # FS_IOC_GETFLAGS on the driver's 64-bit Linux ABI.
REPRESENTATION_FLAGS = 0x20081000  # project inheritance, extents and directory index.


def digest(driver, value):
    return hashlib.sha256(driver.canonical(value)).hexdigest()


class HddArchiveStorage:
    def __init__(self, driver, *, read_only=False):
        if type(read_only) is not bool:
            raise ValueError('Archive access policy must be explicit')
        self.d = driver
        self.read_only = read_only

    def reject(self, code):
        self.d.reject('ARCHIVE_' + code)

    def declaration(self):
        d = self.d
        with d.absolute(LAYOUT.parent) as parent:
            d.directory(parent, private=True)
            value = d.read_json(parent, LAYOUT.name, 65536)
        if (set(value) != {'schemaVersion', 'plan', 'planSha256', 'phase', 'images'}
                or type(value['schemaVersion']) is not int or value['schemaVersion'] not in (1, 2)
                or value['phase'] != 'ready' or not isinstance(value['plan'], dict)
                or set(value['plan']) != {'runtime', 'archive'}
                or not isinstance(value['images'], dict) or set(value['images']) != {'runtime', 'archive'}
                or value['planSha256'] != digest(d, value['plan'])):
            self.reject('LAYOUT_INVALID')
        spec, image = value['plan']['archive'], value['images']['archive']
        registered = value['schemaVersion'] == 2
        if (not isinstance(spec, dict) or set(spec) != {'target', 'sizeBytes', 'original', 'image', 'filesystemUuid'} | ({'registeredBacking'} if registered else set())
                or not isinstance(image, dict) or set(image) != {'inode', 'uuid', 'phase'} | ({'directoryInode'} if registered else set())
                or image['phase'] != 'mounted' or type(image['inode']) is not int or image['inode'] <= 0
                or not isinstance(image['uuid'], str) or not re.fullmatch(UUID, image['uuid'])
                or not isinstance(spec['filesystemUuid'], str) or not re.fullmatch(UUID, spec['filesystemUuid'])
                or type(spec['sizeBytes']) is not int or not 2 * 10**9 <= spec['sizeBytes'] <= 300 * 10**9
                or spec['sizeBytes'] % 512 or not isinstance(spec['target'], str)
                or not re.fullmatch(r'/[A-Za-z0-9/_.-]+' if registered else r'/[A-Za-z0-9/_-]+', spec['target'])
                or os.path.normpath(spec['target']) != spec['target'] or spec['target'] == '/'
                or not isinstance(spec['original'], dict)
                or set(spec['original']) != {'device', 'inode', 'uid', 'gid', 'mode', 'mountId'}
                or not isinstance(spec['original']['device'], str)
                or not re.fullmatch(r'[0-9]+:[0-9]+', spec['original']['device'])):
            self.reject('LAYOUT_INVALID')
        backing = None
        if registered:
            d.registered().validate(spec['registeredBacking'], domain='backup')
            directory, mount = d.registered().locations('backup')
            if spec['target'] != str(mount) or spec['image'] != str(directory / 'archive.ext4'):
                self.reject('LAYOUT_INVALID')
            backing = dict(spec['registeredBacking'], imageDirectoryInode=image['directoryInode'])
            d.registered().validate(backing, pinned=True, domain='backup')
        elif spec['image'] != str(Path(spec['target']).parent / '.whaledeck-development-disks/archive.ext4'):
            self.reject('LAYOUT_INVALID')
        result = dict(mountPoint=spec['target'], filesystemUuid=image['uuid'],
            layoutSha256=digest(d, value), diskImage=dict(path=spec['image'],
                device=spec['original']['device'], inode=image['inode'], sizeBytes=spec['sizeBytes'],
                filesystemUuid=spec['filesystemUuid']))
        if backing is not None: result['registeredBacking'] = backing
        return result

    def attest(self, target, configuration):
        d = self.d
        d.directory(target, private=True)
        mount_id, _, dev, source, mount = d.mount_entry(target)
        if source != '/' or mount != configuration['mountPoint']:
            self.reject('MOUNT_MISMATCH')
        if self.read_only:
            if not os.fstatvfs(target).f_flag & os.ST_RDONLY:
                self.reject('READ_ONLY_REQUIRED')
        else:
            d.require_writable(target)
        records = d.device_records(dev)
        if ([v for v in records if v.startswith('E:ID_FS_UUID=')] !=
                ['E:ID_FS_UUID=' + configuration['filesystemUuid']] or 'E:ID_FS_USAGE=filesystem' not in records):
            self.reject('DEVICE_MISMATCH')
        image = configuration['diskImage']
        if 'registeredBacking' in configuration:
            d.require_registered_image(dev, image, configuration['registeredBacking'])
        else: d.require_reserved_image(dev, image, Path(image['path']).parent, d.require_hdd)
        return dict(configuration, mountId=mount_id, device=dev, rootInode=os.fstat(target).st_ino)

    @contextlib.contextmanager
    def locked(self, *, exclusive):
        d = self.d
        configuration = self.declaration()
        with d.absolute(configuration['mountPoint']) as target:
            try:
                fcntl.flock(target, (fcntl.LOCK_EX if exclusive else fcntl.LOCK_SH) | fcntl.LOCK_NB)
            except BlockingIOError:
                self.reject('BUSY')
            proof = self.attest(target, configuration)
            self.recheck(target, proof)
            yield target, proof

    def recheck(self, target, proof):
        configuration = self.declaration()
        with self.d.absolute(configuration['mountPoint']) as live:
            if (not os.path.samestat(os.fstat(live), os.fstat(target))
                    or self.attest(live, configuration) != proof):
                self.reject('STORAGE_CHANGED')

    def capacity(self, target, expected_bytes):
        usage = os.fstatvfs(target)
        if usage.f_bavail * usage.f_frsize < expected_bytes + RESERVE_BYTES:
            self.reject('CAPACITY_REQUIRED')


class PayloadFiles:
    """Codec-only adapter for one already attested private payload.

    Private names are captured, not omitted or exposed as public file roots.
    openat2 still rejects links/mount crossing; the shared codec rejects special
    objects. No arbitrary command, path, root registration or extraction here.
    """
    def __init__(self, files, parent=None, command=None, policy=None):
        self.f, self.parent, self.command, self.policy = files, parent, command, policy

    def __getattr__(self, key):
        return getattr(self.f, key)

    @staticmethod
    def protected(_):
        return False

    def roots(self):
        return {self.command['rootId']: self.policy} if self.command is not None else {}

    @contextlib.contextmanager
    def directory(self, command, action):
        actions = (action,) if isinstance(action, str) else action
        if (self.parent is None or command != self.command or not set(actions) <= {'list', 'download'}):
            raise self.f.Rejected('WORKSPACE_STORAGE_ARCHIVE_SCOPE_INVALID')
        yield self.policy, self.parent, 'data'


class DevelopmentArchives:
    def __init__(self, driver, manifest_type, codec_type, target):
        self.d, self.manifest_type, self.codec_type, self.target = driver, manifest_type, codec_type, target

    def reject(self, code):
        self.d.reject('ARCHIVE_' + code)

    def operation(self, value):
        if not isinstance(value, str) or not re.fullmatch(UUID, value) or value == ZERO:
            self.reject('REQUEST_INVALID')
        return value

    @contextlib.contextmanager
    def source(self, request, epoch, *, exclusive):
        d = self.d
        root, workspace = d.validate_request(request)
        if type(epoch) is not int or not 2 <= epoch < 0x7ffffffffffffffe or epoch % 2:
            self.reject('REQUEST_INVALID')
        with d.locked_root(root, exclusive=exclusive) as (parent, configuration):
            original = d.read_existing(parent, workspace, request, configuration)
            if original is None:
                self.reject('NOT_ALLOCATED')
            with d.quota_payload(parent, workspace, original, configuration) as (payload, proof):
                marker = d.lifecycle_state(parent, workspace, request, proof=proof)
                if marker is None or marker['state'] != 'Stopped' or marker['epoch'] != epoch:
                    self.reject('NOT_STOPPED')
                with d.opened(parent, workspace, DIR) as container:
                    if (d.directory(container, private=True).st_ino != proof['directoryInode']
                            or not os.path.samestat(os.stat('data', dir_fd=container, follow_symlinks=False), os.fstat(payload))):
                        self.reject('SOURCE_CHANGED')
                    command = dict(rootId='development-private-payload', path='data', expectedVersion=d.files.version(os.fstat(payload)))
                    policy = dict(allowedActions=['files-list', 'files-download'], storageProofSha256=digest(d, proof))
                    adapter = PayloadFiles(d.files, container, command, policy)
                    manifest = self.manifest_type(adapter, max_bytes=MAX_BYTES).scan(command)
                    self.require_metadata(payload, manifest)
                    yield adapter, command, manifest, proof, payload
                d.recheck(parent, root, configuration)
                if d.read_existing(parent, workspace, request, configuration) != original:
                    self.reject('SOURCE_CHANGED')
                d.quota_proof(parent, workspace, original, configuration)

    def require_metadata(self, payload, manifest):
        # The shared codec preserves ordinary mode/uid/gid/mtime/content, not
        # ACLs, xattrs or special mode bits. Refuse instead of silently losing
        # them and later presenting an incomplete copy as a retirement proof.
        for row in manifest['entries']:
            flags = READ | (os.O_DIRECTORY if row['kind'] == 'Directory' else 0)
            with self.d.opened(payload, row['path'] or '.', flags) as fd:
                info = os.fstat(fd)
                if self.d.files.version(info) != row['sourceVersion']:
                    self.reject('SOURCE_CHANGED')
                flags = struct.unpack('=I', fcntl.ioctl(fd, GET_FLAGS, bytes(8))[:4])[0]
                if info.st_mode & 0o7000 or os.listxattr(fd) or flags & ~REPRESENTATION_FLAGS:
                    self.reject('METADATA_UNSUPPORTED')

    def facts(self, request, epoch, manifest, proof, hdd):
        # Mount IDs/loop device numbers are live-operation guards, not durable
        # archive identities. The filesystem UUID, root/image inode and pinned
        # backing remain the persisted binding across a supported remount.
        durable_hdd = {k: v for k, v in hdd.items() if k not in ('mountId', 'device')}
        return dict(schemaVersion=1, storage=request, expectedEpoch=epoch,
            storageProofSha256=digest(self.d, proof), sourceVersion=manifest['rootVersion'],
            sourceManifestSha256=manifest['manifestSha256'].lower(), entryCount=manifest['entryCount'],
            totalBytes=manifest['totalBytes'], archiveFilesystemUuid=hdd['filesystemUuid'],
            hddProofSha256=digest(self.d, durable_hdd))

    def plan(self, request, epoch):
        with self.source(request, epoch, exclusive=False) as (_, _, manifest, proof, payload):
            with self.target.locked(exclusive=False) as (target, hdd):
                if os.fstat(target).st_dev == os.fstat(payload).st_dev:
                    self.reject('SEPARATE_STORAGE_REQUIRED')
                facts = self.facts(request, epoch, manifest, proof, hdd)
                self.target.recheck(target, hdd)
                return dict(facts, planSha256=digest(self.d, facts))

    def durable_json(self, directory, name, value):
        d = self.d
        try:
            d.read_json(directory, name, 8192, expected=value, sync=True)
            os.fsync(directory)
            return
        except FileNotFoundError:
            pass
        raw = d.canonical(value)
        pending = '.' + name + '.pending'
        try:
            fd = os.open(pending, os.O_RDWR | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC, 0o600, dir_fd=directory)
        except FileExistsError:
            fd = os.open(pending, os.O_RDWR | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=directory)
        try:
            info = os.fstat(fd)
            if (not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1
                    or stat.S_IMODE(info.st_mode) != 0o600 or info.st_size > len(raw)):
                self.reject('METADATA_CONFLICT')
            previous = os.read(fd, len(raw) + 1)
            if not raw.startswith(previous):
                self.reject('METADATA_CONFLICT')
            remaining = memoryview(raw)[len(previous):]
            while remaining:
                written = os.write(fd, remaining)
                if written <= 0:
                    self.reject('WRITE_FAILED')
                remaining = remaining[written:]
            os.fsync(fd)
        finally:
            os.close(fd)
        d.files.exchange(directory, pending, directory, name, 1)
        os.fsync(directory)

    @contextlib.contextmanager
    def entry(self, target, operation, *, create):
        d = self.d
        if create:
            try:
                os.mkdir(NAMESPACE, 0o700, dir_fd=target)
                os.fsync(target)
            except FileExistsError:
                pass
        with d.opened(target, NAMESPACE, DIR) as namespace:
            d.directory(namespace, private=True)
            if create:
                count, found = 0, False
                with os.scandir(namespace) as rows:
                    for row in rows:
                        count += 1
                        found |= row.name == operation
                        if count > MAX_CAPTURES:
                            self.reject('HISTORY_LIMIT')
                if count >= MAX_CAPTURES and not found:
                    self.reject('HISTORY_LIMIT')
                try:
                    os.mkdir(operation, 0o700, dir_fd=namespace)
                    os.fsync(namespace)
                except FileExistsError:
                    pass
            with d.opened(namespace, operation, DIR) as directory:
                d.directory(directory, private=True)
                yield directory

    def summary(self, operation, facts, plan_sha, archive, descriptor):
        info = os.fstat(descriptor)
        return dict(facts, operationId=operation, planSha256=plan_sha, archiveFormat='tar.gz',
            archiveBytes=archive['archiveBytes'], archiveSha256=archive['archiveSha256'].lower(),
            archiveIndexSha256=digest(self.d, archive['entries']),
            archiveInode=info.st_ino)

    def inspect(self, directory, codec, manifest):
        with self.d.opened(directory, 'payload.tar.gz', READ) as descriptor:
            codec.regular(descriptor, private=True)
            archive = codec.inspect(descriptor)
            if archive['entries'] != [codec.from_manifest(row) for row in manifest['entries']]:
                self.reject('CONTENT_INVALID')
            os.fsync(descriptor)
            return archive, os.fstat(descriptor)

    def capture(self, value):
        if (not isinstance(value, dict) or set(value) != {'storage', 'expectedEpoch', 'operationId', 'planSha256'}
                or not isinstance(value['planSha256'], str) or not re.fullmatch('[a-f0-9]{64}', value['planSha256'])):
            self.reject('REQUEST_INVALID')
        operation = self.operation(value['operationId'])
        d = self.d
        with self.source(value['storage'], value['expectedEpoch'], exclusive=True) as (adapter, command, manifest, proof, payload):
            with self.target.locked(exclusive=True) as (target, hdd):
                if os.fstat(target).st_dev == os.fstat(payload).st_dev:
                    self.reject('SEPARATE_STORAGE_REQUIRED')
                facts = self.facts(value['storage'], value['expectedEpoch'], manifest, proof, hdd)
                if value['planSha256'] != digest(d, facts):
                    self.reject('PLAN_CHANGED')
                codec = self.codec_type(adapter, self.manifest_type, max_bytes=MAX_BYTES, max_archive_bytes=MAX_ARCHIVE_BYTES)
                with self.entry(target, operation, create=True) as directory:
                    self.durable_json(directory, 'request.json', value)
                    try:
                        with d.opened(directory, 'payload.tar.gz', READ):
                            published = True
                    except FileNotFoundError:
                        published = False
                    if not published:
                        try:
                            os.stat('archive.partial', dir_fd=directory, follow_symlinks=False)
                        except FileNotFoundError:
                            estimate = manifest['totalBytes'] + (manifest['totalBytes'] + 999) // 1000 + manifest['entryCount'] * 18432 + 65536
                            self.target.capacity(target, min(MAX_ARCHIVE_BYTES, estimate))
                            output = os.open('archive.partial', os.O_RDWR | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC, 0o600, dir_fd=directory)
                            try:
                                codec.create(command, manifest['manifestSha256'], output)
                            finally:
                                os.close(output)
                        else:
                            # A complete private stream may survive just before
                            # rename. Inspect it without rewriting even one byte.
                            with d.opened(directory, 'archive.partial', READ) as existing:
                                codec.regular(existing, private=True)
                                try:
                                    previous = codec.inspect(existing)
                                except (d.files.Rejected, OSError):
                                    self.reject('INCOMPLETE')
                                if previous['entries'] != [codec.from_manifest(row) for row in manifest['entries']]:
                                    self.reject('CONTENT_INVALID')
                                os.fsync(existing)
                        d.files.exchange(directory, 'archive.partial', directory, 'payload.tar.gz', 1)
                        os.fsync(directory)
                    archive, _ = self.inspect(directory, codec, manifest)
                    self.manifest_type(adapter, max_bytes=MAX_BYTES).verify(command, manifest['manifestSha256'])
                    self.require_metadata(payload, manifest)
                    self.target.recheck(target, hdd)
                    with d.opened(directory, 'payload.tar.gz', READ) as descriptor:
                        result = self.summary(operation, facts, value['planSha256'], archive, descriptor)
                    self.durable_json(directory, 'receipt.json', result)
                    return dict(result, receiptSha256=digest(d, result))

    def verify(self, value, receipt_sha256):
        """Re-read the HDD without the source. The persisted receipt binds the capture."""
        with self._verified_payload(value, receipt_sha256) as (receipt, _, _, _):
            return receipt

    @contextlib.contextmanager
    def _restore_volume(self, root_id, root, scratch):
        d = self.d
        with contextlib.ExitStack() as scope:
            if d.sandboxed:
                # ProtectSystem=strict can give the approved subtree its own
                # writable mount ID. Verify that bind before comparing IDs.
                volume = scope.enter_context(d.namespace(root_id, root))
                mount = d.mount_id(volume)
            else:
                volume = scope.enter_context(d.absolute(Path(root['mountPoint'])))
                mount = d.attest_mount(volume, root)
            info = os.fstat(scratch)
            live = os.fstat(volume)
            if (not mount or mount != d.mount_id(scratch) or info.st_dev != live.st_dev
                    or info.st_ino == live.st_ino):
                self.reject('RESTORE_VOLUME_MISMATCH')
            yield volume

    def _scratch_identity(self, value, receipt_sha256, scratch, project, archive_fd):
        d = self.d
        request = value['storage']
        root = d.configuration(request['rootId'])
        info = d.directory(scratch, private=True)
        if (info.st_gid != 0 or os.listxattr(scratch) or info.st_dev == os.fstat(archive_fd).st_dev
                or type(project) is not int or not d.quota):
            self.reject('RESTORE_TARGET_INVALID')
        with self._restore_volume(request['rootId'], root, scratch):
            d.quota.verify(scratch, project, request['diskMiB'])
        return digest(d, dict(schemaVersion=1, operationId=value['operationId'], receiptSha256=receipt_sha256,
                              root=root, inode=info.st_ino, projectId=project, diskMiB=request['diskMiB']))

    def bind_restore_scratch(self, value, receipt_sha256, scratch, project):
        """Pin an exclusively claimed, empty project before starting extraction.

        The trusted scheduler must persist the returned digest outside the
        scratch directory and hold the project claim until cleanup finishes.
        """
        return self._prepare_restore(value, receipt_sha256, scratch, project)[0]

    def _prepare_restore(self, value, receipt_sha256, scratch, project):
        with self._verified_payload(value, receipt_sha256) as (receipt, _, fd, archive):
            binding = self._scratch_identity(value, receipt_sha256, scratch, project, fd)
            with os.scandir(scratch) as entries:
                if next(entries, None) is not None:
                    self.reject('RESTORE_TARGET_NOT_EMPTY')
            return binding, self._restore_proof(receipt, receipt_sha256, archive, archive)

    def inspect_interrupted_restore(self, value, receipt_sha256, scratch, project, binding):
        """Identify a fully written but unacknowledged copy without modifying it."""
        if type(binding) is not str or not re.fullmatch('[a-f0-9]{64}', binding):
            self.reject('RESTORE_BINDING_INVALID')
        with self._verified_payload(value, receipt_sha256) as (_, codec, fd, archive):
            if self._scratch_identity(value, receipt_sha256, scratch, project, fd) != binding:
                self.reject('RESTORE_BINDING_CHANGED')
            codec.inspect_pending_copy(scratch, archive)
            if self._scratch_identity(value, receipt_sha256, scratch, project, fd) != binding:
                self.reject('RESTORE_BINDING_CHANGED')
            return dict(operationId=value['operationId'], state='Interrupted',
                        entryCount=archive['entryCount'], totalBytes=archive['totalBytes'])

    def resume_restore(self, value, receipt_sha256, scratch, project, binding, *, revalidate=None):
        """Resume verified bytes in the same exclusive private project, never publish it."""
        if type(binding) is not str or not re.fullmatch('[a-f0-9]{64}', binding):
            self.reject('RESTORE_BINDING_INVALID')
        with self._verified_payload(value, receipt_sha256) as (receipt, codec, fd, archive):
            def require_binding():
                if self._scratch_identity(value, receipt_sha256, scratch, project, fd) != binding:
                    self.reject('RESTORE_BINDING_CHANGED')
                if revalidate is not None:
                    revalidate()

            def authorize(remaining, missing):
                require_binding()
                root = self.d.configuration(value['storage']['rootId'])
                with self._restore_volume(value['storage']['rootId'], root, scratch) as volume:
                    self._restore_capacity(scratch, volume, remaining, missing)

            def check_project(descriptor):
                self.check_project(descriptor, project)

            require_binding()
            restored = codec.resume_private_copy(fd, scratch, archive, authorize=authorize, check_project=check_project)
            require_binding()
            return self._restore_proof(receipt, receipt_sha256, restored, archive)

    def check_project(self, descriptor, project):
        quota = self.d.quota
        flags, _, _, current, _ = quota.read_attributes(descriptor)
        if (current != project or flags & quota.REALTIME_FLAGS
                or stat.S_ISDIR(os.fstat(descriptor).st_mode) and not flags & quota.PROJINHERIT):
            self.reject('RESTORE_PROJECT_CHANGED')

    def _restore_capacity(self, scratch, volume, remaining, missing):
        for descriptor, reserve in ((scratch, 0), (volume, RESERVE_BYTES)):
            space = os.fstatvfs(descriptor)
            required = remaining + (missing + 1) * space.f_frsize
            if (space.f_bavail * space.f_frsize < required + reserve
                        or space.f_favail < missing):
                self.reject('RESTORE_CAPACITY_REQUIRED')

    def _restore_proof(self, receipt, receipt_sha256, restored, archive):
        if restored != archive or digest(self.d, restored['entries']) != receipt['archiveIndexSha256']:
            self.reject('RESTORE_CONTENT_INVALID')
        return dict(operationId=receipt['operationId'], receiptSha256=receipt_sha256,
            archiveSha256=receipt['archiveSha256'], archiveIndexSha256=receipt['archiveIndexSha256'],
            entryCount=restored['entryCount'], totalBytes=restored['totalBytes'])

    def rehearse_restore(self, value, receipt_sha256, scratch, *, volume=None):
        """Restore only into caller-owned, disposable, private staging on another FS.

        The caller owns cleanup on success and failure. No workspace allocation,
        publication, command execution or owner assignment from tar headers.
        """
        with self._verified_payload(value, receipt_sha256) as (receipt, codec, fd, archive):
            info = os.fstat(scratch)
            if (not stat.S_ISDIR(info.st_mode) or info.st_uid != 0 or info.st_gid != 0
                    or stat.S_IMODE(info.st_mode) != 0o700 or info.st_dev == os.fstat(fd).st_dev
                    or os.listxattr(scratch)):
                self.reject('RESTORE_TARGET_INVALID')
            # ext4 may cap statvfs at the scratch project's hard limit.
            # Reserve space on the backing filesystem, not inside that quota.
            if volume is None:
                volume = scratch
            else:
                mount = self.d.mount_id(scratch)
                if (not mount or mount != self.d.mount_id(volume)
                        or info.st_dev != self.d.directory(volume).st_dev):
                    self.reject('RESTORE_VOLUME_MISMATCH')
            self._restore_capacity(scratch, volume, archive['totalBytes'], archive['entryCount'])
            # The codec checks the empty target and rereads every restored file.
            restored = codec.extract(fd, scratch, archive)
            return self._restore_proof(receipt, receipt_sha256, restored, archive)

    @contextlib.contextmanager
    def _verified_payload(self, value, receipt_sha256):
        d = self.d
        if (not isinstance(value, dict) or set(value) != {'storage', 'expectedEpoch', 'operationId', 'planSha256'}
                or not isinstance(receipt_sha256, str) or not re.fullmatch('[a-f0-9]{64}', receipt_sha256)
                or not isinstance(value['planSha256'], str) or not re.fullmatch('[a-f0-9]{64}', value['planSha256'])):
            self.reject('REQUEST_INVALID')
        d.validate_request(value['storage'])
        if type(value['expectedEpoch']) is not int or not 2 <= value['expectedEpoch'] < 0x7ffffffffffffffe or value['expectedEpoch'] % 2:
            self.reject('REQUEST_INVALID')
        operation = self.operation(value['operationId'])
        with self.target.locked(exclusive=False) as (target, hdd):
            with self.entry(target, operation, create=False) as directory:
                d.read_json(directory, 'request.json', 8192, expected=value)
                receipt = d.read_json(directory, 'receipt.json', 8192)
                keys = {'schemaVersion', 'storage', 'expectedEpoch', 'storageProofSha256', 'sourceVersion',
                    'sourceManifestSha256', 'entryCount', 'totalBytes', 'hddProofSha256', 'archiveFilesystemUuid'}
                durable_hdd = {k: v for k, v in hdd.items() if k not in ('mountId', 'device')}
                if (set(receipt) != keys | {'operationId', 'planSha256', 'archiveFormat', 'archiveBytes',
                        'archiveSha256', 'archiveIndexSha256', 'archiveInode'}
                        or digest(d, receipt) != receipt_sha256 or receipt['schemaVersion'] != 1
                        or receipt['operationId'] != operation or receipt['storage'] != value['storage']
                        or receipt['expectedEpoch'] != value['expectedEpoch'] or receipt['planSha256'] != value['planSha256']
                        or receipt['archiveFilesystemUuid'] != hdd['filesystemUuid']
                        or receipt['hddProofSha256'] != digest(d, durable_hdd)):
                    self.reject('RECEIPT_CHANGED')
                facts = {k: receipt[k] for k in keys}
                if digest(d, facts) != value['planSha256']:
                    self.reject('RECEIPT_CHANGED')
                codec = self.codec_type(PayloadFiles(d.files), self.manifest_type, max_bytes=MAX_BYTES, max_archive_bytes=MAX_ARCHIVE_BYTES)
                with d.opened(directory, 'payload.tar.gz', READ) as fd:
                    codec.regular(fd, private=True)
                    archive = codec.inspect(fd)
                    actual = self.summary(operation, facts, value['planSha256'], archive, fd)
                    if (d.canonical(actual) != d.canonical(receipt)
                            or archive['entryCount'] != receipt['entryCount']
                            or archive['totalBytes'] != receipt['totalBytes']):
                        self.reject('CONTENT_INVALID')
                    yield dict(receipt, receiptSha256=receipt_sha256), codec, fd, archive
                self.target.recheck(target, hdd)


class RestoreTask:
    """Single private restore task. No public RPC, path input or allocation.

    The scheduler owns a dedicated journal outside the scratch tree, pins the
    returned request digest and retains an exclusive quota claim until cleanup.
    Success describes the checked copy at completion, not its current existence.
    """
    def __init__(self, engine, task_id, journal, authorize):
        self.engine = engine
        self.d = engine.d
        self.task_id = engine.operation(task_id)
        self.journal = journal
        self.authorize = authorize

    def require(self, action):
        if self.authorize(self.task_id, action) is not True:
            self.engine.reject('RESTORE_DENIED')

    @contextlib.contextmanager
    def locked(self, directory, *, observe=False):
        # Reopen even if two workers inherited the same file description.
        with self.d.opened(directory, '.', DIR) as fd:
            info = self.d.directory(fd, private=True)
            if info.st_gid != 0 or os.listxattr(fd):
                self.engine.reject('RESTORE_TARGET_INVALID')
            try:
                mode = fcntl.LOCK_SH if observe else fcntl.LOCK_EX
                fcntl.flock(fd, mode | fcntl.LOCK_NB)
            except BlockingIOError:
                if not observe:
                    self.engine.reject('RESTORE_BUSY')
                yield None
                return
            yield fd

    def submit(self, value, receipt_sha256, scratch, project):
        self.require('submit')
        if os.path.samestat(os.fstat(self.journal), os.fstat(scratch)):
            self.engine.reject('RESTORE_TARGET_INVALID')
        with self.locked(self.journal) as directory, self.locked(scratch) as target:
            binding, expected = self.engine._prepare_restore(value, receipt_sha256, target, project)
            request = dict(schemaVersion=1, taskId=self.task_id, archive=value, receiptSha256=receipt_sha256,
                           projectId=project, binding=binding, expected=expected)
            self.require('submit')
            self.engine.durable_json(directory, 'restore.json', request)
            return digest(self.d, request)

    def _target(self, parent, scratch):
        with self.d.opened(parent, '.restore-' + self.task_id, DIR) as current:
            if (not os.path.samestat(os.fstat(current), os.fstat(scratch))
                    or self.d.mount_id(scratch) != self.d.mount_id(parent)):
                self.engine.reject('RESTORE_TARGET_INVALID')

    def submit_managed(self, value, receipt_sha256, scratch):
        """Reserve a project for the scheduler's empty .restore-<task> directory."""
        self.require('submit')
        if os.path.samestat(os.fstat(self.journal), os.fstat(scratch)):
            self.engine.reject('RESTORE_TARGET_INVALID')
        with (self.locked(self.journal) as directory, self.locked(scratch) as target,
              self.engine._verified_payload(value, receipt_sha256) as (receipt, _, fd, archive)):
            d = self.d
            storage = value['storage']
            root = storage['rootId']
            with d.locked_root(root, exclusive=True) as (parent, config):
                self._target(parent, target)
                with os.scandir(target) as entries:
                    if next(entries, None) is not None:
                        self.engine.reject('RESTORE_TARGET_NOT_EMPTY')
                proof = dict(schemaVersion=1, restoreTaskId=self.task_id, rootId=root,
                             rootInode=os.fstat(parent).st_ino, configSha256=digest(d, config),
                             receiptSha256=receipt_sha256, diskMiB=storage['diskMiB'])
                try:
                    previous = d.read_json(directory, 'restore.json', 8192)
                except FileNotFoundError:
                    previous = None
                if previous is not None and ('claim' not in previous or 'released.json' in os.listdir(directory)):
                    self.engine.reject('RESTORE_PHASE_CHANGED')
                self.require('submit')
                claim = d.restore_claim(parent, target, proof, config, prepare=previous is None)
                project = claim['projectId']
                if previous is None:
                    d.quota.attach(target, project, storage['diskMiB'])
                binding = self.engine._scratch_identity(value, receipt_sha256, target, project, fd)
                expected = self.engine._restore_proof(receipt, receipt_sha256, archive, archive)
                request = dict(schemaVersion=1, taskId=self.task_id, archive=value, receiptSha256=receipt_sha256,
                               projectId=project, binding=binding, expected=expected, claim=claim)
                self.require('submit')
                d.recheck(parent, root, config)
                self.engine.durable_json(directory, 'restore.json', request)
                return digest(d, request)

    @contextlib.contextmanager
    def _claim(self, record, *, release=False):
        claim = record.get('claim')
        if claim is None:
            if release:
                self.engine.reject('RESTORE_CLAIM_MISSING')
            yield None
            return
        root = claim['rootId']
        with self.d.locked_root(root, exclusive=release) as (parent, config):
            if (claim['configSha256'] != digest(self.d, config) or claim['rootInode'] != os.fstat(parent).st_ino
                    or claim['restoreTaskId'] != self.task_id or claim['projectId'] != record['projectId']):
                self.engine.reject('RESTORE_CLAIM_CHANGED')
            yield parent

    def release(self, request_sha256):
        """After successful restore and separate cleanup, retire only this claim."""
        self.require('release')
        with self.locked(self.journal) as directory:
            record = self.request(request_sha256)
            if self.state(directory, request_sha256, record) not in ('Succeeded', 'Cancelled', 'Cleaned'):
                self.engine.reject('RESTORE_PHASE_CHANGED')
            with self._claim(record, release=True) as parent:
                project = record['projectId']
                name = f'.quota-{project}.json'
                marker = dict(taskId=self.task_id, requestSha256=request_sha256, projectId=project)
                try:
                    self.d.read_json(directory, 'released.json', 1024, expected=marker, sync=True)
                    released = True
                except FileNotFoundError:
                    released = False
                try:
                    current = self.d.read_json(parent, name, 4096)
                except FileNotFoundError:
                    current = None
                if self.d.canonical(current) != self.d.canonical(record['claim']):
                    if released:
                        os.fsync(parent)
                        return
                    self.engine.reject('RESTORE_CLAIM_CHANGED')
                try:
                    os.stat('.restore-' + self.task_id, dir_fd=parent, follow_symlinks=False)
                except FileNotFoundError:
                    pass
                else:
                    self.engine.reject('RESTORE_TARGET_PRESENT')
                self.require('release')
                if not released:
                    self.d.quota.release_empty(parent, project, record['claim']['diskMiB'])
                    self.engine.durable_json(directory, 'released.json', marker)
                else:
                    self.d.quota.require_unused(parent, project)
                    os.fsync(directory)
                self.d.read_json(parent, name, 4096, expected=record['claim'])
                os.unlink(name, dir_fd=parent)
                os.fsync(parent)

    def request(self, request_sha256):
        record = self.d.read_json(self.journal, 'restore.json', 8192)
        if (record.get('taskId') != self.task_id or record.get('schemaVersion') != 1
                or digest(self.d, record) != request_sha256):
            self.engine.reject('RESTORE_REQUEST_CHANGED')
        return record

    def _run_state(self, directory, request_sha256, record):
        marker = dict(schemaVersion=1, taskId=self.task_id, requestSha256=request_sha256)
        try:
            self.d.read_json(directory, 'started.json', 1024, expected=marker)
        except FileNotFoundError:
            try:
                self.d.read_json(directory, 'completed.json', 8192)
            except FileNotFoundError:
                return 'Pending'
            self.engine.reject('RESTORE_JOURNAL_INVALID')
        try:
            self.d.read_json(directory, 'completed.json', 8192, expected=dict(marker, result=record['expected']))
        except FileNotFoundError:
            return 'Interrupted'
        return 'Succeeded'

    def state(self, directory, request_sha256, record):
        previous = self._run_state(directory, request_sha256, record)
        marker = dict(taskId=self.task_id, requestSha256=request_sha256, previous=previous)
        try:
            self.d.read_json(directory, 'cleanup.json', 1024, expected=marker)
        except FileNotFoundError:
            try:
                self.d.read_json(directory, 'cleaned.json', 1024)
            except FileNotFoundError:
                return previous
            self.engine.reject('RESTORE_JOURNAL_INVALID')
        try:
            self.d.read_json(directory, 'cleaned.json', 1024, expected=marker)
        except FileNotFoundError:
            return 'Cleaning'
        return 'Cleaned' if previous == 'Succeeded' else 'Cancelled'

    def cleanup(self, request_sha256, *, cancel):
        """Remove only a verified, exclusively claimed private copy. Release follows separately."""
        if type(cancel) is not bool:
            self.engine.reject('RESTORE_REQUEST_INVALID')
        action = 'cancel' if cancel else 'cleanup'
        self.require(action)
        d = self.d
        with self.locked(self.journal) as journal:
            record = self.request(request_sha256)
            previous = self._run_state(journal, request_sha256, record)
            state = self.state(journal, request_sha256, record)
            expected_action = 'cleanup' if previous == 'Succeeded' else 'cancel'
            if action != expected_action or 'claim' not in record:
                self.engine.reject('RESTORE_PHASE_CHANGED')
            if state in ('Cleaned', 'Cancelled'):
                return state
            marker = dict(taskId=self.task_id, requestSha256=request_sha256, previous=previous)
            project = record['projectId']
            name = '.restore-' + self.task_id
            with self._claim(record) as parent:
                def authorize():
                    self.require(action)
                    self.request(request_sha256)
                    d.read_json(parent, f'.quota-{project}.json', 4096, expected=record['claim'])

                authorize()
                try:
                    target = d.files.open_at(parent, name, DIR)
                except FileNotFoundError:
                    if state != 'Cleaning':
                        self.engine.reject('RESTORE_TARGET_INVALID')
                    d.read_json(journal, 'remove-0.json', 1024, expected=dict(marker, prefix=request_sha256))
                else:
                    try:
                        with self.locked(target) as scratch:
                            self._target(parent, scratch)
                            self._remove_prefix(record, journal, scratch, marker, authorize, state)
                            authorize()
                            self._target(parent, scratch)
                            os.rmdir(name, dir_fd=parent)
                    finally:
                        os.close(target)
                os.fsync(parent)
                authorize()
                self.engine.durable_json(journal, 'cleaned.json', marker)
                return 'Cancelled' if cancel else 'Cleaned'

    def _remove_prefix(self, record, journal, scratch, marker, authorize, state):
        d = self.d
        project = record['projectId']
        def check_project(fd):
            self.engine.check_project(fd, project)

        with self.engine._verified_payload(record['archive'], record['receiptSha256']) as (receipt, codec, fd, archive):
            if self.engine._scratch_identity(record['archive'], record['receiptSha256'], scratch,
                                             project, fd) != record['binding']:
                self.engine.reject('RESTORE_BINDING_CHANGED')
            check = codec.guard()
            _, files, missing, ordered = codec.private_prefix(
                fd, scratch, archive, check=check, check_project=check_project)
            if state == 'Pending' and len(ordered) != 1:
                self.engine.reject('RESTORE_TARGET_NOT_EMPTY')
            if state == 'Succeeded' and (missing or len(ordered) != len(archive['entries'])
                    or sum(item.st_size for item in files.values()) != archive['totalBytes']):
                self.engine.reject('RESTORE_CONTENT_INVALID')

            # Keep only hashes in the journal. Removing children changes their
            # parent directory timestamps and link counts, but not its identity.
            prefixes = [marker['requestSha256']]
            for path, info in ordered.items():
                identity = [info.st_ino, info.st_mode, info.st_uid, info.st_gid]
                if stat.S_ISREG(info.st_mode):
                    identity.extend([info.st_size, info.st_mtime_ns, info.st_ctime_ns])
                prefixes.append(digest(d, [prefixes[-1], path, identity]))
            authorize()
            count = len(ordered)
            if state == 'Cleaning':
                d.read_json(journal, f'remove-{count}.json', 1024, expected=dict(marker, prefix=prefixes[-1]))
            else:
                self.engine.durable_json(journal, f'remove-{count}.json', dict(marker, prefix=prefixes[-1]))
                self.engine.durable_json(journal, 'cleanup.json', marker)
            for path, info in reversed(ordered.items()):
                check()
                folder = stat.S_ISDIR(info.st_mode)
                base, _, leaf = path.rpartition('/')
                with d.opened(scratch, base or '.', DIR) as parent, d.opened(parent, leaf or '.', DIR if folder else READ) as child:
                    current = os.fstat(child)
                    check_project(child)
                    if (not os.path.samestat(info, current) or current.st_mode != info.st_mode
                            or current.st_uid or current.st_gid or os.listxattr(child)
                            or not folder and d.files.version(current) != d.files.version(info)
                            or folder and os.listdir(child)):
                        self.engine.reject('RESTORE_TARGET_INVALID')
                    authorize()
                    count -= 1
                    self.engine.durable_json(journal, f'remove-{count}.json', dict(marker, prefix=prefixes[count]))
                    if path:
                        authorize()
                        live = os.stat(leaf, dir_fd=parent, follow_symlinks=False)
                        if d.files.version(current) != d.files.version(live):
                            self.engine.reject('RESTORE_TARGET_INVALID')
                        (os.rmdir if folder else os.unlink)(leaf, dir_fd=parent)
                        os.fsync(parent)

    def observe(self, request_sha256):
        self.require('observe')
        with self.locked(self.journal, observe=True) as directory:
            record = self.request(request_sha256)
            if directory is None:
                state = self.state(self.journal, request_sha256, record)
                return 'Running' if state == 'Interrupted' else state
            return self.state(directory, request_sha256, record)

    def run(self, request_sha256, scratch, *, recover=False):
        if type(recover) is not bool:
            self.engine.reject('RESTORE_REQUEST_INVALID')
        action = 'recover' if recover else 'run'
        self.require(action)
        with self.locked(self.journal) as directory:
            record = self.request(request_sha256)
            state = self.state(directory, request_sha256, record)
            if state == 'Succeeded':
                return record['expected']
            if state not in ('Pending', 'Interrupted') or recover != (state == 'Interrupted'):
                self.engine.reject('RESTORE_PHASE_CHANGED')
            marker = dict(schemaVersion=1, taskId=self.task_id, requestSha256=request_sha256)

            started = recover

            def revalidate():
                nonlocal started
                self.require(action)
                self.request(request_sha256)
                if not started:
                    with os.scandir(target) as entries:
                        if next(entries, None) is not None:
                            self.engine.reject('RESTORE_TARGET_NOT_EMPTY')
                    self.engine.durable_json(directory, 'started.json', marker)
                    started = True
                self.d.read_json(directory, 'started.json', 1024, expected=marker)

            with self.locked(scratch) as target, self._claim(record) as parent:
                if parent is not None:
                    self._target(parent, target)
                    self.d.read_json(parent, f".quota-{record['projectId']}.json", 4096, expected=record['claim'])
                result = self.engine.resume_restore(record['archive'], record['receiptSha256'], target,
                    record['projectId'], record['binding'], revalidate=revalidate)
                revalidate()
                if result != record['expected']:
                    self.engine.reject('RESTORE_CONTENT_INVALID')
                self.engine.durable_json(directory, 'completed.json', dict(marker, result=result))
                return result
