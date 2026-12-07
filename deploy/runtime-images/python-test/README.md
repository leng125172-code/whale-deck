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

From the checked-out release on the workstation, run the installer as its administrator.

```bash
sudo python3 -I -B deploy/runtime-images/python-test/install.py "$output_dir/whaledeck-python-test.oci.tar"
```

The installer verifies and imports the pinned image through the existing development image cache. It then writes `/etc/whaledeck/development-workspaces-python.env` with owner root and mode `0600`. It accepts a repeat of the same policy and reports conflicting copies of that file. The standard platform update applies this optional file to API and Worker. Explicit runtime settings in the main `development-workspaces.env` file take precedence.

Select `python` when registering the intended workspace. Agent 1.92 and later can run its pytest task and collect a JUnit report and a Cobertura line and branch report. The task runs from the workspace root under the existing CPU, memory, deadline and network limits. Project dependencies must be present in the workspace or in an approved pinned image. Pytest discovery uses the workspace contents and its normal test configuration.
