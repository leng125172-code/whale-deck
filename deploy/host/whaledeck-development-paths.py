#!/usr/bin/env python3
"""Fixed registered backing locations for reserved development images.

Only the explicit Root provisioner prepares directories. Runtime readers attest
the registered namespace and pinned image directory without creating anything.
"""
import importlib.util
import os
from pathlib import Path

FACTS = {'domain', 'mode', 'mountPoint', 'filesystemUuid', 'namespaceRoot', 'namespaceInode'}


class DevelopmentPaths:
    def __init__(self, driver, reader=None):
        self.d = driver
        if reader is None:
            path = Path(__file__).with_name('whaledeck-storage-paths.py')
            spec = importlib.util.spec_from_file_location('development_storage_paths', path)
            module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
            reader = module.StoragePaths(driver.files)
        self.s = reader

    def require(self, value):
        if not value: self.d.reject('REGISTERED_BACKING_MISMATCH')

    def facts(self, domain):
        self.require(domain in ('runtime', 'backup'))
        profile = self.s.profile()
        root = profile[domain + 'Root']
        child = root + '/whaledeck'
        for protected in (str(self.d.files.BASE).rstrip('/'), '/var/lib/whaledeck-development',
                          '/var/lib/whaledeck-development-disks'):
            self.require(not (child == protected or child.startswith(protected + '/') or protected.startswith(child + '/')))
        return dict(domain=domain, mode=profile['mode'], mountPoint=profile[domain]['mountPoint'],
                    filesystemUuid=profile[domain]['filesystemUuid'], namespaceRoot=root,
                    namespaceInode=profile['namespaceInodes'][domain])

    def validate(self, value, *, pinned=False, domain=None):
        self.require(isinstance(value, dict) and set(value) == FACTS | ({'imageDirectoryInode'} if pinned else set()))
        self.require(domain is None or value['domain'] == domain)
        expected = self.facts(value['domain'])
        self.require(all(type(value[k]) is type(v) and value[k] == v for k, v in expected.items()))
        if pinned: self.require(type(value['imageDirectoryInode']) is int and value['imageDirectoryInode'] > 0)
        return expected

    def locations(self, domain):
        root = Path(self.facts(domain)['namespaceRoot']) / 'whaledeck'
        return root / 'development-disks', root / 'development-mount'

    def attest(self, descriptor, value, *, pinned=False, read_only=True):
        self.validate(value, pinned=pinned)
        directory, _ = self.locations(value['domain'])
        self.d.directory(descriptor, private=True)
        self.require(os.readlink('/proc/self/fd/' + str(descriptor)) == str(directory))
        self.s.attest(value['domain'], descriptor, root=str(directory),
                      inode=value.get('imageDirectoryInode'), read_only=read_only)

    def prepare(self):
        self.require(os.geteuid() == 0)
        for domain in ('runtime', 'backup'):
            self.facts(domain)
            with self.s.namespace(domain) as (_, namespace):
                self.s.attest(domain, namespace)
                descriptors = []
                try:
                    made = False
                    try: os.mkdir('whaledeck', 0o755, dir_fd=namespace); made = True
                    except FileExistsError: pass
                    parent = self.d.files.open_at(namespace, 'whaledeck', os.O_RDONLY | os.O_DIRECTORY)
                    descriptors.append(parent)
                    if made: os.fchmod(parent, 0o755); os.fsync(parent); os.fsync(namespace)
                    self.d.directory(parent)
                    for name in ('development-disks', 'development-mount'):
                        made = False
                        try: os.mkdir(name, 0o700, dir_fd=parent); made = True
                        except FileExistsError: pass
                        fd = self.d.files.open_at(parent, name, os.O_RDONLY | os.O_DIRECTORY)
                        descriptors.append(fd)
                        if made: os.fchmod(fd, 0o700); os.fsync(fd); os.fsync(parent)
                        self.d.directory(fd, private=True)
                    self.s.attest(domain, namespace)
                finally:
                    for fd in reversed(descriptors): os.close(fd)

    def reserve(self, plan, *, pending=()):
        # Legacy reserves lived on distinct filesystems. When registered roots
        # share one filesystem, account for both images and both outer reserves
        # together. Already reserved images must not be charged twice on retry.
        groups = {}
        for key, spec in plan.items():
            backing = spec['registeredBacking']; self.validate(backing)
            directory, _ = self.locations(backing['domain'])
            with self.d.absolute(directory) as descriptor:
                self.attest(descriptor, backing, read_only=False)
                device = os.fstat(descriptor).st_dev
                available = os.fstatvfs(descriptor)
                free = available.f_bavail * available.f_frsize
            group = groups.setdefault(device, [free, 0])
            group[0] = min(group[0], free)
            group[1] += (0 if key in pending else spec['sizeBytes']) + (64 if key == 'runtime' else 8) * 1024**3
        self.require(all(free >= needed for free, needed in groups.values()))
