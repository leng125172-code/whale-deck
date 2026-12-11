#!/usr/bin/env python3
"""Prepare the fixed Runner cache from an explicit Root installation."""
import importlib.util
import os
from pathlib import Path
import sys

sys.dont_write_bytecode = True


def load(name):
    path = Path(__file__).resolve().parent / ('whaledeck-' + name + '.py')
    spec = importlib.util.spec_from_file_location('cache_install_' + name.replace('-', '_'), path)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module); return module


def configure(arguments):
    if os.geteuid() != 0 or arguments not in ([], ['--check'], ['--initialize-existing']): raise ValueError()
    files, storage, paths = (load(name) for name in ('files', 'development-storage', 'runtime-cache-paths'))
    paths.RuntimeCachePaths(files, storage.WorkspaceStorage(files)).configure(
        check=arguments == ['--check'], initialize_existing=arguments == ['--initialize-existing'])


if __name__ == '__main__':
    try:
        configure(sys.argv[1:]); print('Verified Runner cache storage; existing data preserved.')
    except BaseException:
        print('WORKSPACE_RUNTIME_CACHE_REJECTED', file=sys.stderr); raise SystemExit(2) from None
