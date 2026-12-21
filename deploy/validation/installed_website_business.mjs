import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { writeFile, readFile } from 'node:fs/promises'

const limits = Object.freeze({ maxConcurrentRequests: 8, downloadKiBPerSecond: 1024 })
export function verifyTransferLimits(value) {
  assert.deepEqual(value, limits)
  return value
}

const displayName = '本机网站验证'
const hostname = 'website-qa.test'
const body = Buffer.from('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>WhaleDeck website QA</title><p>whaledeck-website-business-proof-v1</p></html>\n')
const bodySha256 = createHash('sha256').update(body).digest('hex')
const uuid = value => typeof value === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(value)
const requestIs = (response, method, path) => response.request().method() === method && new URL(response.url()).pathname === path

const trafficPath = id => '/api/v1/websites/' + id + '/traffic'

function assertTraffic(report, siteId, version, status) {
  const { requests, bodyBytes, clientErrors, serverErrors, recent } = report
  assert.equal(report.siteId, siteId)
  assert.equal(report.publishedVersion, version)
  assert.equal(report.containerLineLimit, 256)
  assert.equal(report.hours, 24)
  assert.equal(report.order, 'recent')
  assert.equal(report.minDurationMs, 0)
  assert.equal(report.minBodyBytes, 0)
  assert.equal(report.status ?? null, status)
  assert.equal(report.statusClass ?? null, null)
  assert.ok(Number.isSafeInteger(requests) && requests >= 0 && requests <= 256)
  assert.ok(Number.isSafeInteger(bodyBytes) && bodyBytes >= 0)
  assert.equal(recent.length, Math.min(50, requests))
  const allowed = new Set(['siteId', 'publishedVersion', 'checkedAtUtc', 'hours', 'statusClass', 'status',
    'containerLineLimit', 'requests', 'bodyBytes', 'clientErrors', 'serverErrors', 'averageMs', 'recent',
    'order', 'minBodyBytes', 'minDurationMs', 'p95Ms'])
  assert.ok(Object.keys(report).every(k => allowed.has(k)), 'Unexpected fields in site statistics')
  assert.ok(Number.isFinite(Date.parse(report.checkedAtUtc)))
  for (const row of recent) {
    assert.deepEqual(Object.keys(row).sort(), ['atUtc', 'bodyBytes', 'durationMs', 'status'])
    assert.ok(Number.isFinite(Date.parse(row.atUtc)))
    assert.ok(Number.isSafeInteger(row.durationMs) && row.durationMs >= 0)
    assert.ok(Number.isSafeInteger(row.bodyBytes) && row.bodyBytes >= 0)
    assert.ok(Number.isSafeInteger(row.status) && row.status >= 100 && row.status <= 599)
    if (status !== null) assert.equal(row.status, status)
  }
  if (requests === 0) assert.equal(report.p95Ms, null)
  else {
    assert.ok(Number.isSafeInteger(report.p95Ms) && report.p95Ms >= 0)
    if (requests === recent.length) {
      const durations = recent.map(row => row.durationMs).sort((a, b) => a - b)
      assert.equal(report.p95Ms, durations[Math.ceil(requests * 0.95) - 1])
    }
  }
  if (status === 404) {
    assert.equal(clientErrors, requests)
    assert.equal(serverErrors, 0)
    // These isolated tests generate fewer than 50 missing requests. Verify the complete sum.
    assert.equal(recent.length, requests)
    assert.equal(bodyBytes, recent.reduce((sum, row) => sum + row.bodyBytes, 0))
  }
}

export function verifyTrafficDelta(before, all, filtered, native) {
  const { siteId, publication, missingRequest } = native
  assert.ok(uuid(siteId) && publication.active && publication.siteId === siteId)
  const version = publication.publishedVersion
  assert.ok(Number.isSafeInteger(version) && version > 0)
  assert.equal(missingRequest.status, 404)
  assert.ok(Number.isSafeInteger(missingRequest.bodyBytes) && missingRequest.bodyBytes > 0)
  assert.equal(missingRequest.generation, publication.generation)
  assert.equal(native.nativeHttp.status, 200)
  assert.equal(native.nativeHttp.bodySha256, bodySha256)
  assertTraffic(before, siteId, version, 404)
  assertTraffic(all, siteId, version, null)
  assertTraffic(filtered, siteId, version, 404)
  assert.ok(all.recent.some(row => row.status === 200 && row.bodyBytes === body.length))
  assert.equal(filtered.requests, before.requests + 1)
  assert.equal(filtered.bodyBytes, before.bodyBytes + missingRequest.bodyBytes)
  assert.equal(filtered.recent[0].bodyBytes, missingRequest.bodyBytes)
  assert.ok(all.clientErrors >= filtered.requests && all.bodyBytes >= filtered.bodyBytes + body.length)
  return { publishedVersion: version, requests: all.requests, before404: before.requests,
    after404: filtered.requests, beforeBytes: before.bodyBytes, afterBytes: filtered.bodyBytes,
    missingBytes: missingRequest.bodyBytes }
}

export function verifyTrafficSearch(filtered, sorted, empty) {
  const descending = [...filtered.recent].sort((a, b) => b.durationMs - a.durationMs)
  assert.ok(descending.length > 0)
  const expected = { ...filtered, order: 'slowest', recent: descending }
  for (const value of [sorted, empty]) assert.ok(Number.isFinite(Date.parse(value.checkedAtUtc)))
  assert.deepEqual(sorted, { ...expected, checkedAtUtc: sorted.checkedAtUtc })
  assert.deepEqual(empty, {
    ...filtered, checkedAtUtc: empty.checkedAtUtc, minBodyBytes: 1024,
    requests: 0, clientErrors: 0, bodyBytes: 0, averageMs: null, p95Ms: null, recent: [],
  })
}

export function verifyHomepageReport(value, native) {
  assert.deepEqual(Object.keys(value).sort(), ['checkedAtUtc', 'hostnameIndex', 'listenerIndex', 'observation', 'publishedVersion', 'siteId'])
  assert.ok(uuid(native.siteId) && native.publication.active)
  assert.equal(value.siteId, native.siteId)
  assert.equal(value.publishedVersion, native.publication.publishedVersion)
  assert.equal(value.listenerIndex, 0)
  assert.equal(value.hostnameIndex, 0)
  assert.ok(Number.isFinite(Date.parse(value.checkedAtUtc)))
  assert.equal(native.nativeHttp.status, 200)
  assert.equal(native.nativeHttp.bodySha256, bodySha256)
  const { elapsedMs } = value.observation
  assert.ok(Number.isSafeInteger(elapsedMs) && elapsedMs >= 0 && elapsedMs <= 15000)
  assert.deepEqual(value.observation, { result: 'Response', status: 200, tls: false, elapsedMs })
  return value.observation
}

export function verifyAvailability(data, id, version, state) {
  assert.deepEqual(Object.keys(data).sort(), ['checkedAtUtc','consecutiveFailures','dueAtUtc','hostnameIndex',
    'lastResult','lastStatus','listenerIndex','publishedVersion','revision','siteId','state'])
  assert.equal(data.siteId, id)
  assert.equal(data.publishedVersion, version)
  assert.equal(data.state, state)
  assert.equal(data.revision, state === 'Disabled' ? 0 : 1)
  assert.equal(data.hostnameIndex, 0)
  assert.equal(data.listenerIndex, 0)
  assert.equal(data.consecutiveFailures, 0)
  assert.equal(data.lastResult, state === 'Up' ? 'Response' : null)
  assert.equal(data.lastStatus, state === 'Up' ? 200 : null)
  if (state === 'Disabled') assert.equal(data.dueAtUtc, null)
  else assert.ok(Number.isFinite(Date.parse(data.dueAtUtc)))
  if (state === 'Up') {
    assert.equal(Date.parse(data.dueAtUtc) - Date.parse(data.checkedAtUtc), 300000)
  } else assert.equal(data.checkedAtUtc, null)
  return { state, revision: data.revision, checkedAtUtc: data.checkedAtUtc, lastStatus: data.lastStatus }
}

// A failed check must stay failed. Keep only the known status codes, never the raw response.
export function availabilityDiagnostic(data) {
  const state = ['Up', 'Down', 'Indeterminate', 'Paused', 'Pending', 'Disabled'].includes(data?.state)
    ? data.state : 'Unknown'
  const issue = ['AdministratorRequired', 'RuntimeChanged', 'AuthorizationRequired', 'IdentityUnavailable']
    .includes(data?.issueCode) ? data.issueCode : null
  const pausedAt = typeof data?.pausedAtUtc === 'string' ? Date.parse(data.pausedAtUtc) : NaN
  return { state, issue, pausedAtUtc: state === 'Paused' && Number.isFinite(pausedAt)
    ? new Date(pausedAt).toISOString() : null }
}

// An unchanged HTTP 200 can be the last sample saved before the reboot.
// Require a second, newer observation while this boot is running.
export async function waitForScheduledSample(initial, id, version, refresh) {
  const baseline = verifyAvailability(initial, id, version, 'Up')
  for (let attempt = 1; attempt <= 39; attempt++) {
    const current = verifyAvailability(await refresh(), id, version, 'Up')
    const delta = Date.parse(current.checkedAtUtc) - Date.parse(baseline.checkedAtUtc)
    assert.ok(delta >= 0, 'Scheduled check time moved backwards')
    if (delta > 0) return { baseline, current, attempt }
  }
  assert.fail('No new scheduled homepage check after reboot')
}

export async function checkSchedule({page, read, expect, lab}, id, version, verb) {
  const path = '/api/v1/websites/' + id + '/availability'
  const view = page.getByRole('region', { name: '首页自动检查', exact: true })
  const load = page.waitForResponse(response => requestIs(response, 'GET', path))
  await page.getByRole('button', { name: '首页自动检查', exact: true }).click()
  const initial = await load
  assert.equal(initial.status(), 200)
  assert.match(initial.headers()['cache-control'] || '', /no-store/i)
  if (verb === 'website-postboot') {
    let current = await initial.json()
    try {
      const sample = await waitForScheduledSample(current, id, version, async () => {
        // Five-minute schedule plus a worker poll and request timeout. Never run a manual check.
        await page.waitForTimeout(10000)
        const [refreshed] = await Promise.all([
          page.waitForResponse(reply => requestIs(reply, 'GET', path)),
          view.getByRole('button', { name: '刷新检查状态', exact: true }).click(),
        ])
        assert.equal(refreshed.status(), 200)
        assert.match(refreshed.headers()['cache-control'] || '', /no-store/i)
        current = await refreshed.json()
        return current
      })
      await expect(view).toHaveAttribute('aria-busy', 'false')
      await expect(view).toContainText('HTTP 200')
      return { availability: sample.current, initialPostbootCheck: sample.baseline, postbootRefreshCount: sample.attempt }
    } catch (error) {
      await writeFile(lab + '/availability-postboot-diagnostic.json',
        JSON.stringify(availabilityDiagnostic(current)) + '\n', { mode: 0o600, flag: 'wx' })
      throw error
    }
  }
  const disabled = verifyAvailability(await initial.json(), id, version, 'Disabled')
  if (verb === 'website-published') return { availability: disabled }
  assert.equal(verb, 'website-republished')
  const changed = page.waitForResponse(response => requestIs(response, 'PUT', path))
  await view.getByRole('button', { name: '开启自动检查' }).click()
  const reply = await changed
  assert.equal(reply.status(), 200)
  assert.deepEqual(reply.request().postDataJSON(), { publishedVersion: version, revision: 0, listenerIndex: 0, hostnameIndex: 0, enabled: true })
  verifyAvailability(await reply.json(), id, version, 'Pending')
  await expect(view).toContainText('等待首次检查')
  const end = Date.now() + 100000
  while (Date.now() < end) {
    await page.waitForTimeout(3000)
    const next = await read(page, path)
    assert.equal(next.status, 200)
    if (next.data.state === 'Pending') {
      verifyAvailability(next.data, id, version, 'Pending')
      continue
    }
    const result = verifyAvailability(next.data, id, version, 'Up')
    await view.getByRole('button', { name: '刷新检查状态' }).click()
    await expect(view).toContainText('HTTP 200')
    return { availability: result }
  }
  assert.fail('Scheduled homepage check did not finish')
}

// Keep only the Kestrel request identifier. Response details may contain private data.
export async function requireTrafficResponse(response, step, lab) {
  assert.ok(['open', 'filter-404', 'slowest'].includes(step))
  const status = response.status()
  if (status !== 200) {
    const problem = status === 503 ? await response.json().catch(() => null) : null
    const trace = problem?.code === 'WEBSITE_RUNTIME_UNAVAILABLE' ? problem.traceId : null
    const traceId = typeof trace === 'string' && /^[A-Z0-9]{13}:[A-F0-9]{8}$/.test(trace) ? trace : null
    const failure = { step, status, traceId }
    await writeFile(lab + '/website-traffic-failure.json', JSON.stringify(failure) + '\n', { flag: 'wx', mode: 0o600 })
    assert.fail('Website traffic ' + step + ' failed with HTTP ' + status)
  }
  assert.match(response.headers()['cache-control'] || '', /no-store/i)
  return response.json()
}

async function measureTraffic({ page, read, expect, guest, lab }, id, verb) {
  const path = trafficPath(id)
  const before = await read(page, path + '?hours=24&status=404')
  assert.equal(before.status, 200)
  // The guest makes exactly one missing request on the published host, plus an unrelated host's 404.
  const native = JSON.parse(guest(verb))
  verifyTransferLimits(native.transferLimits)
  assert.equal(native.siteId, id)
  const panel = page.getByRole('region', { name: '网站访问统计' })
  await expect(panel).toHaveCount(0)
  const query = async (step, status, order, click) => {
    const reply = page.waitForResponse(response => requestIs(response, 'GET', path) &&
      new URL(response.url()).searchParams.get('status') === status &&
      new URL(response.url()).searchParams.get('order') === order)
    await click()
    return requireTrafficResponse(await reply, step, lab)
  }
  const all = await query('open', null, null, () => page.getByRole('button', { name: '查看访问统计', exact: true }).click())
  await expect(panel).toContainText('平均耗时')
  await expect(panel).toContainText('耗时 P95')
  await panel.locator('.el-select').filter({ has: page.getByRole('combobox', { name: '响应状态' }) }).click()
  const filtered = await query('filter-404', '404', null, () => page.getByRole('option', { name: '404', exact: true }).click())
  const evidence = verifyTrafficDelta(before.data, all, filtered, native)
  await panel.getByText('查看最近 ' + filtered.requests + ' 条记录', { exact: true }).click()
  await expect(panel.getByRole('cell', { name: '404', exact: true })).toHaveCount(filtered.requests)
  await panel.screenshot({ path: lab + '/' + verb + '-traffic.png', animations: 'disabled' })
  const sort = panel.locator('.el-select').filter({ has: page.getByRole('combobox', { name: '记录排序' }) })
  await sort.click()
  const sorted = await query('slowest', '404', 'slowest', () => page.getByRole('option', { name: '最慢优先', exact: true }).click())
  await expect(panel).toContainText('查看最慢的 ' + filtered.requests + ' 条记录')
  assert.ok(filtered.recent.every(row => row.bodyBytes < 1024))
  const empty = await read(page, path + '?status=404&minBodyBytes=1024')
  assert.equal(empty.status, 200)
  verifyTrafficSearch(filtered, sorted, empty.data)
  await panel.getByRole('button', { name: '收起统计' }).click()
  await expect(panel).toHaveCount(0)
  const homepage = page.getByRole('region', { name: '首页检查' })
  const checked = page.waitForResponse(response => requestIs(response, 'POST', '/api/v1/websites/' + id + '/homepage-checks'))
  await homepage.getByRole('button', { name: '检查首页', exact: true }).click()
  const response = await checked
  assert.equal(response.status(), 200)
  assert.deepEqual(response.request().postDataJSON(), {
    publishedVersion: native.publication.publishedVersion, listenerIndex: 0, hostnameIndex: 0,
  })
  evidence.homepage = verifyHomepageReport(await response.json(), native)
  await expect(homepage).toContainText('首页正常')
  await expect(homepage).toContainText('HTTP 200')
  evidence.transferLimits = native.transferLimits
  Object.assign(evidence, await checkSchedule({page, read, expect, lab}, id, evidence.publishedVersion, verb))
  await homepage.screenshot({ path: lab + '/' + verb + '-homepage.png', animations: 'disabled' })
  return { native, evidence }
}

async function openSite(page, expect) {
  await page.goto(new URL('/websites', page.url()).href)
  const row = page.locator('tr.el-table__row').filter({ has: page.getByText(displayName, { exact: true }) })
  await expect(row).toHaveCount(1)
  await row.getByRole('button', { name: '查看', exact: true }).click()
  await expect(page.getByRole('region', { name: '网站详情' })).toContainText(displayName)
}

export async function verifyRoutingCopyPreview(page, expect, draft) {
  const writes = []
  const track = request => {
    if (new URL(request.url()).pathname.startsWith('/api/v1/websites/') &&
        !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) writes.push(request.method())
  }
  page.on('request', track)
  try {
    const [file] = await Promise.all([
      page.waitForEvent('download'),
      page.getByRole('button', { name: '导出草稿路由', exact: true }).click(),
    ])
    let bytes
    try {
      assert.equal(file.suggestedFilename(), 'website-routing-v' + draft.version + '.json')
      bytes = await readFile(await file.path())
    } finally { await file.delete() }
    assert.ok(bytes.length > 0 && bytes.length <= 65536)
    const { hostnames, transferLimits, listeners } = draft.routing
    assert.deepEqual(JSON.parse(bytes.toString('utf8')), {
      format: 'whaledeck.static-routing.v1', displayName: draft.displayName, hostnames,
      isDefault: false, allowHttp01: false, httpsRedirect: null, transferLimits,
      listeners: listeners.map(({ address, port }) => ({ address, port, tls: false })),
    })
    const [chooser] = await Promise.all([
      page.waitForEvent('filechooser'),
      page.getByRole('button', { name: '导入路由草稿', exact: true }).click(),
    ])
    await chooser.setFiles({ name: file.suggestedFilename(), mimeType: 'application/json', buffer: bytes })
    const editor = page.getByRole('region', { name: '编辑网站草稿' })
    await expect(editor.getByRole('heading', { name: '创建静态网站' })).toBeVisible()
    for (const [name, value] of [
      ['网站名称', draft.displayName], ['域名（最多 32 个）', hostnames.join('\n')],
      ['全站并发请求数', transferLimits.maxConcurrentRequests],
      ['单个请求的下载速度', transferLimits.downloadKiBPerSecond],
    ]) await expect(editor.getByLabel(name, { exact: true })).toHaveValue(String(value))
    const label = listeners[0].address + ':' + listeners[0].port
    const choice = editor.getByRole('checkbox', { name: label, exact: true })
    await expect(choice).toHaveCount(1)
    await expect(choice).not.toBeChecked()
    const save = editor.getByRole('button', { name: '保存草稿', exact: true })
    await expect(save).toBeDisabled()
    await editor.getByText(label, { exact: true }).click()
    await expect(save).toBeEnabled()
    await editor.getByRole('button', { name: '关闭编辑', exact: true }).click()
    await expect(editor).toHaveCount(0)
    assert.deepEqual(writes, [])
    return { version: draft.version, bytes: bytes.length, previewOnly: true, writes: writes.length }
  } finally { page.off('request', track) }
}

export async function verifyWebsiteBusiness({ page, read, expect, guest, lab, login, migration }) {
  // Only a fresh, isolated QA guest can run either side of this test.
  if (migration) assert.ok(['export', 'restore'].includes(migration.mode))
  const tools = migration ? await import('./installed_website_migration.mjs') : null
  const transfer = migration?.mode === 'restore' ? await tools.readMigrationExport(migration.directory, body) : null
  let migrationProof = null
  const jobs = [], authorization = [], traffic = []
  let phase = 'setup'
  async function savePhase() {
    await writeFile(lab + '/website-ui-phase.json', JSON.stringify({ phase, jobs, authorization }, null, 2) + '\n', { mode: 0o600 })
  }
  async function status(id, path, successful, terminals) {
    let current
    await expect.poll(async () => {
      const result = await read(page, path + id)
      assert.equal(result.status, 200)
      current = result.data
      return terminals.includes(current.state)
    }, { timeout: 150000, intervals: [1500] }).toBe(true)
    assert.equal(current.state, successful, 'Real website or content operation did not succeed')
    return current
  }
  assert.equal(JSON.parse(guest('website-setup')).prepared, true)
  phase = 'draft'; await savePhase()
  await page.goto(new URL('/websites', page.url()).href)
  const editor = page.getByRole('region', { name: '编辑网站草稿' })
  if (transfer) {
    await tools.importSiteDraft(page, expect, transfer)
  } else {
    await page.getByRole('button', { name: '创建静态网站', exact: true }).click()
    await editor.getByLabel('网站名称', { exact: true }).fill(displayName)
    await editor.getByLabel('域名（最多 32 个）', { exact: true }).fill(hostname)
    await editor.getByLabel('全站并发请求数', { exact: true }).fill(String(limits.maxConcurrentRequests))
    await editor.getByLabel('单个请求的下载速度', { exact: true }).fill(String(limits.downloadKiBPerSecond))
  }
  const saved = page.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/websites\/[a-f0-9-]+\/draft$/.test(new URL(response.url()).pathname))
  await editor.getByRole('button', { name: '保存草稿', exact: true }).click()
  const savedResponse = await saved; assert.equal(savedResponse.status(), 200)
  const { draft, revisionId } = await savedResponse.json()
  assert.ok(uuid(draft.siteId)); assert.equal(draft.displayName, displayName)
  assert.equal(draft.contentRootId, 'whaledeck.files.sites')
  assert.deepEqual(draft.routing.listeners, [{ address: '127.0.0.1', port: 19087 }])
  assert.deepEqual(draft.routing.hostnames, [hostname])
  verifyTransferLimits(savedResponse.request().postDataJSON().transferLimits)
  verifyTransferLimits(draft.routing.transferLimits)
  assert.ok(uuid(revisionId))
  const saveKey = savedResponse.request().headers()['idempotency-key']
  assert.ok(uuid(saveKey))
  phase = 'draft-receipt'; await savePhase()
  const draftReceipt = await page.evaluate(async ({ siteId, key }) => {
    const reply = await fetch('/api/v1/websites/' + siteId + '/draft/receipt', {
      method: 'GET', credentials: 'same-origin', cache: 'no-store', redirect: 'error',
      headers: { 'Idempotency-Key': key, Accept: 'application/json' },
    })
    if (reply.status !== 200 || !reply.headers.get('cache-control')?.includes('no-store'))
      throw new Error('Installed draft receipt unavailable')
    const data = await reply.json()
    if (Object.keys(data).length !== 3) throw new Error('Unexpected draft receipt fields')
    return { siteId: data.siteId, revisionId: data.revisionId, version: data.version }
  }, { siteId: draft.siteId, key: saveKey })
  assert.deepEqual(draftReceipt, { siteId: draft.siteId, revisionId, version: 1 })
  assert.equal(draft.version, draftReceipt.version)
  const publicPath = draft.siteId.replaceAll('-', '') + '/public'
  const paths = ['/api/v1/websites', '/api/v1/websites/runtime', '/api/v1/websites/' + draft.siteId, trafficPath(draft.siteId)]
  for (const path of paths) {
    const result = await read(page, path, 'omit'); assert.equal(result.status, 401)
    authorization.push({ role: 'anonymous', path, status: result.status })
  }
  for (const role of ['peer', 'denied']) {
    const other = await login(role, role === 'peer', 1440, 'dark')
    try {
      for (const path of paths) {
        const result = await read(other, path); assert.equal(result.status, 403)
        authorization.push({ role, path, status: result.status })
      }
      await other.goto(new URL('/websites', other.url()).href)
      await expect(other).toHaveURL(/\/forbidden$/)
    } finally { await other.context().close() }
  }
  async function contentStep(label, mode, expectedPath) {
    const panel = page.getByRole('region', { name: '内容准备' })
    await panel.getByRole('button', { name: '核对内容准备', exact: true }).click()
    await panel.getByRole('button', { name: '预览' + label, exact: true }).click()
    const confirm = panel.getByRole('region', { name: '内容操作确认' })
    await expect(confirm).toContainText('权限 ' + mode)
    await expect(confirm).toContainText(expectedPath)
    await confirm.getByText('确认只执行以上内容操作', { exact: true }).click()
    const submitted = page.waitForResponse(response => requestIs(response, 'POST', '/api/v1/files/operations'))
    await confirm.getByRole('button', { name: '确认内容操作', exact: true }).click()
    const response = await submitted; assert.equal(response.status(), 202)
    const intent = await response.json(); assert.ok(uuid(intent.id))
    const result = await status(intent.id, '/api/v1/files/operations/', 'Succeeded', ['Succeeded', 'Failed', 'Interrupted', 'Canceled', 'Cancelled', 'Unknown'])
    jobs.push({ id: intent.id, kind: label, state: result.state })
    await expect(panel.getByRole('region', { name: '内容操作任务' })).toContainText('已完成')
    await savePhase()
  }
  phase = 'routing-copy-preview'; await savePhase()
  await openSite(page, expect)
  const routingCopyPreview = await verifyRoutingCopyPreview(page, expect, draft)
  phase = 'create-directories'; await savePhase()
  await contentStep('新建目录', '0755', draft.siteId.replaceAll('-', ''))
  async function migrationFolder() {
    await openSite(page, expect)
    const panel = page.getByRole('region', { name: '内容准备' })
    await buttonForMigration(panel, '核对内容准备')
    await buttonForMigration(panel, '迁移网站文件')
    await expect(page.getByRole('region', { name: '迁移网站文件' })).toBeVisible()
  }
  async function buttonForMigration(panel, name) {
    await panel.getByRole('button', { name, exact: true }).click()
  }
  if (transfer) {
    phase = 'restore-website-archive'; await savePhase()
    await migrationFolder()
    migrationProof = await tools.restoreSite({ page, read, expect, draft, transfer })
  } else {
    await contentStep('新建目录', '0755', publicPath)
    const panel = page.getByRole('region', { name: '内容准备' })
    await panel.getByRole('button', { name: '核对内容准备', exact: true }).click()
    phase = 'upload-homepage'; await savePhase()
    await panel.getByRole('button', { name: '打开网站内容目录', exact: true }).click()
    await expect(page.getByRole('heading', { name: '文件管理', exact: true })).toBeVisible()
    await expect(page.getByRole('navigation', { name: '面包屑' })).toContainText('public')
    await page.getByLabel('选择上传文件', { exact: true }).setInputFiles({ name: 'index.html', mimeType: 'text/html', buffer: body })
    const plannedUpload = page.waitForResponse(response => requestIs(response, 'POST', '/api/v1/files/uploads/plan'))
    await page.getByRole('button', { name: '校验并上传', exact: true }).click()
    const uploadPlan = await plannedUpload; assert.equal(uploadPlan.status(), 200)
    const input = uploadPlan.request().postDataJSON()
    assert.equal(input.rootId, draft.contentRootId); assert.equal(input.path, publicPath + '/index.html')
    assert.equal(input.sha256.toLowerCase(), bodySha256); assert.equal(input.expectedVersion, 'ABSENT')
    await page.getByRole('dialog').getByRole('button', { name: '确认并上传', exact: true }).click()
    await expect(page.getByText('已发布', { exact: true })).toBeVisible({ timeout: 150000 })
    await expect(page.getByText('index.html', { exact: true })).toBeVisible()
    await openSite(page, expect)
    phase = 'homepage-permission'; await savePhase()
    await contentStep('修改权限', '0644', publicPath + '/index.html')
    if (migration?.mode === 'export') {
      phase = 'export-website-archive'; await savePhase()
      await migrationFolder()
      migrationProof = await tools.exportSite({ page, read, expect, draft, lab, body })
    }
  }
  const content = JSON.parse(guest('website-content')); assert.equal(content.siteId, draft.siteId)
  async function publish(action, verb) {
    phase = action; await savePhase()
    await openSite(page, expect)
    const planned = page.waitForResponse(response => requestIs(response, 'POST', '/api/v1/websites/' + draft.siteId + '/publication-plans'))
    await page.getByRole('button', { name: action === 'Publish' ? '预览发布' : '预览停用', exact: true }).click()
    const response = await planned; assert.equal(response.status(), 200)
    const plan = await response.json(); assert.ok(uuid(plan.id)); assert.equal(plan.action, action)
    verifyTransferLimits(plan.transferLimits)
    const confirm = page.getByRole('region', { name: '发布确认' })
    if (action === 'Publish') await expect(confirm).toContainText('全站最多同时处理 8 个请求，单个请求限速 1024 KiB/s')
    await confirm.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
    const queued = page.waitForResponse(value => requestIs(value, 'POST', '/api/v1/websites/publication-plans/' + plan.id + '/confirm'))
    await confirm.getByRole('button', { name: '确认执行', exact: true }).click()
    const submitted = await queued; assert.equal(submitted.status(), 202)
    const payload = submitted.request().postDataJSON()
    assert.equal(payload.confirmation, plan.confirmation); assert.equal(payload.confirmed, true)
    assert.equal(submitted.request().headers()['idempotency-key'], plan.id)
    const intent = await submitted.json(); assert.equal(intent.id, plan.id)
    const result = await status(intent.id, '/api/v1/websites/publications/', 'Applied', ['Applied', 'Restored', 'Unknown', 'Cancelled'])
    jobs.push({ id: intent.id, kind: action, state: result.state }); await savePhase()
    await expect(page.getByRole('region', { name: '发布任务' })).toContainText('配置已发布', { timeout: 30000 })
    let native
    if (action === 'Publish') {
      await openSite(page, expect)
      const sample = await measureTraffic({ page, read, expect, guest, lab }, draft.siteId, verb)
      native = sample.native
      traffic.push(sample.evidence)
    } else {
      native = JSON.parse(guest(verb))
      assert.equal(native.siteId, draft.siteId)
      assert.equal((await read(page, trafficPath(draft.siteId))).status, 404)
    }
    await page.screenshot({ path: lab + '/website-ui-' + verb + '.png', fullPage: false, animations: 'disabled' })
    return native
  }
  await publish('Publish', 'website-published')
  await publish('Unpublish', 'website-unpublished')
  const final = await publish('Publish', 'website-republished')
  phase = 'awaiting-real-reboot'; await savePhase()
  const receipt = { source: final.source, siteId: draft.siteId, draftReceipt, routingCopyPreview, ...(migrationProof ? { migrationProof } : {}), bodySha256, authorization, jobs, traffic, realWebsiteUiWorkflow: true,
    actualBffWorkerAgentNativeHttp: true, originalRuntimeKept: true, postbootAccepted: false, wholeWebsiteFeatureAccepted: false }
  await writeFile(lab + '/website-ui-preboot-receipt.json', JSON.stringify(receipt, null, 2) + '\n', { mode: 0o600, flag: 'wx' })
  return receipt
}

export async function verifyWebsiteBusinessReboot({ page, read, expect, guest, lab }) {
  const before = JSON.parse(await readFile(lab + '/website-ui-preboot-receipt.json', 'utf8'))
  await openSite(page, expect)
  const result = await read(page, '/api/v1/websites/' + before.siteId)
  assert.equal(result.status, 200); assert.equal(result.data.draft.displayName, displayName)
  assert.ok(result.data.publishedDraft)
  verifyTransferLimits(result.data.draft.routing.transferLimits)
  verifyTransferLimits(result.data.publishedDraft.routing.transferLimits)
  const { native, evidence } = await measureTraffic({ page, read, expect, guest, lab }, before.siteId, 'website-postboot')
  assert.equal(evidence.publishedVersion, before.traffic[1].publishedVersion)
  assert.ok(Date.parse(evidence.initialPostbootCheck.checkedAtUtc) >= Date.parse(before.traffic[1].availability.checkedAtUtc))
  assert.ok(Date.parse(evidence.availability.checkedAtUtc) > Date.parse(evidence.initialPostbootCheck.checkedAtUtc))
  await page.screenshot({ path: lab + '/website-ui-postboot.png', fullPage: false, animations: 'disabled' })
  const planned = page.waitForResponse(response => requestIs(response, 'POST', '/api/v1/websites/' + before.siteId + '/publication-plans'))
  await page.getByRole('button', { name: '预览停用', exact: true }).click()
  const planResponse = await planned; assert.equal(planResponse.status(), 200)
  const plan = await planResponse.json(); assert.equal(plan.action, 'Unpublish')
  verifyTransferLimits(plan.transferLimits)
  const confirm = page.getByRole('region', { name: '发布确认' })
  await confirm.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
  const queued = page.waitForResponse(response => requestIs(response, 'POST', '/api/v1/websites/publication-plans/' + plan.id + '/confirm'))
  await confirm.getByRole('button', { name: '确认执行', exact: true }).click()
  const response = await queued; assert.equal(response.status(), 202)
  const intent = await response.json(); assert.equal(intent.id, plan.id)
  let final
  await expect.poll(async () => {
    const value = await read(page, '/api/v1/websites/publications/' + intent.id)
    assert.equal(value.status, 200); final = value.data
    return ['Applied', 'Restored', 'Unknown', 'Cancelled'].includes(final.state)
  }, { timeout: 150000, intervals: [1500] }).toBe(true)
  assert.equal(final.state, 'Applied')
  assert.equal(JSON.parse(guest('website-retiring')).publication.active, false)
  assert.equal((await read(page, trafficPath(before.siteId))).status, 404)
  await openSite(page, expect)
  await expect(page.getByRole('button', { name: '查看访问统计', exact: true })).toHaveCount(0)
  await expect(page.getByRole('region', { name: '首页检查' })).toHaveCount(0)
  await page.getByText('仅删除草稿，保留内容文件和历史记录', { exact: true }).click()
  const removed = page.waitForResponse(value => requestIs(value, 'POST', '/api/v1/websites/' + before.siteId + '/draft/delete'))
  await page.getByRole('button', { name: '删除草稿', exact: true }).click()
  const deletion = await removed; assert.equal(deletion.status(), 200)
  assert.equal((await deletion.json()).draft.state, 'DeletedDraft')
  const deleted = await read(page, '/api/v1/websites/' + before.siteId)
  assert.equal(deleted.status, 200)
  assert.equal(deleted.data.draft.state, 'DeletedDraft')
  assert.equal(deleted.data.draft.siteId, before.siteId)
  assert.equal(deleted.data.publishedDraft, null)
  const listing = await read(page, '/api/v1/websites')
  assert.equal(listing.status, 200)
  assert.ok(listing.data.items.every(item => item.siteId !== before.siteId))
  await expect(page.getByRole('button', { name: '刷新列表', exact: true })).toBeEnabled()
  const retained = JSON.parse(guest('website-deleted'))
  await expect(page.locator('tr.el-table__row').filter({ has: page.getByText(displayName, { exact: true }) })).toHaveCount(0)
  const receipt = { ...before, postbootTraffic: evidence, postbootAccepted: true, actualDifferentGuestBoot: true, native,
    deletionAfterUnpublishAccepted: true, contentAndHistoryRetainedAfterDeletion: true,
    deletionNative: retained, postbootUnpublishIntent: intent.id }
  await writeFile(lab + '/website-ui-postboot-receipt.json', JSON.stringify(receipt, null, 2) + '\n', { mode: 0o600, flag: 'wx' })
  return receipt
}
