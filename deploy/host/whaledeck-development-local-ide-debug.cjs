'use strict'

const { spawn } = require('node:child_process')
const { randomUUID } = require('node:crypto')
const { constants } = require('node:fs')
const fs = require('node:fs/promises')
const { createConnection } = require('node:net')
const path = require('node:path').posix

const DotnetAdapter = '/usr/lib/code-server/lib/vscode/extensions/whaledeck.dotnet-debug/netcoredbg/netcoredbg'
const DotnetRuntime = '/usr/share/dotnet/dotnet'
const PythonRuntime = '/usr/local/bin/python3'
const PythonAdapter = '/usr/lib/code-server/lib/vscode/extensions/ms-python.debugpy/bundled/libs/debugpy/adapter'
const MaxMessage = 192 * 1024
const MaxQueue = 512 * 1024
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
  const python = language === 'python'
  if (typeof args.program !== 'string' || args.program.length > 1024 || !args.program.endsWith(python ? '.py' : '.dll') ||
      args.program.split('/').some(part => !part || part === '.' || part === '..' || /[\\\x00-\x1f]/.test(part)) ||
      (args.args !== undefined && (!Array.isArray(args.args) || args.args.length > 32 ||
        args.args.some(arg => typeof arg !== 'string' || arg.length > 4096 || arg.includes('\0')))))
    throw new Failure(400, 'DEBUG_PROGRAM_INVALID')
  const program = await fs.realpath(path.join('/work', args.program)).catch(() => '')
  if (!insideWork(program) || !(await fs.stat(program)).isFile()) throw new Failure(400, 'DEBUG_PROGRAM_INVALID')
  return { ...(python ? { program, python: [PythonRuntime], args: args.args ?? [],
    subProcess: false, redirectOutput: true } : { program: DotnetRuntime, args: [program, ...(args.args ?? [])] }),
    cwd: '/work',
    console: 'internalConsole', stopOnEntry: args.stopOnEntry === true, justMyCode: args.justMyCode !== false }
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

class Channel {
  id = randomUUID()
  touched = performance.now()
  messages = []
  queueBytes = 0
  buffer = Buffer.alloc(0)
  lastSequence = 0
  mode = undefined
  ended = false
  stopped = false
  wake = undefined

  constructor(client, language, port) {
    this.client = client
    this.language = language
    this.port = port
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
    this.output.on('data', chunk => this.receive(chunk))
  }

  finish() {
    this.ended = true
    this.wake?.()
  }

  receive(chunk) {
    if (this.stopped) return
    this.buffer = Buffer.concat([this.buffer, chunk])
    try {
      while (this.buffer.length) {
        const boundary = this.buffer.indexOf('\r\n\r\n')
        if (boundary < 0 && this.buffer.length < 128) return
        const header = boundary >= 0 && boundary < 128 && /^Content-Length: ([0-9]{1,6})$/i.exec(
          this.buffer.subarray(0, boundary).toString('ascii'))
        const size = header ? Number(header[1]) : 0
        if (size < 1 || size > MaxMessage) throw Error('Invalid DAP length')
        const end = boundary + 4 + size
        if (this.buffer.length < end) return
        const message = JSON.parse(this.buffer.subarray(boundary + 4, end).toString('utf8'))
        this.buffer = this.buffer.subarray(end)
        // Reverse requests can launch a terminal on the desktop. This tunnel
        // carries adapter responses and events only.
        if (!['response', 'event'].includes(message?.type) || this.queueBytes + size > MaxQueue || this.messages.length >= 128)
          throw Error('Unsupported or excessive DAP output')
        this.messages.push(message)
        this.queueBytes += size
        this.wake?.()
      }
    } catch { this.stop() }
  }

  write(message) {
    const data = Buffer.from(JSON.stringify(message), 'utf8')
    return new Promise((resolve, reject) => this.input.write(Buffer.concat([
      Buffer.from(`Content-Length: ${data.length}\r\n\r\n`, 'ascii'), data,
    ]), error => error ? reject(error) : resolve()))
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
      else args = await attachArguments(args, Failure)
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
      void this.write({ type: 'request', seq: this.lastSequence + 1, command: 'disconnect',
        arguments: { terminateDebuggee: this.mode === 'launch' } }).catch(() => {})
      this.input.end()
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
      if (!isUuid(body.client) || !['dotnet', 'python'].includes(language) ||
          (port !== undefined && (language !== 'python' || !Number.isSafeInteger(port) || port < 1024 || port > 65535)))
        throw new Failure(400, 'DEBUG_REQUEST_INVALID')
      try {
        if (language === 'python') {
          await fs.access(PythonRuntime, constants.X_OK)
          await fs.access(path.join(PythonAdapter, '__main__.py'), constants.R_OK)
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
