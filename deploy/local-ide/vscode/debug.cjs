'use strict'

const vscode = require('vscode')
const { randomUUID } = require('node:crypto')

const type = 'whaledeck-desktop-dotnet'
const scheme = 'whaledeck-workspace'

function mapSources(value, map) {
  if (Array.isArray(value)) return value.map(item => mapSources(item, map))
  if (!value || typeof value !== 'object') return value
  const result = Object.fromEntries(Object.entries(value).map(([key, item]) => [key, mapSources(item, map)]))
  if (result.source?.path) result.source.path = map(result.source.path)
  if (Array.isArray(result.sources)) {
    for (const source of result.sources) if (source?.path) source.path = map(source.path)
  }
  return result
}

class RemoteAdapter {
  events = new vscode.EventEmitter()
  closed = false
  terminated = false
  tail = Promise.resolve()

  constructor(connected, channel) {
    this.connected = connected
    this.channel = channel
    this.onDidSendMessage = this.events.event
    this.connected.adapters.add(this)
    void this.poll()
  }

  remotePath(value) {
    if (typeof value !== 'string') return undefined
    try {
      const uri = vscode.Uri.parse(value, true)
      if (uri.scheme === scheme && uri.authority === this.connected.authority && uri.path.startsWith('/'))
        return '/work' + uri.path
    } catch {}
    return undefined
  }

  localPath(value) {
    if (typeof value !== 'string' || !value.startsWith('/work/')) return undefined
    return vscode.Uri.from({ scheme, authority: this.connected.authority, path: value.slice(5) }).toString()
  }

  request(op, data = {}) {
    return this.connected.transport.request('debug', { op, channel: this.channel, ...data })
  }

  handleMessage(message) {
    this.tail = this.tail.then(async () => {
      if (this.closed) return
      try {
        const mapped = mapSources(message, value => this.remotePath(value))
        if (['setBreakpoints', 'breakpointLocations'].includes(message.command) && !mapped.arguments?.source?.path)
          throw new Error('Open the breakpoint source from this Whale Deck workspace.')
        await this.request('send', { message: mapped })
      } catch (error) {
        const details = {
          DEBUG_ADAPTER_UNAVAILABLE: 'This IDE runtime has no desktop .NET debug adapter.',
          DEBUG_PROGRAM_INVALID: 'Choose a built .NET DLL relative to the workspace.',
          DEBUG_PROCESS_OUTSIDE_WORKSPACE: 'Choose a running .NET process from this workspace.',
          DEBUG_ATTACHED_PROCESS_MUST_BE_DETACHED: 'Detach from the running process to end debugging.',
        }
        if (!this.closed) this.events.fire({ type: 'response', seq: 0, request_seq: message.seq,
          command: message.command, success: false, message: details[error.code] ?? 'Whale Deck rejected the debug request.' })
        if (!this.closed && (error.status === 401 || error.status === 403 && !details[error.code])) this.finish()
      }
    })
  }

  async poll() {
    try {
      while (!this.closed) {
        const { messages, ended } = await this.request('poll')
        if (this.closed) return
        for (const message of messages) {
          if (message.type === 'event' && message.event === 'terminated') this.terminated = true
          this.events.fire(mapSources(message, value => this.localPath(value)))
        }
        if (ended) break
      }
    } catch {
      if (!this.closed) this.events.fire({ type: 'event', seq: 0, event: 'output',
        body: { category: 'stderr', output: 'The Whale Deck debug channel ended.\n' } })
    }
    this.finish()
  }

  finish() {
    if (this.closed) return
    if (!this.terminated) this.events.fire({ type: 'event', seq: 0, event: 'terminated' })
    this.dispose()
  }

  dispose() {
    if (this.closed) return
    this.closed = true
    this.connected.adapters.delete(this)
    this.events.dispose()
    void this.request('close').catch(() => {})
  }
}

function registerDebug(context, current) {
  const factory = {
    async createDebugAdapterDescriptor() {
      const connected = current()
      if (!connected) throw new Error('Pair with Whale Deck before debugging.')
      let channel
      try {
        ({ channel } = await connected.transport.request('debug', { op: 'start', client: randomUUID() }))
      } catch (error) {
        if (error.code === 'DEBUG_ADAPTER_UNAVAILABLE')
          throw new Error('Choose the Whale Deck .NET Web IDE runtime before debugging.')
        throw error
      }
      if (current() !== connected) {
        await connected.transport.request('debug', { op: 'close', channel }).catch(() => {})
        throw new Error('The Whale Deck pairing changed. Start debugging again.')
      }
      return new vscode.DebugAdapterInlineImplementation(new RemoteAdapter(connected, channel))
    },
  }

  async function start(request) {
    if (!current()) return vscode.window.showWarningMessage('Pair with Whale Deck before debugging.')
    const launch = request === 'launch'
    const text = await vscode.window.showInputBox({ title: launch ? 'Whale Deck .NET launch' : 'Whale Deck .NET attach',
      prompt: launch ? 'Path to the built DLL relative to /work' : 'Process ID displayed in the Web IDE terminal',
      placeHolder: launch ? 'bin/Debug/net10.0/App.dll' : '123',
      validateInput: value => !launch && !/^[1-9][0-9]*$/.test(value) ? 'Enter a process ID.' : undefined })
    if (!text) return
    await vscode.debug.startDebugging(undefined, { type, request,
      name: launch ? 'Whale Deck .NET launch' : 'Whale Deck .NET attach',
      ...(launch ? { program: text.trim() } : { processId: Number(text) }) })
  }

  context.subscriptions.push(vscode.debug.registerDebugAdapterDescriptorFactory(type, factory),
    vscode.commands.registerCommand('whaledeck.workspace.debugDotnet', () => start('launch')),
    vscode.commands.registerCommand('whaledeck.workspace.attachDotnet', () => start('attach')))
}

module.exports = { registerDebug }
