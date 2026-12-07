'use strict'

const vscode = require('vscode')
const { randomUUID } = require('node:crypto')
const { challenge, redeem } = require('./transport.cjs')
const { registerDebug } = require('./debug.cjs')

const scheme = 'whaledeck-workspace'

function activate(context) {
  let session
  const filesChanged = new vscode.EventEmitter()
  const treeChanged = new vscode.EventEmitter()

  function forget(previous) {
    if (session !== previous) return
    clearInterval(previous.timer)
    session = undefined
    for (const adapter of previous.adapters) adapter.finish()
    treeChanged.fire(undefined)
  }

  async function disconnect() {
    const previous = session
    if (!previous) return
    forget(previous)
    await previous.transport.request('close').catch(() => {})
  }

  async function attach(pairing, verifier) {
    const transport = await redeem(pairing, verifier)
    await disconnect()
    const connected = { transport, authority: randomUUID(), revisions: new Map(), adapters: new Set() }
    session = connected
    treeChanged.fire(undefined)
    let monitoring = false
    connected.timer = setInterval(async () => {
      if (monitoring || session !== connected) return
      monitoring = true
      try { await transport.request('status') }
      catch {
        if (session === connected) {
          forget(connected)
          void vscode.window.showWarningMessage('Whale Deck workspace access ended. Pair again to reconnect.')
        }
      } finally { monitoring = false }
    }, 7000)
    return vscode.Uri.from({ scheme, authority: connected.authority, path: '/' })
  }

  async function connectFromPanel() {
    const proof = challenge()
    await vscode.env.clipboard.writeText(proof.value)
    const text = await vscode.window.showInputBox({
      title: 'Whale Deck Workspace',
      prompt: 'Paste the copied challenge into the workspace panel, then paste its pairing data here.',
      ignoreFocusOut: true,
      password: true,
    })
    if (!text) return
    try {
      await attach(JSON.parse(text), proof.verifier)
      await vscode.commands.executeCommand('whaledeckWorkspaceFiles.focus')
    } catch {
      void vscode.window.showErrorMessage('Whale Deck pairing failed. Check the workspace address and request a new code.')
    }
  }

  function route(uri) {
    if (!session || uri.scheme !== scheme || uri.authority !== session.authority)
      throw vscode.FileSystemError.Unavailable('Pair with Whale Deck to access this workspace.')
    return uri.path.split('/').slice(1).filter(Boolean)
  }

  async function file(uri, op, payload = {}) {
    const path = route(uri)
    const connected = session
    try {
      return await connected.transport.request('files', { op, path, ...payload })
    } catch (error) {
      if (error.status === 403 && error.code !== 'FILE_TYPE_UNSUPPORTED') forget(connected)
      if (error.code === 'FILE_NOT_FOUND') throw vscode.FileSystemError.FileNotFound(uri)
      if (error.code === 'FILE_CHANGED')
        throw vscode.FileSystemError.Unavailable('The remote file changed. Reopen the saved version before applying your edits.')
      if (error.code === 'WORKSPACE_STORAGE_LIMIT') throw vscode.FileSystemError.Unavailable('The workspace storage budget is full.')
      if (error.status === 413) throw vscode.FileSystemError.Unavailable('This file or directory exceeds the desktop IDE limit.')
      throw vscode.FileSystemError.Unavailable('The Whale Deck file request was rejected or could not be completed.')
    }
  }

  const fsProvider = {
    onDidChangeFile: filesChanged.event,
    watch: () => new vscode.Disposable(() => {}),
    stat: uri => file(uri, 'stat'),
    readDirectory: uri => file(uri, 'list'),
    async readFile(uri) {
      const connected = session
      const result = await file(uri, 'read')
      connected.revisions.set(uri.toString(), result.revision)
      return Buffer.from(result.data, 'base64')
    },
    async writeFile(uri, data, options) {
      route(uri)
      const connected = session
      const key = uri.toString()
      const revision = connected.revisions.get(key)
      if (!revision && !options.create) throw vscode.FileSystemError.NoPermissions('Open the remote file before saving.')
      const result = await file(uri, 'write', { data: Buffer.from(data).toString('base64'), revision: revision ?? null })
      connected.revisions.set(key, result.revision)
      filesChanged.fire([{ type: revision ? vscode.FileChangeType.Changed : vscode.FileChangeType.Created, uri }])
      treeChanged.fire(undefined)
    },
    async createDirectory(uri) {
      await file(uri, 'mkdir')
      filesChanged.fire([{ type: vscode.FileChangeType.Created, uri }])
      treeChanged.fire(undefined)
    },
    delete: () => { throw vscode.FileSystemError.NoPermissions('Use the Web IDE to delete workspace files.') },
    rename: () => { throw vscode.FileSystemError.NoPermissions('Use the Web IDE to rename workspace files.') },
  }

  const treeProvider = {
    onDidChangeTreeData: treeChanged.event,
    getTreeItem(entry) {
      const directory = entry.type === vscode.FileType.Directory
      const item = new vscode.TreeItem(entry.name, directory ? vscode.TreeItemCollapsibleState.Collapsed : vscode.TreeItemCollapsibleState.None)
      item.resourceUri = entry.uri
      if (!directory) item.command = { command: 'vscode.open', title: 'Open workspace file', arguments: [entry.uri] }
      return item
    },
    async getChildren(parent) {
      if (!session) return []
      const directory = parent?.uri ?? vscode.Uri.from({ scheme, authority: session.authority, path: '/' })
      return (await fsProvider.readDirectory(directory)).map(([name, type]) => ({ name, type, uri: vscode.Uri.joinPath(directory, name) }))
    },
  }

  context.subscriptions.push(filesChanged, treeChanged,
    vscode.workspace.registerFileSystemProvider(scheme, fsProvider, { isCaseSensitive: true }),
    vscode.window.registerTreeDataProvider('whaledeckWorkspaceFiles', treeProvider),
    vscode.commands.registerCommand('whaledeck.workspace.connect', connectFromPanel),
    vscode.commands.registerCommand('whaledeck.workspace.disconnect', disconnect),
    vscode.commands.registerCommand('whaledeck.workspace.refresh', () => treeChanged.fire(undefined)),
    new vscode.Disposable(() => { if (session) forget(session) }),
  )
  registerDebug(context, () => session)
  return { attach, disconnect }
}

module.exports = { activate }
