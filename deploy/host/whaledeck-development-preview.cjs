#!/usr/lib/code-server/lib/node
'use strict'

const net = require('node:net')

const [slot, portText, ...extra] = process.argv.slice(2)
const port = Number(portText)
if (!/^[1-8]$/.test(slot ?? '') || !/^[1-9][0-9]{3,4}$/.test(portText ?? '') ||
    port < 1024 || port > 65535 || extra.length !== 0) {
  console.error('Usage: whaledeck-preview SLOT LOOPBACK_PORT')
  process.exit(2)
}

process.umask(0o077)
const socket = `/tmp/whaledeck-ide/preview-${slot}.sock`
const destination = { host: '127.0.0.1', port }
const server = net.createServer(client => {
  const application = net.connect(destination)
  const close = () => {
    client.destroy()
    application.destroy()
  }
  client.on('error', close)
  application.on('error', error => {
    close()
    if (error.code === 'ECONNREFUSED') stop('Application is no longer listening on its loopback port.')
  })
  client.on('close', close)
  application.on('close', close)
  client.pipe(application).pipe(client)
})
server.maxConnections = 64
server.on('error', error => {
  console.error(`Preview socket unavailable (${error.code ?? 'error'})`)
  process.exitCode = 1
})
const probe = net.connect(destination)
probe.once('error', () => stop('Start the application on its loopback port before opening the preview.'))
probe.once('connect', () => {
  probe.destroy()
  server.listen(socket, () => console.log(`Preview endpoint ${slot} is listening on its Unix socket.`))
})
function stop(error) {
  if (error && !process.exitCode) {
    console.error(error)
    process.exitCode = 1
  }
  probe.destroy()
  if (server.listening) server.close()
  // Active browser connections may outlive the listener.
  setTimeout(() => process.exit(process.exitCode ?? 0), 500).unref()
}
for (const signal of ['SIGINT', 'SIGTERM']) {
  process.once(signal, () => stop())
}
