"""Run only in a disposable VM with an empty ext4 project-quota scratch filesystem."""
import errno
import json
import os
from pathlib import Path
import signal
import stat
import tempfile
import uuid
from unittest.mock import patch

from validate_development_archives_native import writer
from test_development_storage import files, quota_module as quota, storage


def exercise(root):
    config = dict(projectIdStart=1400000000, projectIdEnd=1400000031)
    proof = dict(restoreTaskId=str(uuid.uuid4()))
    engine = storage.WorkspaceStorage(files, quota=quota)
    scratch = root / 'scratch'
    scratch.mkdir(mode=0o700)
    with engine.absolute(root) as parent, engine.absolute(scratch) as target:
        quota.require_enforcing(target)
        sync = os.fsync
        for before_link in (True, False):
            def interrupt(fd):
                sync(fd)
                if stat.S_ISREG(os.fstat(fd).st_mode) == before_link:
                    os.kill(os.getpid(), signal.SIGKILL)

            pid = os.fork()
            if not pid:
                try:
                    with patch.object(os, 'fsync', interrupt):
                        engine.restore_claim(parent, target, proof, config, prepare=True)
                finally:
                    os._exit(97)
            assert os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1]) == -signal.SIGKILL
            if before_link:
                assert set(root.iterdir()) == {scratch}
        claim_path, = root.glob('.quota-*.json')
        inode = claim_path.stat().st_ino
        claim = engine.restore_claim(parent, target, proof, config, prepare=True)
        assert claim == json.loads(claim_path.read_bytes())
        assert claim_path.stat().st_ino == inode and claim['payloadInode'] == scratch.stat().st_ino
        assert set(root.iterdir()) == {scratch, claim_path}
        project = claim['projectId']
        quota.attach(target, project, 256)
        quota.verify(target, project, 256)
        assert engine.restore_claim(parent, target, proof, config, prepare=False) == claim
        # The private scratch stays root-owned. Only this test subdirectory
        # is accessible to the unprivileged writer via its inherited FD.
        child = scratch / 'writer'
        child.mkdir(mode=0o700)
        os.chown(child, 65534, 65534)
        with engine.absolute(child) as directory:
            quota.verify_identity(directory, project)
            writer(directory, 'allowed', 4096)
            writer(directory, 'limit', 257 * 1024**2, errno.EDQUOT)
        print(json.dumps(dict(project=project, interruptedTwice=True, sameClaim=True, limitMiB=256, denied='EDQUOT')))


if __name__ == '__main__':
    base = Path('/mnt/wd-claim-test')
    assert __debug__ and os.geteuid() == 0 and base.is_mount() and not base.is_symlink()
    device = base.stat().st_dev
    serial = Path(f"/sys/dev/block/{os.major(device)}:{os.minor(device)}/serial")
    assert serial.read_text().strip() == "WD_CLAIM_QA"
    assert {p.name for p in base.iterdir()} <= {'lost+found'}
    with tempfile.TemporaryDirectory(dir=base) as directory:
        exercise(Path(directory))
