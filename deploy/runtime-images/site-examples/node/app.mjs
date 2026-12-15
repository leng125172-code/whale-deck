import { readFileSync } from 'node:fs'
import { createServer } from 'node:http'

if (process.argv[2] === '--health') {
  const response = await fetch('http://127.0.0.1:8080/healthz', { signal: AbortSignal.timeout(2000) })
  process.exit(response.ok && await response.text() === 'ok' ? 0 : 1)
}
const raw = process.env.BOX_CAPACITY ?? '12'
if (!/^[1-9][0-9]{0,5}$/.test(raw)) process.exit(2)
const capacity = Number(raw)
const assets = new Map([
  ['/', ['index.html', 'text/html']],
  ['/app.css', ['app.css', 'text/css']],
  ['/app.js', ['app.js', 'text/javascript']],
  ['/vue.js', ['vue.js', 'text/javascript']],
])
const server = createServer((req, res) => {
  const reply = (code, payload, type = 'application/json') => {
    res.writeHead(code, { 'Content-Type': type + '; charset=utf-8' })
    res.end(payload)
  }
  if (req.method !== 'GET') return reply(405, '')
  if (req.url === '/healthz') return reply(200, 'ok', 'text/plain')
  if (assets.has(req.url)) {
    const [file, type] = assets.get(req.url)
    return reply(200, readFileSync('/app/public/' + file), type)
  }
  if (req.url.split('?')[0] !== '/api/packing') return reply(404, '')
  const match = /^\/api\/packing\?pieces=([1-9][0-9]{0,5})$/.exec(req.url)
  if (!match) return reply(400, JSON.stringify({ error: 'invalid_quantity' }))
  const pieces = Number(match[1])
  reply(200, JSON.stringify({
    runtime: 'Node / Vue', pieces, capacity, boxes: Math.ceil(pieces / capacity),
    lastBox: (pieces - 1) % capacity + 1,
  }))
})
server.listen(8080, '0.0.0.0')
