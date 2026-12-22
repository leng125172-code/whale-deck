import assert from 'node:assert/strict'
import { execFile } from 'node:child_process'
import { chmod, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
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

export function checkRestoreInventory(trial, restored) {
  for (const key of ['files', 'bytes', 'namedVolumes']) {
    assert.ok(Number.isSafeInteger(restored[key]) && restored[key] > 0, 'Missing restore count: ' + key)
    assert.equal(restored[key], trial[key], 'Downloaded archive differs from trial: ' + key)
  }
}

export function checkTrialReceipt(record, trialId, task) {
  assert.match(trialId, uuid)
  assert.notEqual(trialId, record.jobId)
  assert.notEqual(trialId, record.id)
  assert.equal(task.id, trialId)
  assert.equal(task.jobType, 'applications.rehearse-restore')
  assert.equal(task.state, 'Succeeded')
  assert.equal(task.errorCode, null)
  const result = JSON.parse(task.resultJson)
  assert.equal(Object.keys(result).length, 10)
  assert.equal(result.recordId, record.id)
  assert.equal(result.backupId, record.jobId.replaceAll('-', ''))
  assert.equal(result.checksum, record.checksum)
  assert.equal(result.archiveBytes, record.sizeBytes)
  assert.equal(result.applicationStarted, false)
  assert.equal(result.liveDataReplaced, false)
  assert.equal(result.temporaryFilesRemoved, true)
  assert.equal(result.namedVolumes, 1)
  assert.ok(Number.isSafeInteger(result.files) && result.files >= 4)
  assert.ok(Number.isSafeInteger(result.bytes) && result.bytes > 0)
  return { trialId, files: result.files, bytes: result.bytes, namedVolumes: result.namedVolumes }
}

// Subscribe before clicking. Handle both promises immediately, including when the dialog never opens.
export async function purchasePost(page, button, action, status) {
  const path = '/api/v1/applications/' + action
  let sent = false
  const matches = request => request.method() === 'POST' && new URL(request.url()).pathname === path
  const observed = request => { if (matches(request)) sent = true }
  page.on('request', observed)
  try {
    const [response] = await Promise.all([
      page.waitForResponse(row => matches(row.request())),
      button.click(),
    ])
    if (response.status() !== status) {
      const failure = await response.json().catch(() => null)
      const code = typeof failure?.code === 'string' && /^[A-Z][A-Z0-9_]{1,79}$/.test(failure.code)
        ? failure.code : 'UNKNOWN'
      throw new Error(action + ' HTTP ' + response.status() + ' ' + code)
    }
    return response
  } catch (error) {
    if (error.name === 'TimeoutError')
      throw new Error(action + (sent ? ' request sent, response timed out' : ' request not observed'))
    throw error
  } finally {
    page.off('request', observed)
  }
}

async function verifyPanelTrial({ page, read, expect, dialog, entry, record }) {
  await entry.getByRole('button', { name: '试恢复', exact: true }).click()
  const confirmation = page.getByRole('dialog', { name: '确认试恢复', exact: true })
  const backupId = record.jobId.replaceAll('-', '')
  await expect(confirmation).toContainText(backupId)
  const response = await purchasePost(page, confirmation.getByRole('button', { name: '确认提交', exact: true }),
    'rehearse-restore', 202)
  const body = response.request().postDataJSON()
  assert.equal(body.resourceId, resource)
  assert.equal(body.confirmed, true)
  assert.deepEqual(body.parameters, { recordId: record.id, backupId, checksum: record.checksum,
    archiveBytes: String(record.sizeBytes) })
  const { id } = await response.json()
  assert.match(id, uuid)
  let task
  await expect.poll(async () => {
    const result = await read(page, '/api/v1/jobs/' + id)
    assert.equal(result.status, 200)
    task = result.data
    return ['Succeeded', 'Failed', 'Canceled', 'RolledBack'].includes(task.state)
  }, { timeout: 240000, intervals: [2000] }).toBe(true)
  const trial = checkTrialReceipt(record, id, task)
  await expect(dialog.locator('.backup-job')).toContainText('试恢复完成，共 ' + trial.files + ' 个文件', { timeout: 30000 })
  return trial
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
  const planned = await purchasePost(page, dialog.getByRole('button', { name: '立即备份', exact: true }),
    'backup/plan', 200)
  const plan = await planned.json()
  assert.ok(typeof plan.planHash === 'string' && plan.planHash.length > 0)
  assert.equal(planned.request().postDataJSON().resourceId, resource)
  assert.deepEqual(planned.request().postDataJSON().parameters, { consistency: 'quiesced' })
  const confirmation = page.getByRole('dialog', { name: '确认应用备份', exact: true })
  await expect(confirmation).toBeVisible()
  const response = await purchasePost(page, confirmation.getByRole('button', { name: '确认提交', exact: true }),
    'backup', 202)
  const input = response.request().postDataJSON()
  assert.equal(input.resourceId, resource)
  assert.equal(input.confirmed, true)
  assert.ok(input.planHash === plan.planHash)
  assert.deepEqual(input.parameters, { consistency: 'quiesced' })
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
  const trial = await verifyPanelTrial({ page, read, expect, dialog, entry, record })
  await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  await expect(dialog).toBeHidden()
  await row.getByRole('button', { name: '备份', exact: true }).click()
  await expect(entry).toContainText('试恢复完成，共 ' + trial.files + ' 个文件', { timeout: 30000 })
  const reopened = await read(page, '/api/v1/backups/records?take=100&instanceResourceId=' + encodeURIComponent(resource))
  assert.equal(reopened.status, 200)
  const saved = purchaseBackup(reopened.data, id)
  assert.equal(saved.id, record.id)
  assert.equal(saved.checksum, record.checksum)
  assert.equal(saved.sizeBytes, record.sizeBytes)
  assert.deepEqual(checkTrialReceipt(saved, trial.trialId, saved.latestTrial), trial)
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
    checkRestoreInventory(trial, restored)
    assert.ok(restored.directBundle && restored.orderMatched && restored.sqliteIntegrity && restored.workbookMatched)
    const after = JSON.parse(guest('purchase-business'))
    assert.equal(after.containerId, before.containerId)
    assert.equal(after.listPayloadSha256, before.listPayloadSha256)
    assert.equal(after.xlsxContainsSavedTitle, true)
    receipt = { jobId: id, recordId: record.id, checksum: record.checksum, archiveBytes: record.sizeBytes,
      panelDownload: true, trialHistoryReopened: true, trial, sourceOrderUnchanged: true, ...restored }
  } finally {
    try { await download?.delete() } finally { await rm(work, { recursive: true, force: true }) }
    await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  }
  await writeFile(join(lab, 'purchase-download-receipt.json'), JSON.stringify(receipt) + '\n', { mode: 0o600, flag: 'wx' })
  return receipt
}


export function matchPurchaseHistory(records, receipt) {
  assert.equal(receipt.panelDownload, true)
  assert.equal(receipt.trialHistoryReopened, true)
  const saved = purchaseBackup(records, receipt.jobId)
  assert.equal(saved.id, receipt.recordId)
  assert.equal(saved.checksum, receipt.checksum)
  assert.equal(saved.sizeBytes, receipt.archiveBytes)
  assert.deepEqual(checkTrialReceipt(saved, receipt.trial.trialId, saved.latestTrial), receipt.trial)
  checkRestoreInventory(receipt.trial, receipt)
  return saved
}

export async function verifySavedPurchaseHistory({ page, read, expect, lab, row }) {
  const receipt = JSON.parse(await readFile(join(lab, 'purchase-download-receipt.json'), 'utf8'))
  const history = await read(page, '/api/v1/backups/records?take=100&instanceResourceId=' + encodeURIComponent(resource))
  assert.equal(history.status, 200)
  const saved = matchPurchaseHistory(history.data, receipt)
  await row.getByRole('button', { name: '备份', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '应用备份', exact: true })
  await expect(dialog.locator('.backup-resource')).toHaveText(slug)
  const entry = dialog.locator('.archive-row').filter({ hasText: saved.checksum })
  await expect(entry).toHaveCount(1, { timeout: 30000 })
  await expect(entry).toContainText('试恢复完成，共 ' + receipt.files + ' 个文件')
  await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  await expect(dialog).toBeHidden()
  return { recordId: saved.id, trialId: saved.latestTrial.id, checksum: saved.checksum }
}
