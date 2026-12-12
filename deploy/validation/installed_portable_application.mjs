import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'

export async function verifyPortableApplicationInstallation({ page, read, expect, guest, lab }) {
  const slug = 'portable-host-proof'
  const displayName = '普通主机页面安装验证'
  const image = 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9'
  await page.goto(new URL('/applications', page.url()).href)
  await expect(page.getByRole('heading', { name: '应用管理', exact: true })).toBeVisible()
  const before = await read(page, '/api/v1/applications')
  assert.equal(before.status, 200)
  assert.equal(before.data.some(item => item.id === 'application:' + slug), false)
  await page.getByRole('button', { name: '自定义安装', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '安装应用', exact: true })
  async function fill(label, value) {
    const field = dialog.locator('.el-form-item').filter({ has: page.locator('label').filter({ hasText: new RegExp('^' + label + '$') }) })
    await field.getByRole('textbox').fill(value)
  }
  await fill('应用标识', slug)
  await fill('显示名称', displayName)
  await fill('OCI 镜像', image)
  await fill('端口映射', '127.0.0.1:18766:18766')
  const queued = page.waitForResponse(response => response.request().method() === 'POST' &&
    new URL(response.url()).pathname === '/api/v1/applications/install')
  await dialog.getByRole('button', { name: '预检并安装', exact: true }).click()
  const confirm = page.locator('.el-message-box')
  await expect(confirm).toBeVisible()
  await confirm.getByRole('button', { name: '安装', exact: true }).click()
  const response = await queued
  assert.equal(response.status(), 202)
  const job = await response.json()
  let terminal
  await expect.poll(async () => {
    const result = await read(page, '/api/v1/jobs/' + job.id)
    assert.equal(result.status, 200)
    terminal = result.data
    return ['Succeeded', 'Failed', 'Canceled', 'RolledBack'].includes(terminal.state)
  }, { timeout: 150000, intervals: [1500] }).toBe(true)
  // Keep bounded task metadata even when the first real installation fails.
  // Diagnostic bodies can contain private environment values; omit them.
  const finite = value => typeof value === 'string' && /^[A-Za-z0-9_.:-]{1,128}$/.test(value) ? value : null
  await writeFile(lab + '/portable-ui-job-terminal.json', JSON.stringify({
    id: finite(job.id), state: finite(terminal.state),
    errorCode: finite(terminal.errorCode), phase: finite(terminal.phase),
  }, null, 2) + '\n', { mode: 0o600 })
  assert.equal(terminal.state, 'Succeeded', 'Initial application installation failed')
  const actual = JSON.parse(guest('purchase-inspect'))
  assert.equal(actual.imageId, image)
  assert.equal(actual.actualHttpHealthPassed, true)
  assert.equal(actual.workingDirectory, '/var/lib/whaledeck-data/apps/' + slug)
  const discovery = await read(page, '/api/v1/applications')
  assert.equal(discovery.status, 200)
  const found = discovery.data.find(item => item.id === 'application:' + slug)
  assert.equal(found?.type, 'ComposeApplication')
  assert.equal(found.isProtected, false)
  assert.equal(found.attributes.workingDirectory, actual.workingDirectory)
  await page.reload()
  const card = page.locator('article.installed-row').filter({ has: page.getByText(displayName, { exact: true }) })
  await expect(card).toBeVisible()
  await expect(card.getByText('已启动', { exact: true })).toBeVisible()
  await card.screenshot({ path: lab + '/portable-ui-installed-card.png', animations: 'disabled' })
  return { initialUiInstallationPassed: true, job: { id: job.id, state: terminal.state }, ...actual,
    persistenceOrRecoveryProven: false, productionDataRead: false }
}
