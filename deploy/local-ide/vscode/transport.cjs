'use strict'

const https = require('node:https')
const { createHash, randomBytes } = require('node:crypto')
const prefix = '/.well-known/whaledeck/local-ide/'

class TransportError extends Error {
  constructor(status, code) {
    super(code)
    this.status = status
    this.code = code
  }
}

function challenge() {
  const verifier = randomBytes(32).toString('hex')
  return { verifier, value: createHash('sha256').update(verifier).digest('hex') }
}

function request(origin, operation, body, access) {
  const content = JSON.stringify(body)
  return new Promise((resolve, reject) => {
    const req = https.request(new URL(prefix + operation, origin), {
      method: 'POST', signal: AbortSignal.timeout(12000), headers: {
        'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(content),
        ...(access ? { Authorization: 'Bearer ' + access } : {}),
      },
    }, response => {
      const chunks = []
      let length = 0
      response.on('data', chunk => {
        length += chunk.length
        if (length > 1024 * 1024) {
          response.destroy(new TransportError(502, 'RESPONSE_LIMIT'))
          return
        }
        chunks.push(chunk)
      })
      response.once('error', reject)
      response.once('end', () => {
        if (response.statusCode === 204) return resolve(null)
        let result
        try { result = JSON.parse(Buffer.concat(chunks).toString('utf8')) } catch {}
        if (response.statusCode !== 200 || !result || typeof result !== 'object') {
          reject(new TransportError(response.statusCode, result?.code ?? 'SESSION_UNAVAILABLE'))
          return
        }
        resolve(result)
      })
    })
    req.once('error', reject)
    req.end(content)
  })
}

async function redeem(pairing, verifier) {
  if (typeof pairing?.origin !== 'string' || pairing.origin.length > 254 ||
      !/^[A-Za-z0-9_-]{1,4096}$/.test(pairing?.pairingCode ?? '') ||
      !/^[a-f0-9]{64}$/.test(verifier) || !(Date.parse(pairing?.expiresAtUtc) > Date.now()))
    throw new TransportError(400, 'PAIRING_INVALID')
  const origin = new URL(pairing.origin)
  if (origin.protocol !== 'https:' || origin.origin !== pairing.origin)
    throw new TransportError(400, 'PAIRING_INVALID')

  const access = await request(origin, 'redeem', { pairingCode: pairing.pairingCode, verifier })
  if (!/^[A-Za-z0-9_-]{1,4096}$/.test(access?.accessToken ?? '') || !(Date.parse(access?.expiresAtUtc) > Date.now()))
    throw new TransportError(403, 'SESSION_UNAVAILABLE')
  return { request: (operation, body = {}) => request(origin, operation, body, access.accessToken) }
}

module.exports = { challenge, redeem }
