"""Real Root FDs/reservations and a synthetic ext4 header; not a mount proof."""
import hashlib
import json
import os
from pathlib import Path
import unittest
import uuid
from unittest.mock import patch
import test_development_paths as fixture
from test_application_storage import load

M = load('whaledeck-development-backing-check.py')


@unittest.skipUnless(os.geteuid() == 0, 'requires actual Root metadata and file reservation')
class DevelopmentBackingCheckTests(unittest.TestCase):
    def setUp(self):
        self.fixture = fixture.DevelopmentPathsTests(); self.fixture.setUp()
        self.addCleanup(self.fixture.doCleanups)
        self.d, self.paths = self.fixture.driver, self.fixture.paths
        self.paths.prepare(); self.layout = self.fixture.control/'layout.json'
        item = patch.object(M, 'LAYOUT', self.layout); item.start(); self.addCleanup(item.stop)
        specs, images = {}, {}
        for key, domain in [('runtime','runtime'),('archive','backup')]:
            directory, target = self.paths.locations(domain)
            image = directory/(key+'.ext4'); token = uuid.uuid4()
            fd = os.open(image,os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o600)
            try:
                os.posix_fallocate(fd,0,1024**3)
                os.pwrite(fd,b'\x53\xef',1024+56);os.pwrite(fd,token.bytes,1024+104);os.fsync(fd)
            finally:os.close(fd)
            facts=self.paths.facts(domain); info=image.stat()
            specs[key]=dict(target=str(target),sizeBytes=1024**3,original=dict(device=f'{os.major(info.st_dev)}:{os.minor(info.st_dev)}',inode=target.stat().st_ino),
                            image=str(image),filesystemUuid=facts['filesystemUuid'],registeredBacking=facts)
            images[key]=dict(inode=info.st_ino,uuid=str(token),phase='formatted',directoryInode=directory.stat().st_ino)
        self.record=dict(schemaVersion=2,phase='planned',plan=specs,images=images,
                         planSha256=hashlib.sha256(self.d.canonical(specs)).hexdigest())
        self.layout.write_bytes(self.d.canonical(self.record));self.layout.chmod(0o600)

    def test_both_formatted_backings_pass_without_changing_images_or_journal(self):
        before=self.layout.read_bytes(),self.layout.stat().st_ino,self.layout.stat().st_mtime_ns
        for key in ['runtime','archive']:M.check(self.d,key)
        self.assertEqual(before,(self.layout.read_bytes(),self.layout.stat().st_ino,self.layout.stat().st_mtime_ns))

    def test_missing_target_is_refused_before_mountpoint_creation(self):
        _,target=self.paths.locations('runtime');retained=target.with_name('retained-mount');target.rename(retained)
        with self.assertRaises((OSError,fixture.F.Rejected)):M.check(self.d,'runtime')
        self.assertFalse(target.exists())

    def test_mount_readiness_cannot_accept_an_unmounted_placeholder(self):
        with self.assertRaises(fixture.F.Rejected):M.check(self.d,'runtime',mounted_required=True)

    def test_wrong_image_uuid_or_unreserved_image_is_refused(self):
        image=Path(self.record['plan']['runtime']['image']);fd=os.open(image,os.O_WRONLY)
        try:os.pwrite(fd,uuid.uuid4().bytes,1024+104)
        finally:os.close(fd)
        with self.assertRaises(fixture.F.Rejected):M.check(self.d,'runtime')
        with image.open('wb') as stream:stream.truncate(1024**3)
        self.assertLess(image.stat().st_blocks*512,image.stat().st_size)
        with self.assertRaises(fixture.F.Rejected):M.check(self.d,'runtime')

    def test_replaced_directory_and_nonprivate_journal_are_not_adopted(self):
        self.layout.chmod(0o644)
        with self.assertRaises(fixture.F.Rejected):M.check(self.d,'runtime')
        self.layout.chmod(0o600);directory,_=self.paths.locations('runtime');directory.rename(directory.with_name('retained-images'));directory.mkdir(mode=0o700)
        with self.assertRaises(fixture.F.Rejected):M.check(self.d,'runtime')
        self.assertEqual([],list(directory.iterdir()))


if __name__=='__main__':unittest.main()
