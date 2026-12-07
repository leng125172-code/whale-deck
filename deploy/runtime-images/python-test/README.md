# Python workspace test runtime

The Linux x86-64 task image uses CPython 3.13.18, pytest 9.2.0, pytest-cov 7.1.0 and coverage.py 7.18.0. The build uses a pinned Ubuntu base, the same CPython archive as the managed Python IDE and a hash-locked wheel set. [CPython distribution](https://github.com/astral-sh/python-build-standalone/releases/tag/20261201) · [pytest release](https://pypi.org/project/pytest/9.2.0/) · [pytest-cov release](https://pypi.org/project/pytest-cov/7.1.0/) · [coverage.py release](https://pypi.org/project/coverage/7.18.0/)

Put the verified archive from the [Python IDE build](../code-server-python/README.md) at `INPUT_DIRECTORY/cpython.tar.gz`. On a Linux x86-64 machine using CPython 3.13, download the pinned wheels to `INPUT_DIRECTORY/wheels`.

```bash
mkdir -p "$input_dir/wheels" "$output_dir"
python3.13 -m pip --isolated download --index-url https://pypi.org/simple \
  --only-binary=:all: --require-hashes \
  -r deploy/runtime-images/python-test/requirements.txt --dest "$input_dir/wheels"
bash deploy/runtime-images/python-test/build.sh "$input_dir" "$output_dir"
```

Import `whaledeck-python-test.oci.tar` using the [development image importer](../../install/README.md) and register the pinned task runtime.

```text
DevelopmentWorkspaces__Runtimes__python__Version=3.13.18-pytest9.2.0
DevelopmentWorkspaces__Runtimes__python__Image=whaledeck/python-test@sha256:a10794623a496700504fa58c137b88217d3a79cf35c944628657ae1a224bc1ed
```

Select `python` when registering the intended workspace. Agent 1.92 and later can run its pytest task and collect a JUnit report and a Cobertura line and branch report. The task runs from the workspace root under the existing CPU, memory, deadline and network limits. Project dependencies must be present in the workspace or in an approved pinned image. Pytest discovery uses the workspace contents and its normal test configuration.
