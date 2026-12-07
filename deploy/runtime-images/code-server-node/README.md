# Node.js Web IDE runtime

This Linux x86-64 image extends pinned code-server 4.146.0 with Microsoft's standalone JavaScript Debugger 1.140.1. The runtime uses the same Node.js 24.22.1 binary as code-server and exposes it as `/usr/local/bin/node` inside the workload. The debugger distribution includes its MIT licence. [Debugger release](https://github.com/microsoft/vscode-js-debug/releases/tag/v1.140.1)

Obtain the release archive and build the image from the repository root. The recipe verifies the archive SHA-256 and builds offline from the pinned base.

```bash
mkdir -p /tmp/whaledeck-node-input /tmp/whaledeck-node-output
curl -fL 'https://github.com/microsoft/vscode-js-debug/releases/download/v1.140.1/js-debug-dap-v1.140.1.tar.gz' \
  -o /tmp/whaledeck-node-input/js-debug-dap-v1.140.1.tar.gz
bash deploy/runtime-images/code-server-node/build.sh /tmp/whaledeck-node-input /tmp/whaledeck-node-output
```

Use the host's existing offline image import workflow. Set the following values in the API and Worker development workspace policy and assign the `code-server` runtime to the intended workspace.

```dotenv
DevelopmentWorkspaces__Runtimes__code-server__Version=4.146.0-node24.22.1
DevelopmentWorkspaces__Runtimes__code-server__Image=whaledeck/code-server-node@sha256:b983699e50e3dfb70a9a69202a257f9729c13c45d1fadeb790b4f5da99796b17
```

The desktop bridge opens a private Unix socket to js-debug inside the workload. Inspector attach uses the workload's IPv4 loopback. The same HTTPS pairing remains the desktop entry point. [Desktop setup and commands](../../local-ide/vscode/README.md) · [Workspace image import](../../../docs/qa/DEVELOPMENT_WORKSPACE_IDE_INGRESS.md)
