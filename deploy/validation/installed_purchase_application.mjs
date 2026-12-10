import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'

export async function verifyInstalledPurchaseApplication({ page, read, expect, lab, guest }) {
  const slug = 'purchase-list-generator'
  const jobs = []
  const resource = 'application:' + slug
  const inspect = () => JSON.parse(guest('purchase-inspect'))
  async function running() {
    let state
    await expect.poll(() => {
      try { state = inspect(); return state.running && state.healthy } catch { return false }
    }, { timeout: 45000, intervals: [1000] }).toBe(true)
    return state
  }
  async function job(response, action) {
    assert.equal(response.status(), 202)
    const queued = await response.json()
    assert.match(queued.id, /^[a-f0-9-]{36}$/i)
    let terminal
    await expect.poll(async () => {
      const result = await read(page, '/api/v1/jobs/' + queued.id)
      assert.equal(result.status, 200)
      terminal = result.data
      return ['Succeeded', 'Failed', 'Canceled', 'RolledBack'].includes(terminal.state)
    }, { timeout: 150000, intervals: [1500] }).toBe(true)
    assert.equal(terminal.state, 'Succeeded', 'Installed purchase ' + action + ' job failed')
    jobs.push({ id: queued.id, action, state: terminal.state })
  }
  await page.goto(new URL('/applications', page.url()).href)
  await expect(page.getByRole('heading', { name: '应用管理', exact: true })).toBeVisible()
  const row = page.locator('article.installed-row').filter({ has: page.getByText(slug, { exact: true }) })
  await expect(row).toBeVisible()
  await expect(row.getByText('已启动', { exact: true })).toBeVisible()
  const discovery = await read(page, '/api/v1/applications')
  assert.equal(discovery.status, 200)
  const found = discovery.data.find(item => item.id === resource)
  assert.equal(found?.type, 'ComposeApplication')
  assert.equal(found.isProtected, false)
  assert.equal(found.attributes.workingDirectory, '/data/WhaleDeck/apps/' + slug)
  assert.equal(found.attributes.autoUpdate, 'false')
  assert.equal(found.attributes.desiredImage, 'sha256:94aa41dcfa5e97e403e5f576d2bf22d779c246aea326cca8e543cb48822526ae')
  assert.equal((await read(page, '/api/v1/applications', 'omit')).status, 401)

  const written = JSON.parse(guest('purchase-write'))
  assert.equal(written.listCreated, true)
  const initial = await running()
  assert.equal(initial.listPayloadSha256, written.listPayloadSha256)
  assert.equal(initial.xlsxContainsSavedTitle, true)

  const noCsrf = await page.evaluate(async ({ slug, key }) => {
    const response = await fetch('/api/v1/applications/stop', { method: 'POST', credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'Idempotency-Key': key },
      body: JSON.stringify({ resourceId: '', parameters: { slug, deleteVolumes: 'false' },
        confirmed: true, planHash: null, idempotencyKey: key }) })
    return response.status
  }, { slug, key: randomUUID() })
  assert.equal(noCsrf, 400)
  assert.equal((await running()).containerId, initial.containerId)

  async function lifecycle(action, label, confirm) {
    const queued = page.waitForResponse(response => response.request().method() === 'POST' &&
      new URL(response.url()).pathname === '/api/v1/applications/' + action)
    const button = row.getByRole('button', { name: label, exact: true })
    await expect(button).toBeEnabled()
    await button.click()
    if (confirm) {
      const dialog = page.getByRole('dialog', { name: '应用操作确认', exact: true })
      await expect(dialog).toBeVisible()
      await dialog.getByRole('button', { name: /^(确定|确认|OK)$/ }).click()
    }
    await job(await queued, action)
    await page.getByRole('button', { name: '刷新', exact: true }).click()
  }
  await lifecycle('restart', '重启', true)
  const restarted = await running()
  assert.equal(restarted.containerId, initial.containerId)
  assert.notEqual(restarted.startedAt, initial.startedAt)
  assert.equal(restarted.listPayloadSha256, initial.listPayloadSha256)
  await lifecycle('stop', '停止', true)
  const stopped = inspect()
  assert.equal(stopped.running, false)
  assert.equal(stopped.containerId, initial.containerId)
  assert.equal(stopped.managedDataRetained, true)
  await expect(row.getByText('已停止', { exact: true })).toBeVisible()
  await lifecycle('start', '启动', false)
  const started = await running()
  assert.equal(started.containerId, initial.containerId)
  assert.equal(started.listPayloadSha256, initial.listPayloadSha256)
  await page.screenshot({ path: lab + '/installed-purchase-applications-1440.png' })

  await page.goto(new URL('/compose-projects', page.url()).href)
  const project = page.locator('article.compose-project').filter({
    has: page.getByRole('heading', { name: slug, exact: true }),
  })
  await expect(project).toBeVisible()
  const preview = page.waitForResponse(response => response.request().method() === 'POST' &&
    new URL(response.url()).pathname === '/api/v1/compose-projects/redeploy/plan')
  await project.getByRole('button', { name: '重部署', exact: true }).click()
  assert.equal((await preview).status(), 200)
  const dialog = page.getByRole('dialog', { name: '重部署 · ' + slug, exact: true })
  await expect(dialog).toBeVisible()
  await expect(dialog).toContainText('重部署使用本地镜像，不隐式拉取')
  const queued = page.waitForResponse(response => response.request().method() === 'POST' &&
    new URL(response.url()).pathname === '/api/v1/compose-projects/redeploy')
  await dialog.getByRole('button', { name: '确认重部署', exact: true }).click()
  await job(await queued, 'redeploy')
  const redeployed = await running()
  assert.notEqual(redeployed.containerId, started.containerId)
  assert.equal(redeployed.imageId, initial.imageId)
  assert.equal(redeployed.listPayloadSha256, initial.listPayloadSha256)
  assert.equal(redeployed.xlsxContainsSavedTitle, true)
  assert.equal(redeployed.inputFilesUnchanged, true)
  await page.screenshot({ path: lab + '/installed-purchase-compose-1440.png' })
  return { resource, imageId: initial.imageId, jobs, managedDirectoryDiscovered: true,
    missingCsrfRejected: true, anonymousReadRejected: true, realRestartPreservedContainer: true,
    realStopRetainedData: true, realStartPreservedList: true, plannedRedeployReplacedContainer: true,
    savedListAndWorkbookPreserved: true, originalPrivateInputsUnchanged: true,
    productionDataRead: false, physicalWorkstationDeployment: false }
}
