# Whale Deck Workspace for VS Code

Browse and edit your authorized Whale Deck workspace files in desktop VS Code using the original workspace tree. Enable the workstation's managed Web IDE and its HTTPS Gateway first. Start the Web IDE run and execute `whaledeck-local-ide` in its terminal.

In desktop VS Code run **Whale Deck: Connect to workspace**. Under **本地 IDE** on the Whale Deck run page, paste the copied challenge, generate a pairing, and paste the pairing information into VS Code within 30 seconds. The **Whale Deck Workspace** panel in Explorer shows the remote tree. To end the session, run **Whale Deck: Disconnect workspace**. The connection also expires when the workspace run ends or the login loses access.

Build and install a local extension package from this directory with the following commands.

```bash
python3 ../build-vsix.py
code --install-extension workspace-desktop-0.1.0.vsix
```

The extension opens regular files up to 512 KiB. It checks the revision read from the remote tree before saving and reports conflicts. Choose **Whale Deck: Refresh workspace files** to refresh Explorer after changes in the Web IDE. Use the Web IDE for directory renaming, deletion, and remote debugging or test commands until the desktop transport supports those operations.
