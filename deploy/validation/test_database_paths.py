"""Root FD I/O against explicit synthetic mount facts; real services run separately."""
import importlib.util
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import test_portable_file_backups as portable
import test_file_backups as legacy

SPEC=importlib.util.spec_from_file_location('database_paths_test',Path(__file__).resolve().parents[1]/'host/whaledeck-database-paths.py')
M=importlib.util.module_from_spec(SPEC);SPEC.loader.exec_module(M)


@unittest.skipUnless(os.geteuid()==0,'requires actual Root metadata and directory semantics')
class RegisteredDatabasePathsTests(unittest.TestCase):
    def setUp(self):
        self.fixture=portable.PortableFileBackupTests();self.fixture.setUp();self.addCleanup(self.fixture.tearDown)
        self.engine=M.DatabasePaths(portable.F,portable.B,portable.STORAGE);self.engine.reader=self.fixture.reader
        for name,value in [('DATABASE_CONFIGURATION',self.fixture.disk/'registration-present'),('DATABASE_HELPER',self.fixture.disk/'unused-helper')]:
            p=patch.object(M,name,value);p.start();self.addCleanup(p.stop)

    def test_actual_registered_root_usage_is_readonly_and_preserves_directory_metadata(self):
        root=self.fixture.backup;before=(root.stat().st_ino,root.stat().st_mtime_ns,list(root.iterdir()))
        self.assertEqual(str(root),self.engine.backup_root());self.assertTrue(0<=self.engine.usage()<=100)
        self.assertEqual(before,(root.stat().st_ino,root.stat().st_mtime_ns,list(root.iterdir())))

    def test_missing_and_replaced_namespace_refuse_without_recreating_or_adopting(self):
        root=self.fixture.backup;retained=root.with_name('held');root.rename(retained)
        with self.assertRaises(OSError):self.engine.usage()
        self.assertFalse(root.exists());root.mkdir()
        with self.assertRaises(ValueError):self.engine.backup_root()
        self.assertEqual([],list(root.iterdir()))

    def test_wrong_uuid_and_wrong_bind_subtree_refuse_before_capacity_read(self):
        record=self.fixture.fixture.udev_record;original=record.read_bytes()
        record.write_text('E:ID_FS_UUID=foreign\nE:ID_FS_USAGE=filesystem\n')
        with patch.object(M.os,'fstatvfs',side_effect=AssertionError('attestation must precede capacity')),self.assertRaises(ValueError):
            self.engine.usage()
        record.write_bytes(original);mount=self.fixture.fixture.mountinfo;mount.write_text(mount.read_text().replace(' / ',' /foreign ',1))
        with self.assertRaises(ValueError):self.engine.backup_root()

    def test_lost_policy_with_retained_helper_or_dangling_policy_never_selects_legacy(self):
        configuration=M.DATABASE_CONFIGURATION;configuration.unlink()
        for dangling in [False,True]:
            if dangling:configuration.symlink_to(configuration.with_name('absent'))
            else:M.DATABASE_HELPER.touch()
            with patch.object(self.engine.reader,'profile',side_effect=portable.F.Rejected('FILES_BACKUP_CONFIGURATION_INVALID')), \
                 patch.object(portable.B.FileBackups,'configuration',side_effect=AssertionError('no legacy fallback')):
                with self.assertRaises(ValueError):self.engine.usage()
            if dangling:configuration.unlink()
            else:M.DATABASE_HELPER.unlink()

    def test_diagnostics_reports_actual_two_domains_without_creating_any_children(self):
        runtime=self.fixture.disk/'runtime.v1';runtime.mkdir()
        value=self.fixture.profile;value['runtimeRoot']=str(runtime);value['runtime']=dict(value['backup']);value['namespaceInodes']['runtime']=runtime.stat().st_ino
        result=self.engine.diagnostics()['storage']
        self.assertEqual(['runtime','backup'],[r['domain'] for r in result])
        self.assertEqual([str(runtime),str(self.fixture.backup)],[r['path'] for r in result])
        self.assertTrue(all(r['mode']=='local-retention' and r['totalBytes']>0 for r in result));self.assertEqual([],list(runtime.iterdir()))

    def test_root_cli_rejects_path_override_before_loading_any_modules(self):
        with patch.object(M.sys,'argv',['helper','usage','/unapproved/path']),patch.object(M,'installed',side_effect=AssertionError('no module load')):
            with self.assertRaises(ValueError):M.main()


@unittest.skipUnless(os.geteuid()==0,'requires actual Root private policy and user-owned legacy directory')
class LegacyDatabasePathsTests(unittest.TestCase):
    def setUp(self):
        self.fixture=legacy.FileBackupTests();self.fixture.setUp();self.addCleanup(self.fixture.tearDown)
        temporary=tempfile.TemporaryDirectory();self.addCleanup(temporary.cleanup);metadata=Path(temporary.name)/'policy.json'
        self.fixture.policy['targetRelative']='whaledeck/file-backups';metadata.write_text(json.dumps(self.fixture.policy));metadata.chmod(0o600)
        for module,name,value in [(legacy.backups,'CONFIGURATION',str(metadata)),(M,'LEGACY_ROOT',self.fixture.disk),
                                 (M,'DATABASE_CONFIGURATION',Path(temporary.name)/'absent-config'),(M,'DATABASE_HELPER',Path(temporary.name)/'absent-helper')]:
            p=patch.object(module,name,value);p.start();self.addCleanup(p.stop)
        self.engine=M.DatabasePaths(legacy.driver,legacy.backups,portable.STORAGE)

    def test_user_owned_0775_legacy_parent_is_preserved_after_actual_hdd_attestation(self):
        root=self.fixture.disk;os.chown(root,12345,12345);root.chmod(0o775);before=root.stat()
        self.assertEqual(str(root),self.engine.backup_root());self.assertTrue(0<=self.engine.usage()<=100)
        after=root.stat();self.assertEqual((before.st_uid,before.st_gid,before.st_mode,before.st_ino),(after.st_uid,after.st_gid,after.st_mode,after.st_ino))
        self.assertFalse((root/'whaledeck').exists())

    def test_legacy_requires_original_physical_policy_and_refuses_foreign_uuid(self):
        self.fixture.rotational.write_bytes(b'0\n')
        with self.assertRaises(ValueError):self.engine.usage()
        self.fixture.rotational.write_bytes(b'1\n');self.fixture.udev_record.write_text('E:ID_FS_UUID=foreign\nE:ID_FS_USAGE=filesystem\n')
        with self.assertRaises(ValueError):self.engine.usage()


if __name__=='__main__':unittest.main()
