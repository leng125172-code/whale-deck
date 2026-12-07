# .NET runtime for the managed Web IDE

This optional Linux x86-64 image extends pinned code-server 4.146.0 with the .NET SDK 10.0.402 and the MIT-licensed NetCoreDbg 3.2.0 release. Its built-in debugger contribution uses the `whaledeck-dotnet` debug type and runs NetCoreDbg in managed DAP mode. The image includes the original debugger licence. [NetCoreDbg release and assets](https://github.com/Samsung/netcoredbg/releases/tag/3.2.0-1092) · [NetCoreDbg licence](https://github.com/Samsung/netcoredbg/blob/3.2.0-1092/LICENSE)

From the Whale Deck repository root, download the two pinned debugger inputs and build the OCI archive. The builder checks both inputs and the resulting image manifest. Docker Buildx resolves the SDK through the same digest-pinned mirror used for platform builds.

```bash
stage=$(mktemp -d)
mkdir "$stage/input" "$stage/output"
curl -fSL --retry 2 \
  'https://github.com/Samsung/netcoredbg/releases/download/3.2.0-1092/netcoredbg-linux-amd64.tar.gz' \
  -o "$stage/input/netcoredbg.tar.gz"
curl -fSL --retry 2 \
  'https://raw.githubusercontent.com/Samsung/netcoredbg/3.2.0-1092/LICENSE' \
  -o "$stage/input/netcoredbg.LICENSE"
bash deploy/runtime-images/code-server-dotnet/build.sh "$stage/input" "$stage/output"
sudo /usr/local/libexec/whaledeck-development-images.py \
  --reference whaledeck/code-server-dotnet@sha256:3aea9039bf65db1139e30795840422850bc461e50767f1bee927a2f162cb28da \
  --archive "$stage/output/whaledeck-code-server-dotnet.oci.tar"
```

Register the imported image as a `code-server` runtime with version `4.146.0-dotnet10.0.402` in the [development workspace policy](../../install/README.md), then apply that version to the intended workspace. Build the project with portable PDBs, then select **Whale Deck .NET** in the Web IDE's Run and Debug view. For `launch`, set `program` to `/usr/local/bin/dotnet` and pass the compiled DLL as the first item in `args`. For `attach`, set `processId` to the numeric PID of the running .NET process as shown inside the workspace. The adapter and target share the IDE's private PID and network namespaces. [VS Code debugger contributions](https://code.visualstudio.com/api/extension-guides/debugger-extension)

Within the .NET IDE, builds disable the shared Roslyn compiler and MSBuild node reuse by default to leave room for the debugger and the running application under the workspace's task limit.
