# Python runtime for the managed Web IDE

The optional Linux x86-64 image extends pinned code-server 4.146.0 with CPython 3.13.18, the Python extension 2026.10.0 and the Python Debugger extension 2026.6.0, which contains debugpy 1.8.20. The two extension packages include their MIT licences and third-party notices. [CPython distribution](https://github.com/astral-sh/python-build-standalone/releases/tag/20261201) · [Python extension](https://open-vsx.org/extension/ms-python/python/2026.10.0) · [Python Debugger extension](https://open-vsx.org/extension/ms-python/debugpy/2026.6.0)

Download the pinned inputs from their publishers, then build with Docker Buildx. Run these commands from the Whale Deck repository root. The builder checks all three SHA-256 hashes and verifies the exported OCI manifest digest. It uses `unzip`, `jq`, `sha256sum` and `tar` on the build machine.

```bash
stage=$(mktemp -d)
mkdir "$stage/input" "$stage/output"
curl -fSL --retry 2 \
  'https://github.com/astral-sh/python-build-standalone/releases/download/20261201/cpython-3.13.18%2B20261201-x86_64-unknown-linux-gnu-install_only_stripped.tar.gz' \
  -o "$stage/input/cpython.tar.gz"
curl -fSL --retry 2 \
  'https://open-vsx.org/api/ms-python/python/linux-x64/2026.10.0/file/ms-python.python-2026.10.0@linux-x64.vsix' \
  -o "$stage/input/python.vsix"
curl -fSL --retry 2 \
  'https://open-vsx.org/api/ms-python/debugpy/linux-x64/2026.6.0/file/ms-python.debugpy-2026.6.0@linux-x64.vsix' \
  -o "$stage/input/debugpy.vsix"
bash deploy/runtime-images/code-server-python/build.sh "$stage/input" "$stage/output"
sudo /usr/local/libexec/whaledeck-development-images.py \
  --reference whaledeck/code-server-python@sha256:a11b7a72ac9ab85c844d04bab1aa9dff8467d1ad2236cb78216e90c0c6802ae8 \
  --archive "$stage/output/whaledeck-code-server-python.oci.tar"
```

Register the imported image as a `code-server` runtime with version `4.146.0-python3.13.18` in the [development workspace policy](../../install/README.md). Apply the version to the intended workspace through its environment configuration. Source launch configurations can select `/usr/local/bin/python3` and the `debugpy` debug type. For an attach configuration, start debugpy on the IDE workload's loopback interface and use the matching port in the workspace. The IDE runner uses its private network namespace and parent cgroup for both the target and adapter.
