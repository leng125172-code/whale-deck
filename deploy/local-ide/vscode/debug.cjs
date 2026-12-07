'use strict'

const vscode = require('vscode')
const { randomUUID } = require('node:crypto')

const scheme = 'whaledeck-workspace'
const debuggers = {
  dotnet: { label: '.NET', commandSuffix: 'Dotnet', programPrompt: 'Path to the built DLL relative to /work',
    programExample: 'bin/Debug/net10.0/App.dll', attachKey: 'processId', attachPrompt: 'Process ID from the Web IDE terminal',
    attachExample: '123', attachMinimum: 2, attachMaximum: 2147483647 },
  python: { label: 'Python', commandSuffix: 'Python', programPrompt: 'Path to the Python script relative to /work',
    programExample: 'app.py', attachKey: 'port', attachPrompt: 'Loopback debugpy port in the Web IDE',
    attachExample: '5678', attachMinimum: 1024, attachMaximum: 65535 },
  node: { label: 'Node.js', commandSuffix: 'Node', programPrompt: 'Path to the Node.js entry file relative to /work',
    programExample: 'src/index.js', attachKey: 'port', attachPrompt: 'Loopback Node.js Inspector port in the Web IDE',
    attachExample: '9229', attachMinimum: 1024, attachMaximum: 65535 },
}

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

  constructor(connected, channel, debuggerConfig) {
    this.connected = connected
    this.channel = channel
    this.debuggerConfig = debuggerConfig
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
          DEBUG_ADAPTER_UNAVAILABLE: 'This IDE runtime has no matching desktop debug adapter.',
          DEBUG_PROGRAM_INVALID: this.debuggerConfig.programPrompt + '.',
          DEBUG_PROCESS_OUTSIDE_WORKSPACE: 'Choose a running .NET process from this workspace.',
          DEBUG_PORT_INVALID: 'Choose a loopback debugger port between 1024 and 65535.',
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

function registerLanguage(context, current, language, config) {
  const type = 'whaledeck-desktop-' + language
  const factory = {
    async createDebugAdapterDescriptor(session) {
      const connected = current()
      if (!connected) throw new Error('Pair with Whale Deck before debugging.')
      let channel
      try {
        const attach = session.configuration.request === 'attach'
        if (config.attachKey === 'port' && attach && !validAttach(String(session.configuration.port)))
          throw new Error('Enter a loopback debugger port between 1024 and 65535.')
        const started = await connected.transport.request('debug', { op: 'start', client: randomUUID(), language,
          ...(language === 'python' && attach ? { port: Number(session.configuration.port) } : {}) })
        channel = started.channel
      } catch (error) {
        if (error.code === 'DEBUG_ADAPTER_UNAVAILABLE')
          throw new Error('Choose the Whale Deck ' + config.label + ' Web IDE runtime before debugging.')
        throw error
      }
      if (current() !== connected) {
        await connected.transport.request('debug', { op: 'close', channel }).catch(() => {})
        throw new Error('The Whale Deck pairing changed. Start debugging again.')
      }
      return new vscode.DebugAdapterInlineImplementation(new RemoteAdapter(connected, channel, config))
    },
  }

  function validAttach(value) {
    return /^[1-9][0-9]*$/.test(value) && Number(value) >= config.attachMinimum && Number(value) <= config.attachMaximum
  }

  async function start(request) {
    if (!current()) return vscode.window.showWarningMessage('Pair with Whale Deck before debugging.')
    const launch = request === 'launch'
    const title = 'Whale Deck ' + config.label + ' ' + request
    const text = await vscode.window.showInputBox({ title,
      prompt: launch ? config.programPrompt : config.attachPrompt,
      placeHolder: launch ? config.programExample : config.attachExample,
      validateInput: value => !launch && !validAttach(value)
        ? 'Enter an integer between ' + config.attachMinimum + ' and ' + config.attachMaximum + '.' : undefined })
    if (!text) return
    await vscode.debug.startDebugging(undefined, { type, request, name: title,
      ...(launch ? { program: text.trim() } : { [config.attachKey]: Number(text) }) })
  }

  context.subscriptions.push(vscode.debug.registerDebugAdapterDescriptorFactory(type, factory),
    vscode.commands.registerCommand('whaledeck.workspace.debug' + config.commandSuffix, () => start('launch')),
    vscode.commands.registerCommand('whaledeck.workspace.attach' + config.commandSuffix, () => start('attach')))
}

function registerDebug(context, current) {
  for (const [language, config] of Object.entries(debuggers)) registerLanguage(context, current, language, config)
}

module.exports = { registerDebug }
