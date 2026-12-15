import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { mkdtemp, readFile, rmdir, unlink, writeFile } from 'node:fs/promises'

const base = '/api/v1/websites/certificates'
const displayName = '本机证书验证'
const matches = (response, method, suffix) => response.request().method() === method && new URL(response.url()).pathname.startsWith(base + '/') && new URL(response.url()).pathname.endsWith(suffix)
const publicOnly = value => assert.ok(!/PRIVATE KEY|privateKeyPem|protectedKey/.test(JSON.stringify(value)), 'Public response contains a private key field')

async function open(page) {
  await page.goto(new URL('/websites', page.url()).href)
  return page.getByRole('region', { name: '网站证书', exact: true })
}

async function request(page, method, path, body, key) {
  return page.evaluate(async ({ method, path, body, key }) => {
    const csrf = await fetch('/api/v1/auth/csrf', { credentials: 'same-origin' })
    if (!csrf.ok) return { status: csrf.status }
    const token = await csrf.json()
    const response = await fetch(path, { method, credentials: 'same-origin', headers: { 'Content-Type': 'application/json', [token.headerName]: token.token, 'Idempotency-Key': key }, body: JSON.stringify(body) })
    return { status: response.status, data: response.ok ? await response.json() : null }
  }, { method, path, body, key })
}

async function inspectInstalledCertificate(page, panel, row, certificate, stage, read, expect) {
  const { id, version, information } = certificate
  const expiry = panel.getByRole('region', { name: '证书到期提醒', exact: true })
  const warning = expiry.getByRole('listitem').filter({ hasText: displayName })
  await expect(warning).toHaveCount(1)
  await expect(warning).toContainText(displayName + ' · v' + version)
  await expect(warning).toContainText(stage === 'Week' ? '7 天内到期' : '30 天内到期')
  const result = await read(page, base + '/expiry')
  assert.equal(result.status, 200)
  publicOnly(result.data)
  const matching = result.data.items.filter(item => item.certificateId === id)
  assert.equal(matching.length, 1)
  const [item] = matching
  assert.equal(item.version, version)
  assert.equal(item.isCurrent, true)
  assert.equal(item.stage, stage)
  assert.equal(Date.parse(item.notAfterUtc), Date.parse(information.notAfterUtc))
  assert.deepEqual(item.publishedSites, [])

  await row.getByRole('button', { name: '查看证书', exact: true }).click()
  const details = panel.getByRole('region', { name: '网站证书详情', exact: true })
  await expect(details).toContainText(information.sha256)
  const pending = page.waitForResponse(response => {
    const url = new URL(response.url())
    return response.request().method() === 'GET' && url.pathname === base + '/' + id + '/inspection' &&
      url.searchParams.get('expectedVersion') === String(version)
  })
  await details.getByRole('button', { name: '检查本机信任', exact: true }).click()
  const response = await pending
  assert.equal(response.status(), 200)
  const inspection = await response.json()
  publicOnly(inspection)
  assert.equal(inspection.certificateId, id)
  assert.equal(inspection.certificateVersion, version)
  const { report } = inspection
  assert.equal(report.leafSha256, information.sha256)
  assert.equal(report.systemChainTrusted, false)
  assert.ok(report.trustErrors.length > 0)
  assert.equal(report.trustStore, 'System')
  assert.equal(report.revocationMode, 'Offline')
  assert.equal(report.networkChecksPerformed, false)
  assert.equal(report.hostnameChecked, false)
  const summary = details.getByRole('region', { name: '本机证书检查结果' })
  await expect(summary).toContainText('检查版本：v' + version)
  await expect(summary).toContainText('本机签发链：不受信任或链无效')
  await expect(summary).toContainText('没有联网检查')
  await details.getByRole('button', { name: '关闭证书详情' }).click()

  const ordersResponse = page.waitForResponse(response => matches(response, 'GET', '/acme'))
  await panel.getByRole('button', { name: '查看签发订单' }).click()
  const orders = await ordersResponse
  assert.equal(orders.status(), 200)
  const history = await orders.json()
  assert.deepEqual(history.items, [])
  assert.equal(history.nextAfter, null)
  await expect(panel.getByRole('region', { name: 'ACME 签发订单' })).toContainText('还没有签发订单')
  await panel.getByRole('button', { name: '收起订单' }).click()
  return { item, inspection, orderCount: history.items.length, ordersStatus: orders.status() }
}

export async function verifyWebsiteCertificates({ page, read, expect, guest, lab, login }) {
  const nativeSetup = JSON.parse(guest('certificate-setup'))
  assert.equal(nativeSetup.passed, true)
  const panel = await open(page)
  await panel.getByRole('button', { name: '添加证书', exact: true }).click()
  await panel.getByText('导入 PEM', { exact: true }).click()
  const directory = await mkdtemp(lab + '/synthetic-certificate-')
  const keyPath = directory + '/key.pem', chainPath = directory + '/chain.pem'
  let privateKey, certificateChain
  try {
    execFileSync('openssl', ['req', '-x509', '-newkey', 'ec', '-pkeyopt', 'ec_paramgen_curve:P-256', '-nodes', '-days', '7', '-subj', '/CN=certificate-qa.test', '-addext', 'subjectAltName=DNS:certificate-qa.test', '-addext', 'basicConstraints=critical,CA:FALSE', '-addext', 'keyUsage=critical,digitalSignature', '-addext', 'extendedKeyUsage=serverAuth', '-keyout', keyPath, '-out', chainPath], { stdio: ['ignore', 'pipe', 'pipe'] })
    privateKey = await readFile(keyPath, 'utf8'); certificateChain = await readFile(chainPath, 'utf8')
  } finally {
    for (const path of [keyPath, chainPath]) await unlink(path).catch(error => { if (error.code !== 'ENOENT') throw error })
    await rmdir(directory)
  }
  await panel.getByLabel('证书名称', { exact: true }).fill(displayName)
  await panel.getByLabel('PEM 证书链', { exact: true }).fill(certificateChain)
  await panel.getByLabel('PEM 私钥', { exact: true }).fill(privateKey)
  const importedResponse = page.waitForResponse(response => matches(response, 'PUT', '/import'))
  await panel.getByRole('button', { name: '保存证书', exact: true }).click()
  const response = await importedResponse; assert.equal(response.status(), 200)
  const imported = await response.json(); publicOnly(imported)
  assert.equal(imported.certificate.version, 1); assert.equal(imported.certificate.origin, 'Imported')
  assert.equal(imported.certificate.information.trustValidated, false)
  const id = imported.certificate.id, importKey = response.request().headers()['idempotency-key']
  const importBody = { expectedVersion: 0, displayName, certificateChainPem: certificateChain, privateKeyPem: privateKey }
  const replay = await request(page, 'PUT', base + '/' + id + '/import', importBody, importKey)
  assert.equal(replay.status, 200); assert.equal(replay.data.replayed, true); assert.deepEqual(replay.data.certificate, imported.certificate); publicOnly(replay.data)
  const receipt = await read(page, base + '/changes/' + importKey)
  assert.equal(receipt.status, 200); assert.deepEqual(receipt.data.certificate, imported.certificate); publicOnly(receipt.data)
  const stored = await read(page, base + '/' + id)
  assert.equal(stored.status, 200); assert.equal(stored.data.keyState, 'stored'); publicOnly(stored.data)
  const nativeImported = JSON.parse(guest('certificate-imported'))
  assert.equal(nativeImported.passed, true); assert.equal(nativeImported.rows[0].id, id)
  assert.ok(!/PRIVATE KEY/.test(await page.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage }))), 'Private material found in browser storage')
  privateKey = undefined; importBody.privateKeyPem = undefined
  await expect(panel.getByRole('region', { name: '保存网站证书' })).toHaveCount(0)
  const row = panel.getByRole('row').filter({ hasText: displayName })
  await expect(row).toBeVisible()
  const authorization = [], paths = [base, base + '/' + id, base + '/changes/' + importKey]
  for (const path of paths) {
    const result = await read(page, path, 'omit'); assert.equal(result.status, 401); authorization.push({ role: 'anonymous', path, status: result.status })
  }
  for (const role of ['peer', 'denied']) {
    const other = await login(role, role === 'peer', 1440, 'dark')
    try {
      for (const path of paths) {
        const result = await read(other, path); assert.equal(result.status, 403); authorization.push({ role, path, status: result.status })
      }
      const denied = await request(other, 'POST', base + '/' + id + '/delete', { expectedVersion: 1, confirmed: true }, importKey)
      assert.equal(denied.status, 403); authorization.push({ role, method: 'POST', status: denied.status })
    } finally { await other.context().close() }
  }
  const importCheck = await inspectInstalledCertificate(page, panel, row, imported.certificate, 'Week', read, expect)
  await row.getByRole('button', { name: '替换证书', exact: true }).click()
  const editor = panel.getByRole('region', { name: '保存网站证书' })
  await expect(editor.getByRole('button', { name: '保存证书', exact: true })).toBeDisabled()
  await editor.getByText('我确认替换当前保存的证书。', { exact: true }).click()
  const replacedResponse = page.waitForResponse(response => matches(response, 'PUT', '/self-signed'))
  await editor.getByRole('button', { name: '保存证书', exact: true }).click()
  const replacedHttp = await replacedResponse; assert.equal(replacedHttp.status(), 200)
  const replaced = await replacedHttp.json(); publicOnly(replaced)
  assert.equal(replaced.certificate.id, id); assert.equal(replaced.certificate.version, 2)
  assert.equal(replaced.certificate.origin, 'SelfSigned'); assert.equal(replaced.certificate.information.trustValidated, false)
  const persisted = await read(page, base + '/' + id)
  assert.equal(persisted.status, 200); assert.equal(persisted.data.keyState, 'stored'); publicOnly(persisted.data)
  assert.equal(persisted.data.certificate.version, 2)
  assert.deepEqual(persisted.data.certificate.information, replaced.certificate.information)
  const replacementCheck = await inspectInstalledCertificate(page, panel, row, replaced.certificate, 'Month', read, expect)
  const native = JSON.parse(guest('certificate-replaced')); assert.equal(native.passed, true)
  assert.equal(native.rows[0].id, id)
  await page.screenshot({ path: lab + '/certificate-ui-preboot.png', animations: 'disabled' })
  const proof = { source: native.source, id, importKey, authorization, importCheck, replacementCheck, imported: imported.certificate, replaced: persisted.data.certificate, nativeSetup, nativeImported, native, syntheticPublicChainSha256: createHash('sha256').update(certificateChain).digest('hex'), realAuthentikAndPanel: true, postbootAccepted: false, httpsBindingAccepted: false }
  await writeFile(lab + '/certificate-ui-preboot-receipt.json', JSON.stringify(proof, null, 2) + '\n', { mode: 0o600, flag: 'wx' })
  return proof
}

export async function verifyWebsiteCertificatesReboot({ page, read, expect, guest, lab }) {
  const before = JSON.parse(await readFile(lab + '/certificate-ui-preboot-receipt.json', 'utf8'))
  const panel = await open(page)
  const result = await read(page, base + '/' + before.id)
  assert.equal(result.status, 200); assert.equal(result.data.keyState, 'stored'); assert.deepEqual(result.data.certificate, before.replaced); publicOnly(result.data)
  const oldReceipt = await read(page, base + '/changes/' + before.importKey)
  assert.equal(oldReceipt.status, 404, 'Receipts must remain bound to the original login')
  const native = JSON.parse(guest('certificate-postboot')); assert.equal(native.passed, true)
  const row = panel.getByRole('row').filter({ hasText: displayName })
  await expect(row).toBeVisible()
  const rebootCheck = await inspectInstalledCertificate(page, panel, row, before.replaced, 'Month', read, expect)
  assert.equal(rebootCheck.inspection.publicSha256, before.replacementCheck.inspection.publicSha256)
  await row.getByRole('button', { name: '删除', exact: true }).click()
  const deletion = panel.getByRole('region', { name: '删除网站证书' })
  await expect(deletion.getByRole('button', { name: '确认删除证书', exact: true })).toBeDisabled()
  await deletion.getByText('我确认删除这张证书。', { exact: true }).click()
  const deletedResponse = page.waitForResponse(response => matches(response, 'POST', '/delete'))
  await deletion.getByRole('button', { name: '确认删除证书', exact: true }).click()
  const response = await deletedResponse; assert.equal(response.status(), 200)
  const deleted = await response.json(); publicOnly(deleted)
  assert.equal(deleted.certificate.version, 3); assert.equal(deleted.certificate.state, 'Deleted')
  await expect(row).toHaveCount(0)
  const missing = await read(page, base + '/' + before.id); assert.equal(missing.status, 404)
  const remaining = await read(page, base + '/expiry')
  assert.equal(remaining.status, 200)
  assert.ok(!remaining.data.items.some(item => item.certificateId === before.id))
  await expect(panel.getByRole('region', { name: '证书到期提醒' }).getByText(displayName, { exact: false })).toHaveCount(0)
  const final = JSON.parse(guest('certificate-deleted')); assert.equal(final.passed, true)
  await page.screenshot({ path: lab + '/certificate-ui-postboot.png', animations: 'disabled' })
  const proof = { source: before.source, id: before.id, native, final, rebootCheck, removedFromExpiry: true, realRebootAndKeyringReopen: true, privateKeyRemovedOnDelete: true, postbootAccepted: true, httpsBindingAccepted: false }
  await writeFile(lab + '/certificate-ui-reboot-receipt.json', JSON.stringify(proof, null, 2) + '\n', { mode: 0o600, flag: 'wx' })
  return proof
}
