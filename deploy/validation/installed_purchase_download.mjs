import assert from 'node:assert/strict'
import { execFile } from 'node:child_process'
import { chmod, mkdtemp, rm, writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { promisify } from 'node:util'

const run = promisify(execFile)
const slug = 'portable-host-proof'
const resource = 'application:' + slug
const uuid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/

export function purchaseBackup(records, jobId) {
  assert.match(jobId, uuid)
  const matches = records.filter(item => item.jobId === jobId)
  assert.equal(matches.length, 1)
  const record = matches[0]
  assert.match(record.id, uuid)
  assert.equal(record.instanceResourceId, resource)
  assert.equal(record.status, 'Succeeded')
  assert.equal(record.relativePath, slug + '/' + jobId.replaceAll('-', '') + '.tar.gz')
  assert.equal(record.errorCode, null)
  assert.equal(record.checksumAlgorithm, 'SHA256')
  assert.ok(Number.isSafeInteger(record.sizeBytes) && record.sizeBytes > 0 && record.sizeBytes < 128 * 1024 ** 2)
  assert.match(record.checksum, /^[0-9a-f]{64}$/)
  assert.ok(record.verifiedAtUtc && Number.isFinite(Date.parse(record.verifiedAtUtc)))
  assert.ok(!record.expiresAtUtc || Date.parse(record.expiresAtUtc) > Date.now())
  return record
}

// Run after verifyPortableApplicationPersistence in the disposable VM business test.
export async function verifyInstalledPurchaseDownload({ page, read, expect, guest, lab }) {
  const before = JSON.parse(guest('purchase-business'))
  assert.equal(before.productionDataRead, false)
  assert.equal(before.actualHttpHealthPassed, true)
  assert.match(before.containerId, /^[0-9a-f]{64}$/)
  assert.equal(before.imageId, 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9')
  assert.ok(Number.isSafeInteger(before.listId) && before.listId > 0)
  assert.equal(before.persistentDataMountProven, true)
  assert.equal(before.volume, 'whaledeck-app-portable-host-proof-data')
  assert.equal(before.xlsxContainsSavedTitle, true)
  assert.match(before.listPayloadSha256, /^[0-9a-f]{64}$/)
  const row = page.locator('article.installed-row').filter({
    has: page.getByText('普通主机页面安装验证', { exact: true }),
  })
  await row.getByRole('button', { name: '备份', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '应用备份', exact: true })
  await expect(dialog.locator('.backup-resource')).toHaveText(slug)
  await dialog.getByRole('button', { name: '立即备份', exact: true }).click()
  const queued = page.waitForResponse(r => r.request().method() === 'POST' &&
    new URL(r.url()).pathname === '/api/v1/applications/backup')
  await page.locator('.el-message-box').getByRole('button', { name: '确认提交' }).click()
  const response = await queued
  assert.equal(response.status(), 202)
  assert.equal(response.request().postDataJSON().parameters.consistency, 'quiesced')
  const { id } = await response.json()
  assert.match(id, uuid)
  let state
  await expect.poll(async () => {
    const result = await read(page, '/api/v1/jobs/' + id)
    assert.equal(result.status, 200)
    assert.equal(result.data.id, id)
    state = result.data.state
    return ['Succeeded', 'Failed', 'Canceled', 'RolledBack'].includes(state)
  }, { timeout: 240000, intervals: [2000] }).toBe(true)
  assert.equal(state, 'Succeeded')
  const history = await read(page, '/api/v1/backups/records?take=100&instanceResourceId=' + encodeURIComponent(resource))
  assert.equal(history.status, 200)
  const record = purchaseBackup(history.data, id)
  const job = id.replaceAll('-', '')
  const path = '/api/v1/backups/records/' + record.id + '/download'
  const entry = dialog.locator('.archive-row').filter({ hasText: record.checksum })
  await expect(entry).toHaveCount(1, { timeout: 30000 })
  await entry.getByRole('button', { name: '下载备份', exact: true }).click()
  const work = await mkdtemp(join(lab, 'purchase-download-'))
  let download
  let receipt
  try {
    const event = page.waitForEvent('download', { timeout: 120000 })
    await page.locator('.el-message-box').getByRole('button', { name: '确认下载' }).click()
    download = await event
    const url = new URL(download.url())
    assert.equal(url.origin, new URL(page.url()).origin)
    assert.equal(url.pathname, path)
    assert.equal(url.searchParams.get('expectedVersion'), record.checksum)
    assert.equal(download.suggestedFilename(), job + '.tar')
    const bundle = join(work, job + '.tar')
    await download.saveAs(bundle)
    assert.equal(await download.failure(), null)
    await chmod(bundle, 0o600)
    const script = fileURLToPath(new URL('./verify_downloaded_purchase.py', import.meta.url))
    const result = await run('python3', ['-IB', script, bundle, job, record.checksum,
      String(before.listId), before.listPayloadSha256], { timeout: 360000, maxBuffer: 4096 })
    const restored = JSON.parse(result.stdout)
    assert.ok(restored.directBundle && restored.orderMatched && restored.sqliteIntegrity && restored.workbookMatched)
    const after = JSON.parse(guest('purchase-business'))
    assert.equal(after.containerId, before.containerId)
    assert.equal(after.listPayloadSha256, before.listPayloadSha256)
    assert.equal(after.xlsxContainsSavedTitle, true)
    receipt = { jobId: id, recordId: record.id, panelDownload: true, sourceOrderUnchanged: true, ...restored }
  } finally {
    try { await download?.delete() } finally { await rm(work, { recursive: true, force: true }) }
    await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  }
  await writeFile(join(lab, 'purchase-download-receipt.json'), JSON.stringify(receipt) + '\n', { mode: 0o600, flag: 'wx' })
  return receipt
}
