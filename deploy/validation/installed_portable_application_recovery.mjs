import { verifySavedPurchaseHistory } from './installed_purchase_download.mjs'
import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'

// Only the fixed synthetic application created by the initial/persistence proof.
// Failure is an absent entrypoint inside its container, with its data volume kept.
export async function verifyPortableApplicationRecovery({ page, read, expect, guest, lab }) {
  const slug = 'portable-host-proof'
  const displayName = '普通主机页面安装验证'
  const resource = 'application:' + slug
  const row = page.locator('article.installed-row').filter({ has: page.getByText(displayName, { exact: true }) })
  const before = JSON.parse(guest('purchase-business'))
  const jobs = []
  async function configure(repair) {
    await row.getByRole('button', { name: '参数', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '应用参数', exact: true })
    await expect(dialog.getByRole('button', { name: '预检并提交', exact: true })).toBeEnabled()
    const group = dialog.getByRole('radiogroup', { name: 'app Entrypoint 覆盖', exact: true })
    await group.getByText(repair ? '恢复镜像默认' : '替换', { exact: true }).click()
    if (!repair) await dialog.getByRole('textbox', { name: 'app Entrypoint 字符串数组', exact: true })
      .fill('["/whaledeck-qa-missing-entrypoint"]')
    await dialog.getByText('保存并重部署', { exact: true }).click()
    const queued = page.waitForResponse(response => response.request().method() === 'POST' &&
      new URL(response.url()).pathname === '/api/v1/applications/configure')
    await dialog.getByRole('button', { name: '预检并提交', exact: true }).click()
    await page.locator('.configuration-confirm').getByRole('button', { name: '确认提交', exact: true }).click()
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
    // Keep only bounded, nonsecret task metadata; raw diagnostics can contain env.
    const finite = value => typeof value === 'string' && /^[A-Za-z0-9_.:-]{1,128}$/.test(value) ? value : null
    jobs.push({ id: finite(job.id), state: finite(terminal.state), repair,
      errorCode: finite(terminal.errorCode), phase: finite(terminal.phase) })
    await writeFile(lab + '/portable-ui-recovery-jobs.json', JSON.stringify(jobs, null, 2) + '\n', { mode: 0o600 })
    assert.equal(terminal.state, repair ? 'Succeeded' : 'Failed')
    await expect(dialog).not.toBeVisible()
    const saved = await read(page, '/api/v1/applications/configuration?resourceId=' + encodeURIComponent(resource))
    assert.equal(saved.status, 200)
    assert.equal(saved.data.services.find(item => item.name === 'app').entrypointPresent, !repair)
    assert.deepEqual(saved.data.services.find(item => item.name === 'app').mounts,
      [{ type: 'volume', source: 'whaledeck-app-' + slug + '-data',
        target: '/var/lib/purchase-list-generator', readOnly: false }])
  }
  await configure(false)
  const failed = JSON.parse(guest('purchase-failure'))
  assert.equal(failed.actualMissingEntrypointFailure, true)
  assert.equal(failed.persistentSyntheticDataRetained, true)
  await page.reload()
  await expect(row).toBeVisible()
  const failureStateLabel = await row.locator('.installed-row__title .el-tag').first().innerText()
  assert.ok(['自动重启，未就绪', '已停止', '尚未创建', '部分运行', '异常'].includes(failureStateLabel))
  if (failureStateLabel === '自动重启，未就绪') {
    await expect(row.locator('.el-tag').filter({ hasText: failureStateLabel })).toHaveClass(/el-tag--warning/)
    await expect(row.getByRole('status')).toContainText('应用尚未就绪')
  }
  await row.screenshot({ path: lab + '/portable-ui-failed-application.png', animations: 'disabled' })
  await configure(true)
  const after = JSON.parse(guest('purchase-business'))
  assert.notEqual(after.containerId, before.containerId)
  assert.equal(after.listPayloadSha256, before.listPayloadSha256)
  assert.equal(after.listId, before.listId)
  assert.equal(after.xlsxContainsSavedTitle, true)
  await page.reload()
  await expect(row.getByText('已启动', { exact: true })).toBeVisible()
  await row.screenshot({ path: lab + '/portable-ui-repaired-application.png', animations: 'disabled' })
  return { failureRecoveryProven: true, actualFailedJobRetained: true,
    failureStateLabel, automaticRestartNotReportedReady: failureStateLabel === '自动重启，未就绪',
    explicitUiRepairSucceeded: true, noAutomaticRollback: true,
    savedListAndXlsxPreserved: true, jobs, failure: failed, ...after }
}

export async function verifyPortableApplicationReboot({ page, read, expect, guest, lab }) {
  const displayName = '普通主机页面安装验证'
  const before = JSON.parse(await readFile(lab + '/portable-ui-recovery-receipt.json', 'utf8'))
  assert.equal(before.failureRecoveryProven, true)
  assert.equal(before.displayNameFromManifest, displayName)
  const after = JSON.parse(guest('purchase-business'))
  assert.equal(after.displayNameFromManifest, displayName)
  assert.notEqual(after.bootId, before.bootId, 'An actual guest reboot is required')
  assert.equal(after.containerId, before.containerId, 'The configured container must restart without redeploy')
  assert.equal(after.listPayloadSha256, before.listPayloadSha256)
  assert.equal(after.listId, before.listId)
  assert.equal(after.xlsxContainsSavedTitle, true)
  assert.equal(after.actualHttpHealthPassed, true)
  assert.equal(after.persistentDataMountProven, true)
  await page.goto(new URL('/applications', page.url()).href)
  const row = page.locator('article.installed-row').filter({ has: page.getByText(displayName, { exact: true }) })
  await expect(row.getByText('已启动', { exact: true })).toBeVisible()
  const config = await read(page, '/api/v1/applications/configuration?resourceId=application%3Aportable-host-proof')
  assert.equal(config.status, 200)
  const service = config.data.services.find(item => item.name === 'app')
  assert.equal(service.entrypointPresent, false)
  assert.deepEqual(service.mounts, [{ type: 'volume', source: 'whaledeck-app-portable-host-proof-data',
    target: '/var/lib/purchase-list-generator', readOnly: false }])
  await row.screenshot({ path: lab + '/portable-ui-rebooted-application.png', animations: 'disabled' })
  const purchaseHistory = await verifySavedPurchaseHistory({ page, read, expect, lab, row })
  return { purchaseHistory, guestRebootPersistenceProven: true, guestBootIdChanged: true,
    beforeBootId: before.bootId, noApplicationRedeployAfterReboot: true,
    savedListAndXlsxPreserved: true, failureRecoveryProven: true, ...after }
}
