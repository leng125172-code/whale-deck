'use strict'

const { spawn } = require('node:child_process')
const { randomUUID } = require('node:crypto')
const { constants, mkdtempSync } = require('node:fs')
const fs = require('node:fs/promises')
const { once } = require('node:events')
const { createConnection } = require('node:net')
const path = require('node:path').posix

const DotnetAdapter = '/usr/lib/code-server/lib/vscode/extensions/whaledeck.dotnet-debug/netcoredbg/netcoredbg'
const DotnetRuntime = '/usr/share/dotnet/dotnet'
const PythonRuntime = '/usr/local/bin/python3'
const PythonAdapter = '/usr/lib/code-server/lib/vscode/extensions/ms-python.debugpy/bundled/libs/debugpy/adapter'
const NodeRuntime = '/usr/local/bin/node'
const NodeAdapter = '/opt/whaledeck/js-debug/src/dapDebugServer.js'
const MaxMessage = 192 * 1024
const MaxQueue = 512 * 1024
const MaxPending = 128
const Idle = 8000
const Commands = new Set([
  'initialize', 'launch', 'attach', 'configurationDone', 'threads', 'stackTrace', 'scopes',
  'variables', 'evaluate', 'setVariable', 'setExpression', 'continue', 'next', 'stepIn', 'stepOut', 'pause',
  'setBreakpoints', 'setFunctionBreakpoints', 'setExceptionBreakpoints', 'exceptionInfo', 'breakpointLocations',
  'loadedSources', 'source', 'disconnect', 'terminate', 'cancel', 'completions', 'modules', 'readMemory',
  'disassemble', 'restartFrame', 'stepInTargets', 'setInstructionBreakpoints', 'setDataBreakpoints', 'dataBreakpointInfo',
])

function insideWork(file) {
  return file === '/work' || file.startsWith('/work/')
}

function isUuid(value) {
  return typeof value === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(value)
}

async function launchArguments(language, args, Failure) {
  const extension = { dotnet: /\.dll$/, python: /\.py$/, node: /\.(?:[cm]?js|[cm]?ts)$/ }[language]
  if (typeof args.program !== 'string' || args.program.length > 1024 || !extension.test(args.program) ||
      args.program.split('/').some(part => !part || part === '.' || part === '..' || /[\\\x00-\x1f]/.test(part)) ||
      (args.args !== undefined && (!Array.isArray(args.args) || args.args.length > 32 ||
        args.args.some(arg => typeof arg !== 'string' || arg.length > 4096 || arg.includes('\0')))))
    throw new Failure(400, 'DEBUG_PROGRAM_INVALID')
  const program = await fs.realpath(path.join('/work', args.program)).catch(() => '')
  if (!insideWork(program) || !(await fs.stat(program)).isFile()) throw new Failure(400, 'DEBUG_PROGRAM_INVALID')
  const launch = { cwd: '/work',
    console: 'internalConsole', stopOnEntry: args.stopOnEntry === true, justMyCode: args.justMyCode !== false }
  if (language === 'python') return { ...launch, program, python: [PythonRuntime],
    args: args.args ?? [], subProcess: false, redirectOutput: true }
  if (language === 'node') {
    const entryPattern = program.replace(/[?*[\]{}()!]/g, '\\$&')
    return { ...nodeConfiguration('launch'), ...launch, program, runtimeExecutable: NodeRuntime,
      runtimeSourcemapPausePatterns: [entryPattern], args: args.args ?? [], outputCapture: 'std' }
  }
  return { ...launch, program: DotnetRuntime, args: [program, ...(args.args ?? [])] }
}

function nodeConfiguration(mode) {
  return { type: 'pwa-node', name: 'Node.js', request: mode, cwd: '/work', autoAttachChildProcesses: false,
    attachExistingChildren: false, restart: false, timeout: 8000, sourceMaps: true,
    rootPath: '/work', __workspaceFolder: '/work', pauseForSourceMap: true,
    outFiles: ['/work/**/*.{js,mjs,cjs}', '!/work/**/node_modules/**'],
    resolveSourceMapLocations: ['/work/**', '!/work/**/node_modules/**'] }
}

async function attachArguments(args, Failure) {
  const pid = args.processId
  if (!Number.isSafeInteger(pid) || pid < 2 || pid > 2147483647) throw new Failure(400, 'DEBUG_PROCESS_INVALID')
  try {
    const owner = await fs.stat(`/proc/${pid}`)
    const cwd = await fs.readlink(`/proc/${pid}/cwd`)
    const executable = await fs.readlink(`/proc/${pid}/exe`)
    if (owner.uid === process.getuid() && insideWork(cwd) && executable === DotnetRuntime) return { processId: pid }
  } catch (error) {
    if (!['ENOENT', 'EACCES', 'ESRCH'].includes(error.code)) throw error
  }
  throw new Failure(403, 'DEBUG_PROCESS_OUTSIDE_WORKSPACE')
}

function readDap(stream, receive, fail) {
  let buffer = Buffer.alloc(0)
  stream.on('data', chunk => {
    buffer = Buffer.concat([buffer, chunk])
    try {
      while (buffer.length) {
        const boundary = buffer.indexOf('\r\n\r\n')
        if (boundary < 0 && buffer.length < 128) return
        const header = boundary >= 0 && boundary < 128 &&
          /^Content-Length: ([0-9]{1,6})$/i.exec(buffer.subarray(0, boundary).toString('ascii'))
        const size = header ? Number(header[1]) : 0
        if (size < 1 || size > MaxMessage) throw Error('Invalid DAP length')
        const end = boundary + 4 + size
        if (buffer.length < end) return
        const message = JSON.parse(buffer.subarray(boundary + 4, end).toString('utf8'))
        buffer = buffer.subarray(end)
        receive(message, size)
      }
    } catch {
      stream.pause()
      fail()
    }
  })
}

function writeDap(stream, message) {
  const data = Buffer.from(JSON.stringify(message), 'utf8')
  return new Promise((resolve, reject) => stream.write(Buffer.concat([
    Buffer.from('Content-Length: ' + data.length + '\r\n\r\n', 'ascii'), data,
  ]), error => error ? reject(error) : resolve()))
}

class NodeDebugServer {
  sequence = 0
  outputSequence = 0
  requests = new Map()
  breakpoints = new Map()
  replayBytes = 0
  closed = false

  constructor(emit, fail) {
    this.emit = emit
    this.fail = fail
    const directory = mkdtempSync('/tmp/whaledeck-node-debug-')
    this.endpoint = path.join(directory, 'dap.sock')
    this.process = spawn(NodeRuntime, [NodeAdapter, this.endpoint], {
      cwd: '/work', detached: true, env: { ...process.env, TMPDIR: directory }, stdio: ['ignore', 'pipe', 'ignore'],
    })
    this.process.once('error', fail)
    this.process.once('close', () => void fs.rm(directory, { recursive: true, force: true }).catch(() => {}))
    this.ready = this.connectRoot()
    void this.ready.catch(fail)
  }

  async connectRoot() {
    const timer = AbortSignal.timeout(3500)
    const banner = 'Debug server listening at ' + this.endpoint
    let output = ''
    while (!output.includes('\n')) {
      const [data] = await once(this.process.stdout, 'data', { signal: timer })
      output += data.toString('utf8')
      if (output.length > 512) throw Error('Invalid debugger readiness message')
    }
    if (output.trim() !== banner || this.closed) throw Error('Debugger did not start')
    this.root = await this.connect(false)
    return this.root
  }

  async connect(target) {
    const socket = createConnection(this.endpoint)
    socket.on('error', this.fail)
    if (!target) socket.once('close', this.fail)
    readDap(socket, (message, size) => this.receive(message, size, target), this.fail)
    await once(socket, 'connect', { signal: AbortSignal.timeout(2000) })
    if (this.closed) {
      socket.destroy()
      throw Error('Debugger closed')
    }
    return socket
  }

  async write(message) {
    const root = await this.ready
    if (message.command === 'initialize') this.initialize = message.arguments
    if (message.command === 'launch' || message.command === 'attach') this.mode = message.command
    const lifecycle = ['initialize', 'launch', 'attach', 'disconnect', 'terminate'].includes(message.command)
    const target = lifecycle ? undefined : await this.targetReady
    if (this.closed) throw Error('Debugger closed')
    if (!target && ['setBreakpoints', 'setExceptionBreakpoints'].includes(message.command)) {
      const key = message.command === 'setBreakpoints' ? message.arguments.source?.path : ''
      const size = Buffer.byteLength(JSON.stringify(message))
      const previous = this.breakpoints.get(key)
      this.replayBytes += size - (previous?.size ?? 0)
      if (this.replayBytes > MaxQueue || this.breakpoints.size >= MaxPending && !previous)
        throw Error('Breakpoint limit exceeded')
      this.breakpoints.set(key, { message, size })
    }
    await this.send(target ?? root, message, true)
  }

  async send(socket, message, relay) {
    if (this.requests.size >= MaxPending) throw Error('Too many debugger requests')
    const seq = ++this.sequence
    this.requests.set(seq, { socket, seq: relay ? message.seq : undefined,
      startsTarget: !relay && message.command === this.mode })
    await writeDap(socket, { ...message, seq })
  }

  receive(message, size, target) {
    if (this.closed) return
    if (message?.type === 'request') {
      const configuration = message.arguments?.configuration
      if (target || this.targetReady || !this.mode || message.command !== 'startDebugging' ||
          configuration?.type !== 'pwa-node' || typeof configuration.__pendingTargetId !== 'string' ||
          !/^[\w:.-]{1,128}$/.test(configuration.__pendingTargetId)) throw Error('Unexpected debugger request')
      this.targetReady = this.startTarget(message.seq, configuration.__pendingTargetId)
      void this.targetReady.catch(this.fail)
      return
    }
    if (message?.type === 'response') {
      const pending = this.requests.get(message.request_seq)
      if (!pending || (pending.socket !== this.root) !== target) return
      this.requests.delete(message.request_seq)
      if (pending.seq === undefined) {
        if (!message.success) throw Error('Node debug target setup failed')
        if (pending.startsTarget) {
          this.configured = true
          if (this.launchResponse) {
            const { message: response, size } = this.launchResponse
            this.launchResponse = undefined
            this.publish(response, size)
          }
        }
        return
      }
      message.request_seq = pending.seq
      if (!target && message.success && message.command === this.mode && !this.configured) {
        this.launchResponse = { message, size }
        return
      }
    } else if (target && message?.event === 'initialized') return
    if (message.event === 'loadedSource' && !workspaceSource(message.body?.source)) return
    if (message.command === 'loadedSources' && Array.isArray(message.body?.sources))
      message.body.sources = message.body.sources.filter(workspaceSource)
    this.publish(message, size)
  }

  publish(message, size) {
    this.emit({ ...message, seq: ++this.outputSequence }, size)
  }

  async startTarget(reverseSequence, id) {
    const socket = await this.connect(true)
    this.target = socket
    // The upstream adapter uses a second connection for the debuggee. Set it
    // up inside the workload so the desktop never receives reverse requests.
    const initialize = { type: 'request', command: 'initialize', arguments: this.initialize }
    await this.send(socket, initialize, false)
    await this.send(socket, { type: 'request', command: this.mode, arguments: {
      type: 'pwa-node', name: 'Node.js', request: this.mode, __pendingTargetId: id,
    } }, false)
    if (!this.breakpoints.has('')) await this.send(socket, {
      type: 'request', command: 'setExceptionBreakpoints', arguments: { filters: [], filterOptions: [] },
    }, false)
    for (const { message } of this.breakpoints.values()) await this.send(socket, message, false)
    await this.send(socket, { type: 'request', command: 'configurationDone', arguments: {} }, false)
    this.breakpoints.clear()
    await writeDap(this.root, { type: 'response', seq: ++this.sequence,
      request_seq: reverseSequence, command: 'startDebugging', success: true })
    return socket
  }

  stop(message) {
    this.closed = true
    if (this.root && !this.root.destroyed) {
      void writeDap(this.root, { ...message, seq: ++this.sequence }).catch(() => {})
      this.root.end()
    }
    this.target?.end()
  }
}

function workspaceSource(source) {
  return typeof source?.path === 'string' && insideWork(source.path)
}

class Channel {
  id = randomUUID()
  touched = performance.now()
  messages = []
  queueBytes = 0
  lastSequence = 0
  mode = undefined
  ended = false
  stopped = false
  wake = undefined

  constructor(client, language, port) {
    this.client = client
    this.language = language
    this.port = port
    if (language === 'node') {
      this.node = new NodeDebugServer((message, size) => this.receive(message, size), () => this.stop())
      this.child = this.node.process
      this.child.once('close', () => this.finish())
      return
    }
    if (port !== undefined) {
      // This connection stays inside the isolated workspace network namespace.
      this.socket = createConnection({ host: '127.0.0.1', port })
      this.input = this.output = this.socket
      this.socket.once('close', () => this.finish())
    } else {
      this.child = language === 'python'
        ? spawn(PythonRuntime, ['-I', PythonAdapter], { cwd: '/work', detached: true, stdio: ['pipe', 'pipe', 'ignore'] })
        : spawn(DotnetAdapter, ['--interpreter=vscode'], { cwd: '/work', detached: true, stdio: ['pipe', 'pipe', 'ignore'] })
      this.child.once('error', () => this.finish())
      this.child.once('close', () => this.finish())
      this.input = this.child.stdin
      this.output = this.child.stdout
    }
    this.input.on('error', () => this.stop())
    readDap(this.output, (message, size) => this.receive(message, size), () => this.stop())
  }

  finish() {
    this.ended = true
    this.wake?.()
  }

  receive(message, size) {
    if (this.stopped) return
    // The desktop tunnel carries adapter responses and events only.
    if (!['response', 'event'].includes(message?.type) || this.queueBytes + size > MaxQueue ||
        this.messages.length >= MaxPending) throw Error('Unsupported or excessive DAP output')
    this.messages.push(message)
    this.queueBytes += size
    this.wake?.()
    // js-debug serves new connections after the target ends. Retire this
    // channel before allowing the desktop to start its next debug session.
    if (this.node && message.event === 'terminated') this.stop()
  }

  write(message) {
    return this.node ? this.node.write(message) : writeDap(this.input, message)
  }

  async request(message, Failure, signal) {
    if (this.stopped || this.ended) throw new Failure(409, 'DEBUG_CHANNEL_ENDED')
    if (message?.type !== 'request' || !Number.isInteger(message.seq) || message.seq <= this.lastSequence ||
        !Commands.has(message.command)) throw new Failure(400, 'DEBUG_REQUEST_INVALID')
    this.lastSequence = message.seq
    let args = message.arguments ?? {}
    if (message.command === 'launch' || message.command === 'attach') {
      if (this.mode) throw new Failure(409, 'DEBUG_ALREADY_STARTED')
      if (!args || typeof args !== 'object' || Array.isArray(args) ||
          (this.language === 'python' && (message.command === 'attach') !== (this.port !== undefined)))
        throw new Failure(400, 'DEBUG_REQUEST_INVALID')
      if (message.command === 'launch') args = await launchArguments(this.language, args, Failure)
      else if (this.language === 'python') args = { subProcess: false, justMyCode: args.justMyCode !== false }
      else if (this.language === 'node') {
        if (!Number.isSafeInteger(args.port) || args.port < 1024 || args.port > 65535)
          throw new Failure(400, 'DEBUG_PORT_INVALID')
        args = { ...nodeConfiguration('attach'), address: '127.0.0.1', port: args.port }
      } else args = await attachArguments(args, Failure)
      if (this.mode) throw new Failure(409, 'DEBUG_ALREADY_STARTED')
      this.mode = message.command
    } else if (message.command === 'initialize') {
      args = { ...args, pathFormat: 'path', supportsRunInTerminalRequest: false, supportsStartDebuggingRequest: false }
    } else if (message.command === 'disconnect') {
      args = { terminateDebuggee: this.mode === 'launch' }
    } else if (message.command === 'terminate' && this.mode === 'attach') {
      throw new Failure(403, 'DEBUG_ATTACHED_PROCESS_MUST_BE_DETACHED')
    }
    if (signal.aborted || this.stopped) throw new Failure(409, 'DEBUG_CHANNEL_ENDED')
    await this.write({ type: 'request', seq: message.seq, command: message.command, arguments: args })
  }

  async poll(signal, Failure) {
    if (this.wake) throw new Failure(409, 'DEBUG_POLL_IN_PROGRESS')
    if (!this.ended && !this.messages.length && !signal.aborted) {
      await new Promise(resolve => {
        const wake = () => {
          clearTimeout(timer)
          signal.removeEventListener('abort', wake)
          this.wake = undefined
          resolve()
        }
        const timer = setTimeout(wake, 2000)
        this.wake = wake
        signal.addEventListener('abort', wake, { once: true })
      })
    }
    if (signal.aborted) throw new Failure(409, 'REQUEST_ABORTED')
    const messages = this.messages.splice(0)
    this.queueBytes = 0
    return { messages, ended: this.ended }
  }

  stop() {
    if (this.stopped) return
    this.stopped = true
    if (!this.ended && (this.socket || this.child?.pid)) {
      const disconnect = { type: 'request', seq: this.lastSequence + 1, command: 'disconnect',
        arguments: { terminateDebuggee: this.mode === 'launch' } }
      if (this.node) this.node.stop(disconnect)
      else {
        void this.write(disconnect).catch(() => {})
        this.input.end()
      }
      if (this.socket) {
        const guard = setTimeout(() => this.socket.destroy(), 500)
        this.socket.once('close', () => clearTimeout(guard))
      } else {
        const guard = setTimeout(() => {
          if (this.child.exitCode === null && this.child.signalCode === null) {
            try { process.kill(-this.child.pid, 'SIGKILL') } catch (error) {
              if (error.code !== 'ESRCH') this.child.kill('SIGKILL')
            }
          }
        }, 500)
        this.child.once('exit', () => clearTimeout(guard))
      }
    }
    this.finish()
  }
}

function debugSessions(Failure) {
  const channels = new Map()
  const sweep = setInterval(() => {
    const now = performance.now()
    for (const [session, channel] of channels) {
      if (now - channel.touched > Idle) {
        channel.stop()
        channels.delete(session)
      }
    }
  }, 500)
  sweep.unref()

  async function dispatch(session, body, signal) {
    if (!isUuid(session) || !body || !['start', 'send', 'poll', 'close'].includes(body.op))
      throw new Failure(400, 'DEBUG_REQUEST_INVALID')
    let channel = channels.get(session)
    if (body.op === 'start') {
      const language = body.language ?? 'dotnet'
      const port = body.port
      if (!isUuid(body.client) || !['dotnet', 'python', 'node'].includes(language) ||
          (port !== undefined && (language !== 'python' || !Number.isSafeInteger(port) || port < 1024 || port > 65535)))
        throw new Failure(400, 'DEBUG_REQUEST_INVALID')
      try {
        if (language === 'python') {
          await fs.access(PythonRuntime, constants.X_OK)
          await fs.access(path.join(PythonAdapter, '__main__.py'), constants.R_OK)
        } else if (language === 'node') {
          await fs.access(NodeRuntime, constants.X_OK)
          await fs.access(NodeAdapter, constants.R_OK)
        } else await fs.access(DotnetAdapter, constants.X_OK)
      } catch { throw new Failure(409, 'DEBUG_ADAPTER_UNAVAILABLE') }
      channel = channels.get(session)
      if (channel && !channel.ended) {
        if (channel.client !== body.client || channel.language !== language || channel.port !== port)
          throw new Failure(409, 'DEBUG_ALREADY_STARTED')
      } else {
        if (!channel && channels.size >= 2) throw new Failure(429, 'DEBUG_CHANNEL_LIMIT')
        if (signal.aborted) throw new Failure(409, 'REQUEST_ABORTED')
        channel = new Channel(body.client, language, port)
        channels.set(session, channel)
      }
      channel.touched = performance.now()
      return { channel: channel.id }
    }
    if (!channel || channel.id !== body.channel) {
      if (body.op === 'close') return {}
      throw new Failure(409, 'DEBUG_CHANNEL_ENDED')
    }
    channel.touched = performance.now()
    if (body.op === 'poll') return channel.poll(signal, Failure)
    if (body.op === 'send') await channel.request(body.message, Failure, signal)
    else {
      channel.stop()
      channels.delete(session)
    }
    return {}
  }

  function close() {
    clearInterval(sweep)
    for (const channel of channels.values()) channel.stop()
    channels.clear()
  }
  return { dispatch, close }
}

module.exports = { debugSessions }
