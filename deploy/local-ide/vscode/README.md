# Whale Deck Workspace for VS Code

Browse and edit your authorized Whale Deck workspace files in desktop VS Code using the original workspace tree. Enable the workstation's managed Web IDE and its HTTPS Gateway first. Start the Web IDE run and execute `whaledeck-local-ide` in its terminal.

In desktop VS Code run **Whale Deck: Connect to workspace**. Under **本地 IDE** on the Whale Deck run page, paste the copied challenge, generate a pairing, and paste the pairing information into VS Code within 30 seconds. The **Whale Deck Workspace** panel in Explorer shows the remote tree. To end the session, run **Whale Deck: Disconnect workspace**. The connection also expires when the workspace run ends or the login loses access.

Build and install a local extension package from this directory with the following commands.

```bash
python3 ../build-vsix.py
code --install-extension workspace-desktop-0.2.0.vsix
```

The extension opens regular files up to 512 KiB. It checks the revision read from the remote tree before saving and reports conflicts. Choose **Whale Deck: Refresh workspace files** to refresh Explorer after changes in the Web IDE. Use the Web IDE for directory renaming and deletion.

## Debug .NET from the desktop

Choose the pinned .NET Web IDE runtime. Build the project in the workspace with portable PDBs. Open the C# source from **Whale Deck Workspace** and set breakpoints there. Run **Whale Deck: Debug workspace .NET program** and enter the built DLL path relative to `/work`. To debug a running .NET process, run **Whale Deck: Attach to workspace .NET process** and enter its PID as displayed inside the Web IDE terminal.

The desktop bridge uses NetCoreDbg in the workspace. A debug channel ends when it has no traffic for eight seconds or the workspace revokes access. Detaching leaves a previously running process available. Ending a launched session terminates the launched program. [VS Code debugger extensions](https://code.visualstudio.com/api/extension-guides/debugger-extension)
