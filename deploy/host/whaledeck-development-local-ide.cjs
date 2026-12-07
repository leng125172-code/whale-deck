#!/usr/lib/code-server/lib/node
'use strict'

const { createHash, randomUUID } = require('node:crypto')
const { constants } = require('node:fs')
const fs = require('node:fs/promises')
const http = require('node:http')
const { debugSessions } = require('./whaledeck-development-local-ide-debug.cjs')

const Root = '/work'
const Socket = '/tmp/whaledeck-ide/preview-0.sock'
const FilesPath = '/.well-known/whaledeck/local-ide/files'
const DebugPath = '/.well-known/whaledeck/local-ide/debug'
const MaxFile = 512 * 1024
const MaxBody = 1024 * 1024
const directoryFlags = constants.O_RDONLY | constants.O_DIRECTORY | constants.O_NOFOLLOW
const boundedFileFlags = constants.O_NOFOLLOW | constants.O_NONBLOCK

class Failure extends Error {
  constructor(status, code) {
    super(code)
    this.status = status
    this.code = code
  }
}

function validPart(value) {
  return typeof value === 'string' && value.length > 0 && Buffer.byteLength(value) <= 255 &&
    value !== '.' && value !== '..' && !/[\/\\\x00-\x1f\x7f]/.test(value) && !value.startsWith('.whaledeck-save-')
}

function validate(body) {
  if (!body || !['stat', 'list', 'read', 'write', 'mkdir'].includes(body.op) || !Array.isArray(body.path) ||
      body.path.length > 48 || !body.path.every(validPart) || Buffer.byteLength(body.path.join('/')) > 4096 ||
      (body.path.length === 0 && !['stat', 'list'].includes(body.op))) {
    throw new Failure(400, 'FILE_REQUEST_INVALID')
  }
}

function pathAt(handle, name) {
  return `/proc/self/fd/${handle.fd}/${name}`
}

async function atDirectory(parts, work) {
  let directory = await fs.open(Root, directoryFlags)
  try {
    for (const part of parts) {
      const next = await fs.open(pathAt(directory, part), directoryFlags)
      const previous = directory
      directory = next
      await previous.close()
    }
    return await work(directory)
  } finally {
    await directory.close()
  }
}

function metadata(info) {
  if (!info.isFile() && !info.isDirectory()) throw new Failure(403, 'FILE_TYPE_UNSUPPORTED')
  return { type: info.isDirectory() ? 2 : 1, size: info.size, ctime: info.ctimeMs, mtime: info.mtimeMs }
}

function hash(bytes) {
  return createHash('sha256').update(bytes).digest('hex')
}

async function list(directory) {
  const reader = await fs.opendir(pathAt(directory, '.'))
  const members = []
  let count = 0
  for await (const entry of reader) {
    if (++count > 2048) throw new Failure(413, 'DIRECTORY_LIMIT')
    if (validPart(entry.name) && (entry.isFile() || entry.isDirectory()))
      members.push([entry.name, entry.isDirectory() ? 2 : 1])
  }
  return members
}

async function readFile(file, { forWrite = false } = {}) {
  const handle = await fs.open(file, boundedFileFlags | (forWrite ? constants.O_RDWR : constants.O_RDONLY))
  try {
    const before = await handle.stat()
    if (!before.isFile()) throw new Failure(403, 'FILE_TYPE_UNSUPPORTED')
    if (before.size > MaxFile) throw new Failure(413, 'FILE_LIMIT')
    const buffer = Buffer.alloc(MaxFile + 1)
    let length = 0
    while (length < buffer.length) {
      const { bytesRead } = await handle.read(buffer, length, buffer.length - length, length)
      if (!bytesRead) break
      length += bytesRead
    }
    if (length > MaxFile) throw new Failure(413, 'FILE_LIMIT')
    const after = await handle.stat()
    if (before.ctimeMs !== after.ctimeMs || before.size !== length || after.size !== length)
      throw new Failure(409, 'FILE_CHANGED')
    const bytes = buffer.subarray(0, length)
    return { bytes, revision: hash(bytes), info: before }
  } finally {
    await handle.close()
  }
}

async function writeFile(directory, name, input, signal) {
  if (typeof input.data !== 'string' || input.data.length > Math.ceil(MaxFile / 3) * 4 ||
      (input.revision !== null && !/^[a-f0-9]{64}$/.test(input.revision ?? '')))
    throw new Failure(400, 'FILE_REQUEST_INVALID')
  const bytes = Buffer.from(input.data, 'base64')
  if (bytes.length > MaxFile || bytes.toString('base64') !== input.data)
    throw new Failure(400, 'FILE_REQUEST_INVALID')
  const target = pathAt(directory, name)
  const revision = hash(bytes)
  let current
  try { current = await readFile(target, { forWrite: true }) }
  catch (error) { if (error.code !== 'ENOENT') throw error }
  if (current?.revision === revision && input.revision !== null) return { revision }
  if ((current?.revision ?? null) !== input.revision) throw new Failure(409, 'FILE_CHANGED')

  const temporary = pathAt(directory, '.whaledeck-save-' + randomUUID())
  const staged = await fs.open(temporary, 'wx', 0o600)
  try {
    try {
      if (current) await staged.chmod(current.info.mode & 0o777)
      await staged.writeFile(bytes)
      await staged.sync()
    } finally {
      await staged.close()
    }
    if (current) {
      const latest = await readFile(target, { forWrite: true })
      if (latest.revision !== current.revision || latest.info.ino !== current.info.ino ||
          latest.info.dev !== current.info.dev || latest.info.ctimeMs !== current.info.ctimeMs)
        throw new Failure(409, 'FILE_CHANGED')
    }
    if (signal.aborted) throw new Failure(409, 'REQUEST_ABORTED')
    if (current) await fs.rename(temporary, target)
    else await fs.link(temporary, target)
    await directory.sync()
    return { revision }
  } finally {
    await fs.unlink(temporary).catch(error => { if (error.code !== 'ENOENT') throw error })
  }
}

async function execute(input, signal) {
  validate(input)
  if (input.op === 'list') return atDirectory(input.path, list)
  return atDirectory(input.path.slice(0, -1), async directory => {
    const name = input.path.at(-1)
    const file = name && pathAt(directory, name)
    if (input.op === 'stat') return (file ? fs.lstat(file) : directory.stat()).then(metadata)
    if (input.op === 'read')
      return readFile(file).then(({ bytes, revision }) => ({ data: bytes.toString('base64'), revision }))
    if (input.op === 'mkdir') {
      if (signal.aborted) throw new Failure(409, 'REQUEST_ABORTED')
      return fs.mkdir(file, { mode: 0o700 }).then(() => ({}))
    }
    if (writing) throw new Failure(409, 'WORKSPACE_WRITE_IN_PROGRESS')
    writing = true
    try { return await writeFile(directory, name, input, signal) }
    finally { writing = false }
  })
}

function reply(response, status, data) {
  response.writeHead(status, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' })
  response.end(JSON.stringify(data))
}

let active = 0
let writing = false
const debuggerSessions = debugSessions(Failure)
const server = http.createServer({ requestTimeout: 10000, headersTimeout: 8000 }, async (request, response) => {
  if (![FilesPath, DebugPath].includes(request.url) || request.method !== 'POST')
    return reply(response, 404, { code: 'NOT_FOUND' })
  if (active >= 8) return reply(response, 429, { code: 'REQUEST_LIMIT' })
  active += 1
  const operation = new AbortController()
  response.once('close', () => operation.abort())
  try {
    const chunks = []
    let total = 0
    for await (const chunk of request) {
      total += chunk.length
      if (total > MaxBody) throw new Failure(413, 'REQUEST_LIMIT')
      chunks.push(chunk)
    }
    const body = JSON.parse(Buffer.concat(chunks).toString('utf8'))
    const result = request.url === DebugPath
      ? await debuggerSessions.dispatch(request.headers['x-whaledeck-desktop-session'], body, operation.signal)
      : await execute(body, operation.signal)
    reply(response, 200, result)
  } catch (error) {
    if (response.destroyed) return
    if (error instanceof Failure) reply(response, error.status, { code: error.code })
    else if (error instanceof SyntaxError) reply(response, 400, { code: 'FILE_REQUEST_INVALID' })
    else if (error.code === 'ENOENT' || error.code === 'ENOTDIR') reply(response, 404, { code: 'FILE_NOT_FOUND' })
    else if (error.code === 'EEXIST') reply(response, 409, { code: 'FILE_CHANGED' })
    else if (['ELOOP', 'EACCES', 'EPERM', 'EISDIR'].includes(error.code)) reply(response, 403, { code: 'FILE_TYPE_UNSUPPORTED' })
    else if (error.code === 'EDQUOT' || error.code === 'ENOSPC') reply(response, 507, { code: 'WORKSPACE_STORAGE_LIMIT' })
    else reply(response, 503, { code: 'FILE_UNAVAILABLE' })
  } finally {
    active -= 1
  }
})

process.umask(0o077)
server.maxConnections = 16
server.on('error', error => {
  console.error(`Desktop IDE bridge unavailable (${error.code ?? 'error'})`)
  process.exitCode = 1
})
server.listen(Socket, () => console.log('Desktop IDE bridge is ready.'))
for (const signal of ['SIGTERM', 'SIGINT']) process.once(signal, () => {
  debuggerSessions.close()
  server.close()
  server.closeAllConnections()
})
