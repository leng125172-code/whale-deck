#!/usr/bin/env python3
"""Root installer only. Preserve existing data; no caller-selected target."""
import importlib.util
import os
from pathlib import Path
import sys

sys.dont_write_bytecode = True


def load(name):
    path = Path(__file__).resolve().parent / name
    spec = importlib.util.spec_from_file_location('application_install_' + name.replace('-', '_'), path)
    module = importlib.util.module_from_spec(spec); sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def configure(arguments):
    if os.geteuid() != 0 or arguments not in ([], ['--check'], ['--initialize-existing']): raise ValueError()
    policy = load('whaledeck-application-storage.py')
    engine = policy.ApplicationStorage(*(load(name) for name in
        ('whaledeck-files.py', 'whaledeck-file-backups.py', 'whaledeck-storage-paths.py')))
    engine.configure(check=arguments == ['--check'], initialize_existing=arguments == ['--initialize-existing'])


if __name__ == '__main__':
    try:
        configure(sys.argv[1:])
        print('Verified registered application backup storage; existing data preserved.')
    except BaseException:
        print('APPLICATION_BACKUP_STORAGE_REJECTED', file=sys.stderr)
        raise SystemExit(2) from None
