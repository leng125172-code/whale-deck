import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'
import { verifyInstalledPurchaseDownload } from './installed_purchase_download.mjs'

export async function verifyPortableApplicationPersistence({ page, read, expect, guest, lab, dataMountAlreadyPresent = false }) {
  const slug = 'portable-host-proof'
  const displayName = '普通主机页面安装验证'
  const resource = 'application:' + slug
  const volume = 'whaledeck-app-' + slug + '-data'
  const row = page.locator('article.installed-row').filter({ has: page.getByText(displayName, { exact: true }) })
  const initial = JSON.parse(guest('purchase-inspect'))
  const jobs = []
  async function configure(addMount) {
    await row.getByRole('button', { name: '参数', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '应用参数', exact: true })
    await expect(dialog.getByRole('button', { name: '预检并提交', exact: true })).toBeEnabled()
    if (addMount && !dataMountAlreadyPresent) {
      await dialog.getByRole('button', { name: '添加挂载', exact: true }).click()
      await expect(dialog.getByRole('textbox', { name: '挂载 1 来源', exact: true })).toHaveValue(volume)
      await dialog.getByRole('textbox', { name: '挂载 1 容器路径', exact: true }).fill('/var/lib/purchase-list-generator')
    } else {
      await expect(dialog.getByRole('textbox', { name: '挂载 1 容器路径', exact: true })).toHaveValue('/var/lib/purchase-list-generator')
      await expect(dialog.getByRole('textbox', { name: '挂载 1 来源', exact: true })).toHaveValue(volume)
    }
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
    jobs.push({ id: job.id, state: terminal.state })
    await writeFile(lab + '/portable-ui-persistence-jobs.json', JSON.stringify(jobs, null, 2) + '\n', { mode: 0o600 })
    assert.equal(terminal.state, 'Succeeded', 'Actual persistent configuration task failed')
    await expect(dialog).not.toBeVisible()
    const saved = await read(page, '/api/v1/applications/configuration?resourceId=' + encodeURIComponent(resource))
    assert.equal(saved.status, 200)
    assert.deepEqual(saved.data.services.find(item => item.name === 'app').mounts,
      [{ type: 'volume', source: volume, target: '/var/lib/purchase-list-generator', readOnly: false }])
  }
  await configure(true)
  const written = JSON.parse(guest('purchase-write'))
  assert.equal(written.listCreated, true)
  const before = JSON.parse(guest('purchase-business'))
  assert.notEqual(before.containerId, initial.containerId)
  assert.equal(before.listPayloadSha256, written.listPayloadSha256)
  assert.equal(before.xlsxContainsSavedTitle, true)
  await writeFile(lab + '/portable-ui-persistence-before-recreate.json', JSON.stringify(before, null, 2) + '\n', { mode: 0o600 })
  await configure(false)
  const after = JSON.parse(guest('purchase-business'))
  assert.notEqual(after.containerId, before.containerId)
  assert.equal(after.listPayloadSha256, before.listPayloadSha256)
  assert.equal(after.xlsxContainsSavedTitle, true)
  assert.equal(after.persistentDataMountProven, true)
  await row.getByRole('button', { name: '参数', exact: true }).click()
  const savedDialog = page.getByRole('dialog', { name: '应用参数', exact: true })
  await expect(savedDialog.getByRole('textbox', { name: '挂载 1 来源', exact: true })).toHaveValue(volume)
  await savedDialog.getByRole('textbox', { name: '挂载 1 来源', exact: true }).scrollIntoViewIfNeeded()
  await savedDialog.screenshot({ path: lab + '/portable-ui-persistent-configuration.png', animations: 'disabled' })
  await savedDialog.getByRole('button', { name: '取消', exact: true }).click()
  await expect(savedDialog).not.toBeVisible()
  const download = await verifyInstalledPurchaseDownload({ page, read, expect, guest, lab })
  return { download, persistentConfigurationUiPassed: true, actualContainerRecreationPassed: true,
    savedListAndXlsxPreserved: true, jobs, ...after,
    failureRecoveryProven: false, guestRebootPersistenceProven: false }
}
