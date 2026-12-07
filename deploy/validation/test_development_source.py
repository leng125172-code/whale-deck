import gzip
import importlib.util
import io
import os
from pathlib import Path
import stat
import tarfile
import tempfile
import unittest
import zipfile


def load(name):
    path = Path(__file__).resolve().parents[1] / 'host' / ('whaledeck-' + name + '.py')
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


source = load('development-source')
files = load('files')
archive = load('tree-archive')
storage = load('development-storage')
rootfs = load('development-rootfs')


def zip_bytes(entries, *, compress=zipfile.ZIP_STORED):
    data = io.BytesIO()
    with zipfile.ZipFile(data, 'w', compress) as writer:
        for name, mode, body in entries:
            entry = zipfile.ZipInfo(name)
            entry.create_system = 3
            entry.external_attr = mode << 16
            entry.compress_type = compress
            writer.writestr(entry, body)
    return data.getvalue()


def tar_bytes(entries):
    data = io.BytesIO()
    with tarfile.open(fileobj=data, mode='w', format=tarfile.PAX_FORMAT) as writer:
        for name, kind, mode, body in entries:
            entry = tarfile.TarInfo(name)
            entry.type, entry.mode, entry.size = kind, mode, len(body)
            if kind == tarfile.SYMTYPE or kind == tarfile.LNKTYPE:
                entry.linkname = 'elsewhere'
            writer.addfile(entry, io.BytesIO(body) if kind == tarfile.REGTYPE else None)
    return data.getvalue()


class DevelopmentSourceTests(unittest.TestCase):
    def test_merge_journal_cannot_name_an_original_inode_or_an_unrelated_plan(self):
        service = source.SourceImports(None, None, rootfs, None)
        plan = {'treeInode': 200, 'updateBase': {'inode': 100}}
        marker = {'conflictResolution': source.MERGE_CHOICE, 'treeInode': 300,
                  'planSha256': service.public_plan(plan)['planSha256'],
                  'mergeSha256': 'a' * 64, 'selectionSha256': 'b' * 64, 'contentSha256': 'c' * 64}
        self.assertEqual(marker, service.merge_candidate(marker, plan))
        self.assertIsNone(service.merge_candidate({'conflictResolution': 'retain-and-replace'}, plan))
        for changed in (dict(marker, treeInode=100), dict(marker, treeInode=200),
                        dict(marker, planSha256='0' * 64), dict(marker, selectionSha256='invalid')):
            with self.subTest(changed=changed), self.assertRaisesRegex(source.SourceError, 'RECEIPT_CHANGED'):
                service.merge_candidate(changed, plan)

    def test_merge_keeps_local_subtree_and_deletion_and_uses_other_candidate_paths(self):
        directory = ('Directory',)
        local = ('File', 5, 'a' * 64, True)
        upstream = ('File', 8, 'b' * 64, False)
        before = {'': directory, 'src': directory, 'src/run': local, 'docs': directory,
                  'docs/old': local, 'remove': directory}
        after = {'': directory, 'src': directory, 'src/run': upstream, 'src/new': upstream,
                 'remove': directory, 'remove/upstream': upstream}
        paths = source.merge_paths(files, ['remove/upstream', 'docs/old', 'src'])
        merged, copies = source.merge_rows(files, before, after, paths)
        self.assertEqual({'': directory, 'docs': directory, 'docs/old': local,
                          'src': directory, 'src/run': local, 'remove': directory}, merged)
        self.assertEqual({'src/run', 'docs/old'}, copies)
        self.assertEqual({'contentSha256': source.rows_digest(merged), 'fileCount': 2,
                          'entryCount': 5, 'totalBytes': 10}, source.merge_manifest(merged, 10))
        with self.assertRaisesRegex(source.SourceError, 'MERGE_LIMIT'):
            source.merge_manifest(merged, 9)

    def test_merge_rejects_ambiguous_selection_incompatible_parent_and_protected_descendant(self):
        directory = ('Directory',)
        regular = ('File', 3, 'a' * 64, False)
        for paths in (['src', 'src'], ['src', 'src/file']):
            with self.subTest(paths=paths), self.assertRaisesRegex(source.SourceError, 'MERGE_SELECTION_INVALID'):
                source.merge_paths(files, paths)
        with self.assertRaisesRegex(source.SourceError, 'MERGE_PARENT_CONFLICT'):
            source.merge_rows(files, {'': directory, 'src': directory, 'src/file': regular},
                              {'': directory, 'src': regular}, ['src/file'])
        with self.assertRaisesRegex(source.SourceError, 'PROTECTED_PATH'):
            source.merge_rows(files, {'': directory, 'src': directory, 'src/.env': regular},
                              {'': directory}, ['src'])
        with self.assertRaisesRegex(source.SourceError, 'MERGE_SELECTION_UNCHANGED'):
            source.merge_rows(files, {'': directory}, {'': directory}, ['missing'])

    def test_text_diff_preserves_unicode_crlf_and_missing_final_newline(self):
        result = source.text_diff('原值\r\n共同'.encode(), '新值\r\n共同\r\n'.encode())
        self.assertEqual('text', result['status'])
        self.assertEqual('--- current\n+++ candidate\n@@ -1,2 +1,2 @@\n'
                         '-原值\r\n-共同\n\\ No newline at end of file\n+新值\r\n+共同\r\n',
                         result['patch'])
        self.assertEqual({'status': 'text', 'patch': ''}, source.text_diff(b'same\n', b'same\n'))

    def test_text_diff_refuses_binary_credentials_and_oversized_output(self):
        for before, after, status in [
            (b'abc\x00def', b'normal', 'binary'),
            (b'\xff', b'normal', 'binary'),
            ('control\u202e'.encode(), b'normal', 'binary'),
            (b'normal', b'-----BEGIN OPENSSH PRIVATE KEY-----', 'protected'),
            (b'a\n' * (source.TEXT_DIFF_LINE_LIMIT + 1), b'normal', 'tooLarge'),
            (b'"' * source.TEXT_DIFF_FILE_BYTES, b'x' * source.TEXT_DIFF_FILE_BYTES, 'tooLarge'),
        ]:
            with self.subTest(status=status):
                self.assertEqual({'status': status}, source.text_diff(before, after))

    def test_diff_pages_compare_files_and_directories_without_exposing_private_paths(self):
        directory = ('Directory',)
        old = ('File', 12, 'a' * 64, False)
        new = ('File', 18, 'b' * 64, True)
        before = {'': directory, '.env': old, 'd': directory, 'd/old': old,
                  'same': old, 'z': old, 'token/glpat-' + 'x' * 20: old}
        after = {'': directory, 'a': new, 'd': new, 'same': old, 'z': new}
        first, counts = source.diff_page(files, before, after, 0, 2)
        self.assertEqual({'addedEntries': 1, 'removedEntries': 3, 'changedEntries': 2}, counts)
        self.assertEqual((4, 2, 2), (first['visibleEntries'], first['redactedEntries'], first['nextOffset']))
        self.assertEqual([
            {'path': 'a', 'change': 'added', 'before': None,
             'after': {'kind': 'File', 'sizeBytes': 18, 'executable': True}},
            {'path': 'd', 'change': 'changed', 'before': {'kind': 'Directory'},
             'after': {'kind': 'File', 'sizeBytes': 18, 'executable': True}},
        ], first['entries'])
        second, _ = source.diff_page(files, before, after, first['nextOffset'], 2)
        self.assertEqual(['d/old', 'z'], [entry['path'] for entry in second['entries']])
        self.assertIsNone(second['nextOffset'])
        self.assertEqual([], source.diff_page(files, before, after, 4, 2)[0]['entries'])
        with self.assertRaisesRegex(source.SourceError, 'DIFF_CURSOR_INVALID'):
            source.diff_page(files, before, after, 5, 2)

    def test_diff_page_byte_budget_retains_a_contiguous_cursor(self):
        old = ('File', 12, 'a' * 64, False)
        paths = [('/'.join(['"' * 248] * 16)) + '/' + f'{index:02}' for index in range(10)]
        before = dict.fromkeys(paths, old)
        first, _ = source.diff_page(files, before, {}, 0, source.DIFF_PAGE_LIMIT)
        self.assertGreater(first['nextOffset'], 0)
        self.assertLess(first['nextOffset'], len(paths))
        second, _ = source.diff_page(files, before, {}, first['nextOffset'], source.DIFF_PAGE_LIMIT)
        self.assertEqual(paths, [entry['path'] for entry in first['entries'] + second['entries']])

    def extract(self, body, fmt, output, maximum=source.MAX_EXPANDED):
        root = os.open(output, source.DIR)
        try:
            tree = source.SourceTree(files, root, os.geteuid(), len(body), maximum, lambda: None)
            with tempfile.NamedTemporaryFile() as staged:
                staged.write(body)
                staged.flush()
                if fmt == 'zip':
                    source.extract_zip(staged.fileno(), len(body), tree)
                else:
                    source.extract_tar(archive, staged.fileno(), fmt, tree, maximum)
                return tree.finish()
        finally:
            os.close(root)

    def test_normalizes_zip_tar_and_gzip_to_same_content_identity(self):
        body = b'print("example")\n'
        variants = {
            'zip': zip_bytes([('src/main.py', stat.S_IFREG | 0o7777, body), ('empty/', stat.S_IFDIR, b'')]),
            'tar': tar_bytes([('./src/main.py', tarfile.REGTYPE, 0o775, body), ('empty', tarfile.DIRTYPE, 0o755, b'')]),
        }
        variants['tar.gz'] = gzip.compress(variants['tar'])
        hashes = set()
        for fmt, content in variants.items():
            with self.subTest(format=fmt), tempfile.TemporaryDirectory() as directory:
                result = self.extract(content, fmt, directory)
                hashes.add(result['contentSha256'])
                self.assertEqual((1, len(body)), (result['fileCount'], result['totalBytes']))
                self.assertEqual(body, (Path(directory) / 'src/main.py').read_bytes())
                self.assertEqual(0o700, (Path(directory) / 'src/main.py').stat().st_mode & 0o7777)
                self.assertEqual(0o700, (Path(directory) / 'empty').stat().st_mode & 0o7777)
        self.assertEqual(1, len(hashes))

    def test_paths_special_members_and_credential_signatures_are_rejected(self):
        for name in ('../escape', '/outside', 'C:/Windows', 'directory\\file', '.git/config', 'src/.env', 'src/id_ed25519'):
            with self.subTest(name=name), tempfile.TemporaryDirectory() as directory:
                body = zip_bytes([(name, stat.S_IFREG | 0o600, b'hello')])
                with self.assertRaises(source.SourceError):
                    self.extract(body, 'zip', directory)
        cases = [
            ('zip', zip_bytes([('linked', stat.S_IFLNK | 0o777, b'outside')])),
            ('tar', tar_bytes([('linked', tarfile.LNKTYPE, 0o777, b'')])),
            ('tar', tar_bytes([('special', tarfile.FIFOTYPE, 0o600, b'')])),
            ('zip', zip_bytes([('.env.example', stat.S_IFREG | 0o600,
                b'x' * (source.BLOCK - 8) + b'-----BEGIN OPENSSH PRIVATE KEY-----')])),
        ]
        for fmt, body in cases:
            with self.subTest(fmt=fmt), tempfile.TemporaryDirectory() as directory:
                with self.assertRaises((source.SourceError, files.Rejected)):
                    self.extract(body, fmt, directory)

    def test_accepts_only_leading_git_commit_comments_for_source_imports(self):
        entries = [('src/main.py', tarfile.REGTYPE, 0o600, b'print(42)\n')]
        plain = tar_bytes(entries)

        def global_header(payload):
            header = tarfile.TarInfo('pax_global_header')
            header.type = tarfile.XGLTYPE
            header.size = len(payload)
            return header.tobuf(format=tarfile.USTAR_FORMAT) + payload + bytes(-len(payload) % tarfile.BLOCKSIZE)

        with tempfile.TemporaryDirectory() as directory:
            expected = self.extract(plain, 'tar', directory)
        for length, fmt in ((40, 'tar'), (64, 'tar.gz')):
            with self.subTest(length=length, format=fmt), tempfile.TemporaryDirectory() as directory:
                decorated = global_header(f'{12 + length} comment='.encode() + b'ab' * (length // 2) + b'\n') + plain
                data = gzip.compress(decorated) if fmt == 'tar.gz' else decorated
                self.assertEqual(expected, self.extract(data, fmt, directory))
                with tempfile.NamedTemporaryFile() as staged:
                    staged.write(data)
                    staged.flush()
                    with self.assertRaisesRegex(files.Rejected, 'FILES_ARCHIVE_SPECIAL_OBJECT'):
                        archive.TreeArchive(files, None).inspect(staged.fileno(), fmt)
        comment = b'52 comment=' + b'a' * 40 + b'\n'
        leading = global_header(comment)
        for decorated in (global_header(b'52 comment=' + b'n' * 40 + b'\n') + plain,
                          global_header(comment + b'17 path=override\n') + plain,
                          plain[:1024] + leading + plain[1024:], leading + leading + plain):
            with self.subTest(archive_length=len(decorated)), tempfile.TemporaryDirectory() as directory:
                with self.assertRaisesRegex(source.SourceError, 'WORKSPACE_SOURCE_TAR_INVALID'):
                    self.extract(decorated, 'tar', directory)

    def test_entry_size_expansion_limit_and_trailing_zip_bytes(self):
        sparse = b'0' * (1024 * 1024)
        cases = [
            ('zip', zip_bytes([('packed', stat.S_IFREG | 0o600, sparse)], compress=zipfile.ZIP_DEFLATED), source.MAX_EXPANDED),
            ('tar.gz', gzip.compress(tar_bytes([('packed', tarfile.REGTYPE, 0o600, sparse)])), source.MAX_EXPANDED),
            ('zip', zip_bytes([('large', stat.S_IFREG | 0o600, b'abc')]), 2),
            ('zip', zip_bytes([('large', stat.S_IFREG | 0o600, b'abc')]) + b'trailing', source.MAX_EXPANDED),
        ]
        for fmt, body, limit in cases:
            with self.subTest(fmt=fmt), tempfile.TemporaryDirectory() as directory:
                with self.assertRaises(source.SourceError):
                    self.extract(body, fmt, directory, limit)

    def test_work_manifest_matches_original_and_flags_local_changes(self):
        original = tar_bytes([('src/main.py', tarfile.REGTYPE, 0o775, b'original')])
        with tempfile.TemporaryDirectory() as directory:
            result = self.extract(original, 'tar', directory)
            path = Path(directory) / 'src/main.py'
            driver = storage.WorkspaceStorage(files)
            with driver.absolute(directory) as fd:
                content, fingerprint, normalized, _ = source.work_manifest(driver, fd, os.geteuid(), lambda: None)
                self.assertEqual(result['contentSha256'], content)
                self.assertTrue(normalized)
                path.chmod(0o750)
                changed, second, normalized, _ = source.work_manifest(driver, fd, os.geteuid(), lambda: None)
                self.assertEqual(content, changed)
                self.assertNotEqual(fingerprint, second)
                self.assertFalse(normalized)
                path.write_bytes(b'modified')
                self.assertNotEqual(content, source.work_manifest(driver, fd, os.geteuid(), lambda: None)[0])
                (Path(directory) / 'link').symlink_to('/etc/passwd')
                with self.assertRaisesRegex(source.SourceError, 'WORK_UNSUPPORTED'):
                    source.work_manifest(driver, fd, os.geteuid(), lambda: None)

    def test_previous_tar_preserves_approved_content_and_refuses_late_changes(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            original = b'a' * source.BLOCK + b'tail'
            script = root / '脚本'
            script.write_bytes(original)
            script.chmod(0o700)
            (root / 'empty').mkdir()
            (root / 'zero').touch()
            driver = storage.WorkspaceStorage(files)
            with driver.absolute(directory) as fd:
                blocks = {}
                _, _, _, rows = source.work_manifest(driver, fd, os.geteuid(), lambda: None,
                                                      export_blocks=blocks)
                result = io.BytesIO()
                source.write_previous_tar(driver, fd, rows, blocks, result, lambda: None)
                with tarfile.open(fileobj=io.BytesIO(result.getvalue())) as downloaded:
                    self.assertEqual({'脚本', 'empty', 'zero'}, set(downloaded.getnames()))
                    self.assertEqual(original, downloaded.extractfile('脚本').read())
                    self.assertEqual(0o700, downloaded.getmember('脚本').mode)
                    self.assertTrue(downloaded.getmember('empty').isdir())
                    self.assertEqual(b'', downloaded.extractfile('zero').read())
                script.write_bytes(original[:-4] + b'late')
                rejected = io.BytesIO()
                with self.assertRaisesRegex(source.SourceError, 'WORK_CHANGED'):
                    source.write_previous_tar(driver, fd, rows, blocks, rejected, lambda: None)
                self.assertNotIn(b'late', rejected.getvalue())

    def test_previous_tar_refuses_protected_paths_and_split_credential_signatures(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            driver = storage.WorkspaceStorage(files)
            with driver.absolute(directory) as fd:
                protected = root / '.env'
                protected.touch()
                with self.assertRaisesRegex(source.SourceError, 'PROTECTED_PATH'):
                    source.work_manifest(driver, fd, os.geteuid(), lambda: None, export_blocks={})
                protected.unlink()
                (root / 'config.txt').write_bytes(
                    b'x' * (source.BLOCK - 5) + b'-----BEGIN OPENSSH PRIVATE KEY-----')
                with self.assertRaisesRegex(source.SourceError, 'CREDENTIAL_CONTENT'):
                    source.work_manifest(driver, fd, os.geteuid(), lambda: None, export_blocks={})


if __name__ == '__main__':
    unittest.main()
