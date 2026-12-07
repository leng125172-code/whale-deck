# Whale Deck Workspace for VS Code

Browse and edit your authorized Whale Deck workspace files in desktop VS Code using the original workspace tree. Enable the workstation's managed Web IDE and its HTTPS Gateway first. Start the Web IDE run and execute `whaledeck-local-ide` in its terminal.

In desktop VS Code run **Whale Deck: Connect to workspace**. Under **本地 IDE** on the Whale Deck run page, paste the copied challenge, generate a pairing, and paste the pairing information into VS Code within 30 seconds. The **Whale Deck Workspace** panel in Explorer shows the remote tree. To end the session, run **Whale Deck: Disconnect workspace**. The connection also expires when the workspace run ends or the login loses access.

Build and install a local extension package from this directory with the following commands.

```bash
python3 ../build-vsix.py
code --install-extension workspace-desktop-0.7.0.vsix
```

The extension opens regular files up to 512 KiB. It checks the revision read from the remote tree before saving and reports conflicts. Choose **Whale Deck: Refresh workspace files** to refresh Explorer after changes in the Web IDE. Use the Web IDE for directory renaming and deletion.

## Run and view workspace tests

After pairing, choose **Whale Deck: Run workspace tests** and select Node.js, .NET or Python from the available runtimes. Python requires the configured [Python task image](../../runtime-images/python-test/README.md) and Agent 1.92. The Worker runs a fixed test task alongside the managed IDE under a shared budget. A workspace has one task slot for tests and builds. If VS Code loses the start reply, running the command again checks the same request.

Choose **Whale Deck: Cancel a workspace test** to cancel a queued or running test. The managed IDE remains open. The test history shows when the cancellation has settled.

After pairing, run **Whale Deck: View workspace test runs**. Choose a test run to open its stored JSON report in a read-only editor. Select **Older test runs** to page through the run history. Each report open checks the live pairing and verifies the report's SHA-256 before displaying it.

## Debug .NET from the desktop

Choose the pinned .NET Web IDE runtime. Build the project in the workspace with portable PDBs. Open the C# source from **Whale Deck Workspace** and set breakpoints there. Run **Whale Deck: Debug workspace .NET program** and enter the built DLL path relative to `/work`. To debug a running .NET process, run **Whale Deck: Attach to workspace .NET process** and enter its PID as displayed inside the Web IDE terminal.

The desktop bridge uses NetCoreDbg in the workspace. [VS Code debugger extensions](https://code.visualstudio.com/api/extension-guides/debugger-extension)

## Debug Python from the desktop

Choose the pinned [Python Web IDE runtime](../../runtime-images/code-server-python/README.md). Open a Python file from **Whale Deck Workspace** and set breakpoints in that editor. Run **Whale Deck: Debug workspace Python script** and enter the script path relative to `/work`.

To debug a process from the Web IDE terminal, use the bundled debugpy module and choose a workspace loopback port between 1024 and 65535.

```bash
cd /work
/usr/local/bin/python3 -I -m debugpy --listen 127.0.0.1:5678 --wait-for-client \
  --configure-subProcess false app.py
```

Run **Whale Deck: Attach to workspace Python process** and enter `5678`. The address stays within the IDE workload. The desktop extension connects through the existing HTTPS pairing. [debugpy command line](https://github.com/microsoft/debugpy/wiki/Command-Line-Reference)

## Debug Node.js from the desktop

Choose the pinned [Node.js Web IDE runtime](../../runtime-images/code-server-node/README.md). Open a JavaScript or TypeScript source file from **Whale Deck Workspace** and set breakpoints. Run **Whale Deck: Debug workspace Node.js program** and enter the entry file relative to `/work`. For compiled TypeScript, enter the generated JavaScript file and keep its source maps in the workspace.

To attach to an existing process, start it in the Web IDE terminal with the Inspector on workspace loopback. Choose a port between 1024 and 65535.

```bash
cd /work
node --inspect-brk=127.0.0.1:9229 app.js
```

Run **Whale Deck: Attach to workspace Node.js process** and enter `9229`. The desktop debugger uses the existing HTTPS session and controls the selected Node.js process. [Node.js debugging](https://code.visualstudio.com/docs/nodejs/nodejs-debugging)

A debug channel ends after eight seconds without traffic or when the workspace revokes access. Detaching leaves a previously running process available. Ending a launched session terminates the launched program.
