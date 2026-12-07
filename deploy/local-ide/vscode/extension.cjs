'use strict'

const vscode = require('vscode')
const { createHash, randomUUID } = require('node:crypto')
const { challenge, redeem } = require('./transport.cjs')
const { registerDebug } = require('./debug.cjs')

const scheme = 'whaledeck-workspace'
const reportScheme = 'whaledeck-workspace-report'
const runIdPattern = '[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}'
const reportPath = new RegExp('^/test-(' + runIdPattern + ')\\.json$')
const runtimeNames = { node: 'Node.js', dotnet: '.NET', python: 'Python' }
const reportStates = { Available: 'Report ready', Pending: 'Report pending',
  ArtifactAttention: 'Artifact needs attention', Expired: 'Report expired' }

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

  async function testRequest(connected, operation, body) {
    const result = await connected.transport.request(operation, body)
    if (session !== connected) throw new Error('The Whale Deck pairing changed.')
    return result
  }

  function showTestActionFailure(connected, error) {
    if (error.status === 403) forget(connected)
    const messages = {
      WORKSPACE_RUN_ALREADY_PENDING: 'This workspace already has an active task or an exclusive IDE run.',
      WORKSPACE_RUN_AGENT_SHARED_BUDGET_REQUIRED: 'The workstation Agent must support shared budgets to start tests from VS Code.',
      WORKSPACE_RUN_RUNTIME_UNAVAILABLE: 'That test runtime is unavailable in this workspace.',
      WORKSPACE_RUN_KEY_CONFLICT: 'The test request changed. Start a new request.',
    }
    const message = Object.hasOwn(messages, error.code) ? messages[error.code] :
      'The workspace test request was not confirmed. Check the current runs before trying again.'
    void vscode.window.showWarningMessage(message)
  }

  async function runTests() {
    const connected = session
    if (!connected) return vscode.window.showWarningMessage('Pair with Whale Deck to run workspace tests.')
    if (connected.startingTest) return
    connected.startingTest = true
    try {
      if (!connected.pendingTest) {
        const options = await testRequest(connected, 'test-options', {})
        if (!Array.isArray(options?.runtimes)) throw new Error('Invalid test runtime list.')
        const items = options.runtimes.filter(runtime => Object.hasOwn(runtimeNames, runtime))
          .map(runtime => ({ label: runtimeNames[runtime], runtime }))
        if (!items.length) return vscode.window.showInformationMessage('This workspace has no configured test runtime.')
        const selected = await vscode.window.showQuickPick(items, { title: 'Run workspace tests' })
        if (!selected || session !== connected) return
        connected.pendingTest = { runtime: selected.runtime, idempotencyKey: randomUUID() }
      }
      const run = await testRequest(connected, 'test-start', connected.pendingTest)
      if (run?.task !== 'test') throw new Error('Invalid test run receipt.')
      connected.pendingTest = undefined
      void vscode.window.showInformationMessage('Workspace test · ' + run.state, 'View test runs').then(choice => {
        if (choice && session === connected) return showTestRuns()
      })
    } catch (error) {
      // A lost reply can follow a committed enqueue. Reuse the key on the
      // next invocation until the server has confirmed or refused it.
      if (error.status >= 400 && error.status < 500) connected.pendingTest = undefined
      showTestActionFailure(connected, error)
    } finally {
      connected.startingTest = false
    }
  }

  async function cancelTestRun() {
    const connected = session
    if (!connected) return vscode.window.showWarningMessage('Pair with Whale Deck to cancel workspace tests.')
    if (connected.cancelingTest) return
    connected.cancelingTest = true
    try {
      const page = await testRequest(connected, 'test-runs', { activeOnly: true })
      if (!Array.isArray(page?.items)) throw new Error('Invalid active test run list.')
      if (!page.items.length) return vscode.window.showInformationMessage('This workspace has no active test run to cancel.')
      const items = page.items.map(run => ({
        label: (Object.hasOwn(runtimeNames, run.runtime) ? runtimeNames[run.runtime] : run.runtime) + ' · ' + run.state,
        detail: run.runId,
        runId: run.runId,
      }))
      const selected = await vscode.window.showQuickPick(items, { title: 'Cancel a workspace test' })
      if (!selected || session !== connected) return
      const run = await testRequest(connected, 'test-cancel', { runId: selected.runId })
      if (run?.task !== 'test' || run.runId !== selected.runId) throw new Error('Invalid test cancellation receipt.')
      void vscode.window.showInformationMessage(run.state === 'Canceled' ? 'Workspace test canceled.' :
        run.cancellationRequested ? 'Workspace test cancellation requested.' : 'Workspace test · ' + run.state)
    } catch (error) {
      showTestActionFailure(connected, error)
    } finally {
      connected.cancelingTest = false
    }
  }

  const reportProvider = {
    async provideTextDocumentContent(uri, token) {
      const connected = session
      const runId = reportPath.exec(uri.path)?.[1]
      if (!connected || uri.authority !== connected.authority || !runId)
        throw new Error('Pair with the workspace before opening its test report.')
      let packet
      try { packet = await testRequest(connected, 'test-report', { runId }) }
      catch (error) {
        if (error.status === 403) forget(connected)
        if (error.status === 404) throw new Error('Test report unavailable.')
        throw error
      }
      if (token.isCancellationRequested) return undefined
      if (typeof packet?.content !== 'string' || !/^[a-f0-9]{64}$/.test(packet.sha256) ||
          !(Date.parse(packet.retainUntilUtc) > Date.now())) throw new Error('Invalid or expired test report.')
      const content = Buffer.from(packet.content, 'base64')
      if (!content.length || content.toString('base64') !== packet.content ||
          createHash('sha256').update(content).digest('hex') !== packet.sha256)
        throw new Error('The test report did not match its stored digest.')
      return content.toString('utf8')
    },
  }

  async function showTestRuns() {
    const connected = session
    if (!connected) return vscode.window.showWarningMessage('Pair with Whale Deck to view workspace test runs.')
    let after = null
    try {
      while (session === connected) {
        const page = await testRequest(connected, 'test-runs', { after })
        if (!Array.isArray(page?.items)) throw new Error('Invalid test run list.')
        if (!page.items.length) return vscode.window.showInformationMessage('There are no test runs on this page.')
        const items = page.items.map(run => ({
          label: (Object.hasOwn(runtimeNames, run.runtime) ? runtimeNames[run.runtime] : run.runtime) + ' · ' + run.state,
          description: new Date(run.createdAtUtc).toLocaleString(),
          detail: (reportStates[run.reportStatus] ?? 'Report unavailable') + ' · ' + run.runId,
          runId: run.runId,
        }))
        if (page.nextAfter) items.push({ label: 'Older test runs', older: true })
        const selection = await vscode.window.showQuickPick(items, {
          title: 'Whale Deck workspace tests', placeHolder: 'Choose a test run to open its report', matchOnDetail: true,
        })
        if (!selection || session !== connected) return
        if (selection.older) {
          after = page.nextAfter
          continue
        }
        const uri = vscode.Uri.from({ scheme: reportScheme, authority: connected.authority,
          path: '/test-' + selection.runId + '.json', query: randomUUID() })
        const document = await vscode.workspace.openTextDocument(uri)
        if (session === connected) await vscode.window.showTextDocument(document, { preview: true })
        return
      }
    } catch (error) {
      if (error.status === 403) forget(connected)
      const message = error.status === 404 || error.message.includes('Test report unavailable.')
        ? 'This test report is pending, expired, or unavailable.'
        : 'Could not read workspace tests. Check the pairing and try again.'
      void vscode.window.showWarningMessage(message)
    }
  }

  context.subscriptions.push(filesChanged, treeChanged,
    vscode.workspace.registerFileSystemProvider(scheme, fsProvider, { isCaseSensitive: true }),
    vscode.workspace.registerTextDocumentContentProvider(reportScheme, reportProvider),
    vscode.window.registerTreeDataProvider('whaledeckWorkspaceFiles', treeProvider),
    vscode.commands.registerCommand('whaledeck.workspace.connect', connectFromPanel),
    vscode.commands.registerCommand('whaledeck.workspace.disconnect', disconnect),
    vscode.commands.registerCommand('whaledeck.workspace.refresh', () => treeChanged.fire(undefined)),
    vscode.commands.registerCommand('whaledeck.workspace.showTestRuns', showTestRuns),
    vscode.commands.registerCommand('whaledeck.workspace.runTests', runTests),
    vscode.commands.registerCommand('whaledeck.workspace.cancelTestRun', cancelTestRun),
    new vscode.Disposable(() => { if (session) forget(session) }),
  )
  registerDebug(context, () => session)
  return { attach, disconnect }
}

module.exports = { activate }
