#!/usr/bin/env python3
"""Import the approved pytest image and prepare its optional runtime policy."""

import argparse
import contextlib
import importlib.util
import os
from pathlib import Path
import stat
import subprocess
import sys
import uuid

CONFIG_DIR = '/etc/whaledeck'
FRAGMENT = 'development-workspaces-python.env'
IMPORTER = '/usr/local/libexec/whaledeck-development-images.py'
IMAGE = 'whaledeck/python-test@sha256:a10794623a496700504fa58c137b88217d3a79cf35c944628657ae1a224bc1ed'
POLICY = (
    'DevelopmentWorkspaces__Runtimes__python__Version=3.13.18-pytest9.2.0\n'
    f'DevelopmentWorkspaces__Runtimes__python__Image={IMAGE}\n'
).encode('ascii')


def policy_exists(directory):
    try:
        descriptor = os.open(FRAGMENT, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=directory)
    except FileNotFoundError:
        return False
    with os.fdopen(descriptor, 'rb') as stream:
        info = os.fstat(stream.fileno())
        if (info.st_uid != 0 or info.st_nlink != 1 or not stat.S_ISREG(info.st_mode)
                or stat.S_IMODE(info.st_mode) != 0o600 or stream.read(len(POLICY) + 1) != POLICY):
            raise ValueError(f'Existing policy differs from the approved fragment: {CONFIG_DIR}/{FRAGMENT}')
    return True


def publish_policy(directory):
    spec = importlib.util.spec_from_file_location('whaledeck_files', Path(IMPORTER).with_name('whaledeck-files.py'))
    files = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(files)
    candidate = '.python-policy-' + uuid.uuid4().hex
    descriptor = os.open(candidate, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_CLOEXEC, 0o600, dir_fd=directory)
    try:
        with os.fdopen(descriptor, 'wb') as stream:
            stream.write(POLICY)
            stream.flush()
            os.fsync(stream.fileno())
        try:
            files.exchange(directory, candidate, directory, FRAGMENT, 1)
        except FileExistsError:
            if not policy_exists(directory):
                raise
    finally:
        with contextlib.suppress(FileNotFoundError):
            os.unlink(candidate, dir_fd=directory)
        os.fsync(directory)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archive', type=Path, help='whaledeck-python-test.oci.tar from the pinned build')
    args = parser.parse_args()
    if os.geteuid() != 0:
        parser.error('Run this installer as the workstation administrator.')
    os.umask(0o077)
    try:
        directory = os.open(CONFIG_DIR, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
        try:
            info = os.fstat(directory)
            if info.st_uid != 0 or info.st_mode & 0o022:
                raise ValueError('The Whale Deck configuration directory must be writable only by root.')
            policy_exists(directory)
            subprocess.run([sys.executable, '-I', '-B', IMPORTER, '--reference', IMAGE, '--archive', args.archive], check=True)
            if not policy_exists(directory):
                publish_policy(directory)
        finally:
            os.close(directory)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f'Python runtime preparation failed: {error}\n')
    print(f'Python runtime ready for the next standard update: {CONFIG_DIR}/{FRAGMENT}')


if __name__ == '__main__':
    main()
