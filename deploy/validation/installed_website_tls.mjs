import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'

const displayName = '本机HTTPS验证'
const certificateName = '本机HTTPS验证证书'
const hostname = 'tls-qa.test'
const base = '/api/v1/websites'
const listener = { address: '127.0.0.1', port: 19088 }
const body = Buffer.from('<!doctype html><meta charset="utf-8"><title>WhaleDeck HTTPS QA</title><p>whaledeck-https-business-proof-v1</p>\n')
const bodySha256 = createHash('sha256').update(body).digest('hex')
const is = (response, method, path) => response.request().method() === method && new URL(response.url()).pathname === path
const publicOnly = value => assert.ok(!/PRIVATE KEY|privateKeyPem|protectedKey|certificateChainPem/.test(JSON.stringify(value)))

async function openSite(page, expect) {
  await page.goto(new URL('/websites', page.url()).href)
  const row = page.locator('tr.el-table__row').filter({ has: page.getByText(displayName, { exact: true }) })
  await expect(row).toHaveCount(1)
  await row.getByRole('button', { name: '查看', exact: true }).click()
  await expect(page.getByRole('region', { name: '网站详情' })).toContainText(displayName)
}

async function request(page, method, path, body, key) {
  return page.evaluate(async ({ method, path, body, key }) => {
    const csrf = await fetch('/api/v1/auth/csrf', { credentials: 'same-origin' })
    if (!csrf.ok) return { status: csrf.status }
    const token = await csrf.json()
    const response = await fetch(path, { method, credentials: 'same-origin', headers: {
      'Content-Type': 'application/json', [token.headerName]: token.token, 'Idempotency-Key': key,
    }, body: JSON.stringify(body) })
    return { status: response.status, data: response.ok ? await response.json() : null }
  }, { method, path, body, key })
}

async function waitApplied(page, read, expect, id, file = false) {
  let current
  const terminals = file ? ['Succeeded', 'Failed', 'Interrupted', 'Canceled', 'Cancelled', 'Unknown'] : ['Applied', 'Restored', 'Unknown', 'Cancelled']
  await expect.poll(async () => {
    const result = await read(page, (file ? '/api/v1/files/operations/' : base + '/publications/') + id)
    assert.equal(result.status, 200); current = result.data
    return terminals.includes(current.state)
  }, { timeout: 150000, intervals: [1500] }).toBe(true)
  assert.equal(current.state, file ? 'Succeeded' : 'Applied')
  return current
}

async function publish({ page, read, expect }, siteId, action, binding, replay = false) {
  await openSite(page, expect)
  const planned = page.waitForResponse(response => is(response, 'POST', base + '/' + siteId + '/publication-plans'))
  await page.getByRole('button', { name: action === 'Publish' ? '预览发布' : '预览停用', exact: true }).click()
  const response = await planned; assert.equal(response.status(), 200)
  const plan = await response.json(); assert.equal(plan.action, action); assert.deepEqual(plan.tls, binding)
  const confirm = page.getByRole('region', { name: '发布确认' })
  await confirm.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
  const queued = page.waitForResponse(value => is(value, 'POST', base + '/publication-plans/' + plan.id + '/confirm'))
  await confirm.getByRole('button', { name: '确认执行', exact: true }).click()
  const submitted = await queued; assert.equal(submitted.status(), 202)
  const payload = submitted.request().postDataJSON(); assert.equal(payload.confirmation, plan.confirmation); assert.equal(payload.confirmed, true)
  assert.equal(submitted.request().headers()['idempotency-key'], plan.id)
  const intent = await submitted.json(); assert.equal(intent.id, plan.id)
  await waitApplied(page, read, expect, intent.id)
  let replayed = false
  if (replay) {
    const result = await request(page, 'POST', base + '/publication-plans/' + plan.id + '/confirm', payload, plan.id)
    assert.equal(result.status, 202); assert.equal(result.data.id, intent.id); assert.equal(result.data.state, 'Applied')
    replayed = true
  }
  await expect(page.getByRole('region', { name: '发布任务' })).toContainText('配置已发布', { timeout: 30000 })
  return { id: intent.id, kind: action, state: 'Applied', sameConfirmationReplayed: replayed }
}

export async function verifyWebsiteTls(options) {
  const { page, read, expect, guest, lab } = options
  let phase = 'setup'
  const jobs = []
  const savePhase = () => writeFile(lab + '/website-tls-ui-phase.json', JSON.stringify({ phase, jobs }, null, 2) + '\n', { mode: 0o600 })
  assert.equal(JSON.parse(guest('website-tls-setup')).passed, true)
  const runtime = await read(page, base + '/runtime'); assert.equal(runtime.status, 200); assert.equal(runtime.data.supportsTls, true)
  phase = 'create-certificate'; await savePhase()
  await page.goto(new URL('/websites', page.url()).href)
  const certificates = page.getByRole('region', { name: '网站证书', exact: true })
  await certificates.getByRole('button', { name: '添加证书', exact: true }).click()
  const certificateEditor = certificates.getByRole('region', { name: '保存网站证书' })
  await certificateEditor.getByLabel('证书名称', { exact: true }).fill(certificateName)
  await certificateEditor.getByLabel('证书域名或 IP（每行一个）', { exact: true }).fill(hostname)
  const created = page.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/websites\/certificates\/[a-f0-9-]+\/self-signed$/.test(new URL(response.url()).pathname))
  await certificateEditor.getByRole('button', { name: '保存证书', exact: true }).click()
  const creation = await created; assert.equal(creation.status(), 200)
  const certificate = (await creation.json()).certificate; publicOnly(certificate)
  assert.equal(certificate.version, 1); assert.equal(certificate.origin, 'SelfSigned'); assert.equal(certificate.information.trustValidated, false)
  phase = 'create-draft'; await savePhase()
  await page.getByRole('button', { name: '创建静态网站', exact: true }).click()
  const editor = page.getByRole('region', { name: '编辑网站草稿' })
  await editor.getByLabel('网站名称', { exact: true }).fill(displayName)
  await editor.getByLabel('域名（最多 32 个）', { exact: true }).fill(hostname)
  const routes = editor.locator('.el-checkbox-group').first()
  await routes.getByText('127.0.0.1:19087', { exact: true }).click()
  await routes.getByText('127.0.0.1:19088', { exact: true }).click()
  await editor.getByText('启用 HTTPS', { exact: true }).click()
  const tlsEditor = editor.getByRole('region', { name: 'HTTPS 设置' })
  await expect(tlsEditor.getByRole('combobox', { name: 'HTTPS 证书', exact: true })).toBeEnabled()
  await tlsEditor.locator('.el-select').click()
  await page.getByRole('option', { name: certificateName + ' · v1', exact: true }).click()
  await expect(tlsEditor.locator('.el-select')).toContainText(certificateName + ' · v1')
  const tlsAddress = tlsEditor.getByRole('checkbox', { name: '127.0.0.1:19088', exact: true })
  if (!await tlsAddress.isChecked()) await tlsEditor.getByText('127.0.0.1:19088', { exact: true }).click()
  async function saveDraft(version) {
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/websites\/[a-f0-9-]+\/draft$/.test(new URL(response.url()).pathname))
    await editor.getByRole('button', { name: '保存草稿', exact: true }).click()
    const response = await pending; assert.equal(response.status(), 200)
    const input = response.request().postDataJSON()
    assert.deepEqual(input.tls, { certificateId: certificate.id, certificateVersion: version, listeners: [listener] })
    const draft = (await response.json()).draft
    assert.equal(draft.displayName, displayName); assert.equal(draft.contentRootId, 'whaledeck.files.sites')
    assert.deepEqual(draft.routing.listeners, [listener]); assert.deepEqual(draft.routing.hostnames, [hostname])
    assert.equal(draft.tls.certificateId, certificate.id); assert.equal(draft.tls.certificateVersion, version)
    assert.deepEqual(draft.tls.listeners, [listener]); assert.match(draft.tls.publicSha256, /^[a-f0-9]{64}$/)
    return draft
  }
  const draft = await saveDraft(1)
  const publicPath = draft.siteId.replaceAll('-', '') + '/public'
  async function contentStep(label, mode, expectedPath) {
    const panel = page.getByRole('region', { name: '内容准备' })
    await panel.getByRole('button', { name: '核对内容准备', exact: true }).click()
    await panel.getByRole('button', { name: '预览' + label, exact: true }).click()
    const confirm = panel.getByRole('region', { name: '内容操作确认' })
    await expect(confirm).toContainText('权限 ' + mode); await expect(confirm).toContainText(expectedPath)
    await confirm.getByText('确认只执行以上内容操作', { exact: true }).click()
    const queued = page.waitForResponse(response => is(response, 'POST', '/api/v1/files/operations'))
    await confirm.getByRole('button', { name: '确认内容操作', exact: true }).click()
    const response = await queued; assert.equal(response.status(), 202)
    const intent = await response.json(); await waitApplied(page, read, expect, intent.id, true)
    jobs.push({ id: intent.id, kind: label, state: 'Succeeded' })
    await expect(panel.getByRole('region', { name: '内容操作任务' })).toContainText('已完成'); await savePhase()
  }
  phase = 'content'; await savePhase()
  await contentStep('新建目录', '0755', draft.siteId.replaceAll('-', ''))
  await contentStep('新建目录', '0755', publicPath)
  const panel = page.getByRole('region', { name: '内容准备' })
  await panel.getByRole('button', { name: '核对内容准备', exact: true }).click()
  await panel.getByRole('button', { name: '打开网站内容目录', exact: true }).click()
  await expect(page.getByRole('heading', { name: '文件管理', exact: true })).toBeVisible()
  await expect(page.getByRole('navigation', { name: '面包屑' })).toContainText('public')
  await page.getByLabel('选择上传文件', { exact: true }).setInputFiles({ name: 'index.html', mimeType: 'text/html', buffer: body })
  const plannedUpload = page.waitForResponse(response => is(response, 'POST', '/api/v1/files/uploads/plan'))
  await page.getByRole('button', { name: '校验并上传', exact: true }).click()
  const uploadPlan = await plannedUpload; assert.equal(uploadPlan.status(), 200)
  const upload = uploadPlan.request().postDataJSON()
  assert.equal(upload.rootId, draft.contentRootId); assert.equal(upload.path, publicPath + '/index.html'); assert.equal(upload.sha256.toLowerCase(), bodySha256); assert.equal(upload.expectedVersion, 'ABSENT')
  await page.getByRole('dialog').getByRole('button', { name: '确认并上传', exact: true }).click()
  await expect(page.getByText('已发布', { exact: true })).toBeVisible({ timeout: 150000 })
  await openSite(page, expect)
  await contentStep('修改权限', '0644', publicPath + '/index.html')
  phase = 'publish-v1'; await savePhase()
  jobs.push(await publish(options, draft.siteId, 'Publish', draft.tls, true))
  const published = JSON.parse(guest('website-tls-published')); assert.equal(published.passed, true); assert.equal(published.site.siteId, draft.siteId)
  await page.screenshot({ path: lab + '/website-tls-ui-published.png', animations: 'disabled' })
  phase = 'replace-certificate'; await savePhase()
  await page.goto(new URL('/websites', page.url()).href)
  const row = certificates.getByRole('row').filter({ hasText: certificateName })
  await row.getByRole('button', { name: '替换证书', exact: true }).click()
  await expect(certificateEditor.getByRole('button', { name: '保存证书', exact: true })).toBeDisabled()
  await certificateEditor.getByText('我确认替换当前保存的证书。', { exact: true }).click()
  const replaced = page.waitForResponse(response => is(response, 'PUT', base + '/certificates/' + certificate.id + '/self-signed'))
  await certificateEditor.getByRole('button', { name: '保存证书', exact: true }).click()
  const replacement = await replaced; assert.equal(replacement.status(), 200)
  const v2 = (await replacement.json()).certificate; publicOnly(v2); assert.equal(v2.id, certificate.id); assert.equal(v2.version, 2)
  assert.notEqual(v2.information.sha256, certificate.information.sha256)
  await openSite(page, expect)
  const stalePlan = page.waitForResponse(response => is(response, 'POST', base + '/' + draft.siteId + '/publication-plans'))
  await page.getByRole('button', { name: '预览发布', exact: true }).click()
  assert.equal((await stalePlan).status(), 409)
  const oldStillServed = JSON.parse(guest('website-tls-replaced')); assert.equal(oldStillServed.passed, true)
  await page.getByRole('button', { name: '放弃本次预览', exact: true }).click()
  phase = 'choose-v2'; await savePhase()
  await page.getByRole('button', { name: '编辑草稿', exact: true }).click()
  await expect(tlsEditor.getByRole('combobox', { name: 'HTTPS 证书', exact: true })).toBeEnabled()
  await expect(editor.getByRole('button', { name: '保存草稿', exact: true })).toBeDisabled()
  await expect(tlsEditor.locator('.el-select')).not.toContainText(certificateName + ' · v2')
  await tlsEditor.locator('.el-select').click()
  await page.getByRole('option', { name: certificateName + ' · v2', exact: true }).click()
  await expect(tlsEditor.locator('.el-select')).toContainText(certificateName + ' · v2')
  const updated = await saveDraft(2)
  phase = 'publish-v2'; await savePhase()
  jobs.push(await publish(options, draft.siteId, 'Publish', updated.tls))
  const rotated = JSON.parse(guest('website-tls-rotated')); assert.equal(rotated.passed, true)
  await page.screenshot({ path: lab + '/website-tls-ui-rotated.png', animations: 'disabled' })
  phase = 'awaiting-real-reboot'; await savePhase()
  const proof = { source: rotated.source, siteId: draft.siteId, certificateId: certificate.id, binding: updated.tls, bodySha256, jobs,
    published, oldStillServed, rotated, realAuthentikAndPanel: true, staleDraftRejectedBeforeRoot: true, explicitCertificateVersionSelection: true, postbootAccepted: false, wholeTlsFeatureAccepted: false }
  publicOnly(proof)
  await writeFile(lab + '/website-tls-ui-preboot-receipt.json', JSON.stringify(proof, null, 2) + '\n', { mode: 0o600, flag: 'wx' })
  return proof
}

export async function verifyWebsiteTlsReboot(options) {
  const { page, read, expect, guest, lab } = options
  const before = JSON.parse(await readFile(lab + '/website-tls-ui-preboot-receipt.json', 'utf8'))
  await openSite(page, expect)
  const result = await read(page, base + '/' + before.siteId)
  assert.equal(result.status, 200); assert.deepEqual(result.data.publishedDraft.tls, before.binding)
  const native = JSON.parse(guest('website-tls-postboot')); assert.equal(native.passed, true)
  await page.screenshot({ path: lab + '/website-tls-ui-postboot.png', animations: 'disabled' })
  const unpublish = await publish(options, before.siteId, 'Unpublish', before.binding)
  const stopped = JSON.parse(guest('website-tls-unpublished')); assert.equal(stopped.passed, true)
  await openSite(page, expect)
  await page.getByText('仅删除草稿，保留内容文件和历史记录', { exact: true }).click()
  const deleting = page.waitForResponse(response => is(response, 'POST', base + '/' + before.siteId + '/draft/delete'))
  await page.getByRole('button', { name: '删除草稿', exact: true }).click()
  const deletion = await deleting; assert.equal(deletion.status(), 200); assert.equal((await deletion.json()).draft.state, 'DeletedDraft')
  await page.goto(new URL('/websites', page.url()).href)
  const certificates = page.getByRole('region', { name: '网站证书', exact: true })
  const row = certificates.getByRole('row').filter({ hasText: certificateName })
  await row.getByRole('button', { name: '删除', exact: true }).click()
  const confirm = certificates.getByRole('region', { name: '删除网站证书' })
  await confirm.getByText('我确认删除这张证书。', { exact: true }).click()
  const removing = page.waitForResponse(response => is(response, 'POST', base + '/certificates/' + before.certificateId + '/delete'))
  await confirm.getByRole('button', { name: '确认删除证书', exact: true }).click()
  const removed = await removing; assert.equal(removed.status(), 200)
  const certificate = (await removed.json()).certificate; publicOnly(certificate); assert.equal(certificate.state, 'Deleted'); assert.equal(certificate.version, 3)
  const final = JSON.parse(guest('website-tls-deleted')); assert.equal(final.passed, true)
  const proof = { ...before, native, unpublish, stopped, final, postbootAccepted: true, actualDifferentGuestBoot: true,
    unpublishRestoredOriginalHttpGeneration: true, deletedDraftAndApiKey: true, allAgentKeyCopiesDeleted: false }
  publicOnly(proof)
  await writeFile(lab + '/website-tls-ui-postboot-receipt.json', JSON.stringify(proof, null, 2) + '\n', { mode: 0o600, flag: 'wx' })
  return proof
}
