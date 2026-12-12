import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'

// Real page, BFF, confirmation, Worker and Agent; the existing synthetic list
// and automatically retained volume come from the preceding persistence proof.
export async function verifyBundledApplicationReapply({ page, read, expect, guest, lab }) {
  const slug = 'portable-host-proof'
  const displayName = '普通主机页面安装验证'
  const row = page.locator('article.installed-row').filter({ has: page.getByText(displayName, { exact: true }) })
  const jobs = []
  let before = JSON.parse(guest('purchase-business'))
  for (const [action, label] of [['update', '更新'], ['reinstall', '重装']]) {
    const planned = page.waitForResponse(response => response.request().method() === 'POST' &&
      new URL(response.url()).pathname === '/api/v1/applications/' + action + '/plan')
    await row.getByRole('button', { name: '更多', exact: true }).click()
    await page.getByRole('menuitem', { name: label, exact: true }).click()
    const planResponse = await planned
    assert.equal(planResponse.status(), 200)
    const plan = await planResponse.json()
    assert.equal(plan.changes.some(item => item.includes('重新应用已安装的随包版本') && item.includes('不拉取或构建镜像')), true)
    assert.equal(plan.changes.some(item => item.includes('保留当前配置和数据卷')), true)
    const confirm = page.getByRole('dialog', { name: '应用操作确认', exact: true })
    await expect(confirm).toBeVisible()
    await expect(confirm).toContainText('重新应用已安装的随包版本')
    await expect(confirm.getByRole('button', { name: '取消', exact: true })).toBeVisible()
    await expect(confirm.getByRole('button', { name: '确定', exact: true })).toBeVisible()
    await confirm.screenshot({ path: lab + '/bundled-ui-' + action + '-confirm.png', animations: 'disabled' })
    const queued = page.waitForResponse(response => response.request().method() === 'POST' &&
      new URL(response.url()).pathname === '/api/v1/applications/' + action)
    await confirm.locator('.el-message-box__btns .el-button--primary').click()
    const submitted = await queued
    assert.equal(submitted.status(), 202)
    const input = submitted.request().postDataJSON()
    assert.equal(input.parameters.slug, slug)
    assert.equal(input.planHash, plan.planHash)
    assert.equal(input.confirmed, true)
    const job = await submitted.json()
    let terminal
    await expect.poll(async () => {
      const result = await read(page, '/api/v1/jobs/' + job.id)
      assert.equal(result.status, 200)
      terminal = result.data
      return ['Succeeded', 'Failed', 'Canceled', 'RolledBack'].includes(terminal.state)
    }, { timeout: 150000, intervals: [1500] }).toBe(true)
    const finite = value => typeof value === 'string' && /^[A-Za-z0-9_.:-]{1,128}$/.test(value) ? value : null
    jobs.push({ action, id: finite(job.id), state: finite(terminal.state) })
    await writeFile(lab + '/bundled-ui-reapply-jobs.json', JSON.stringify(jobs, null, 2) + '\n', { mode: 0o600 })
    assert.equal(terminal.state, 'Succeeded', 'Actual bundled lifecycle task failed')
    const after = JSON.parse(guest('purchase-business'))
    assert.notEqual(after.containerId, before.containerId)
    assert.equal(after.listPayloadSha256, before.listPayloadSha256)
    assert.equal(after.xlsxContainsSavedTitle, true)
    assert.equal(after.persistentDataMountProven, true)
    await page.goto(new URL('/applications', page.url()).href)
    await expect(row.getByText('已启动', { exact: true })).toBeVisible()
    await row.screenshot({ path: lab + '/bundled-ui-' + action + '-completed.png', animations: 'disabled' })
    before = after
  }
  return { actualBundledUpdateAndReinstallUiPassed: true, currentFixedBundleReapplied: true,
    crossBundleVersionMigrationProven: false, retainedListAndXlsxProven: true, jobs, ...before }
}
