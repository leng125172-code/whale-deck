import assert from 'node:assert/strict'
import test from 'node:test'
import { EventEmitter } from 'node:events'
import { checkRestoreInventory, checkTrialReceipt, matchPurchaseHistory, purchaseBackup, purchasePost } from './installed_purchase_download.mjs'

const jobId = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'
const record = {
  id: '41d38c8a-4861-4002-a968-b1ea9fa40d7d',
  jobId,
  status: 'Succeeded',
  instanceResourceId: 'application:portable-host-proof',
  relativePath: 'portable-host-proof/' + 'b'.repeat(32) + '.tar.gz',
  checksum: '1'.repeat(64),
  checksumAlgorithm: 'SHA256',
  sizeBytes: 4567,
  errorCode: null,
  verifiedAtUtc: '2026-01-01T00:00:00Z',
  expiresAtUtc: null,
}

test('download follows the submitted job even if another backup finishes first', () => {
  const other = { ...record, jobId: record.id }
  assert.equal(purchaseBackup([other, record], jobId), record)
  assert.throws(() => purchaseBackup([other], jobId))
  assert.throws(() => purchaseBackup([record, record], jobId))
})

test('reject unrelated, failed, expired and malformed purchase records before downloading', () => {
  for (const patch of [
    { instanceResourceId: 'application:another' }, { relativePath: '../another.tar.gz' },
    { checksum: '1'.repeat(63) }, { checksumAlgorithm: null }, { sizeBytes: -1 },
    { sizeBytes: 128 * 1024 ** 2 }, { status: 'Running' }, { errorCode: 'FAILED' },
    { verifiedAtUtc: null }, { verifiedAtUtc: 'invalid' }, { expiresAtUtc: '2025-01-01T00:00:00Z' },
  ]) assert.throws(() => purchaseBackup([{ ...record, ...patch }], jobId))
})

test('trial belongs to the selected archive and reports cleanup without starting the app', () => {
  const id = 'cccccccc-cccc-cccc-cccc-cccccccccccc'
  const task = { id, jobType: 'applications.rehearse-restore', state: 'Succeeded', errorCode: null }
  const result = { recordId: record.id, backupId: jobId.replaceAll('-', ''), checksum: record.checksum,
    archiveBytes: record.sizeBytes, files: 4, bytes: 12345, namedVolumes: 1, temporaryFilesRemoved: true,
    liveDataReplaced: false, applicationStarted: false }
  const check = (patch, changes) => checkTrialReceipt(record, id,
    { ...task, ...changes, resultJson: JSON.stringify({ ...result, ...patch }) })
  assert.equal(check({}).trialId, id)
  for (const patch of [{ recordId: id }, { backupId: id }, { checksum: '2'.repeat(64) }, { archiveBytes: 1 },
    { unexpected: true }, { files: 3 }, { bytes: 0 }, { namedVolumes: 0 }, { temporaryFilesRemoved: false },
    { liveDataReplaced: true }, { applicationStarted: true }]) assert.throws(() => check(patch))
  for (const changes of [{ id: jobId }, { state: 'Canceled' }, { jobType: 'applications.verify-backup' }])
    assert.throws(() => check({}, changes))
})

test('saved history must still identify the downloaded archive and the same trial', () => {
  const trialId = 'cccccccc-cccc-cccc-cccc-cccccccccccc'
  const counts = { files: 4, bytes: 12345, namedVolumes: 1 }
  const latestTrial = { id: trialId, jobType: 'applications.rehearse-restore', state: 'Succeeded', errorCode: null,
    resultJson: JSON.stringify({ ...counts, recordId: record.id, backupId: jobId.replaceAll('-', ''),
      checksum: record.checksum, archiveBytes: record.sizeBytes, temporaryFilesRemoved: true,
      liveDataReplaced: false, applicationStarted: false }) }
  const saved = { ...record, latestTrial }
  const receipt = { jobId, recordId: record.id, checksum: record.checksum, archiveBytes: record.sizeBytes,
    trial: { trialId, ...counts }, ...counts, panelDownload: true, trialHistoryReopened: true }
  assert.equal(matchPurchaseHistory([saved], receipt), saved)
  for (const patch of [{ recordId: jobId }, { checksum: '2'.repeat(64) }, { archiveBytes: 1 },
    { bytes: 1 }, { panelDownload: false }, { trialHistoryReopened: false }])
    assert.throws(() => matchPurchaseHistory([saved], { ...receipt, ...patch }))
  for (const trial of [null, { ...latestTrial, id: record.id }, { ...latestTrial, state: 'Failed' }])
    assert.throws(() => matchPurchaseHistory([{ ...saved, latestTrial: trial }], receipt))
})

test('backup preflight, missing requests and missing responses are distinct', async () => {
  for (const stage of ['success', 'rejected', 'absent', 'timeout', 'click']) {
    const page = new EventEmitter()
    const request = { method: () => 'POST', url: () => 'http://fixture.invalid/api/v1/applications/backup/plan' }
    let observed = false
    page.waitForResponse = async match => {
      observed = true
      assert.equal(match({ request: () => request }), true)
      assert.equal(match({ request: () => ({...request, method: () => 'GET'}) }), false)
      await new Promise(resolve => setImmediate(resolve))
      if (['absent', 'timeout', 'click'].includes(stage))
        throw Object.assign(new Error('private'), { name: 'TimeoutError' })
      return { status: () => stage === 'success' ? 200 : 409, json: async () => ({ code: 'PLAN_REJECTED', detail: 'private' }) }
    }
    const button = { click: async () => {
      assert.ok(observed)
      if (stage === 'click') throw new Error('click failed')
      if (stage !== 'absent') page.emit('request', request)
    } }
    const result = purchasePost(page, button, 'backup/plan', 200)
    if (stage === 'success') assert.equal((await result).status(), 200)
    else await assert.rejects(result, {
      rejected: /^Error: backup\/plan HTTP 409 PLAN_REJECTED$/,
      absent: /request not observed/,
      timeout: /request sent, response timed out/,
      click: /click failed/,
    }[stage])
    assert.equal(page.listenerCount('request'), 0)
  }
})

test('download must restore the same files, byte count and volumes as the panel trial', () => {
  const trial = { files: 5, bytes: 123456, namedVolumes: 1 }
  checkRestoreInventory(trial, { ...trial })
  for (const key of Object.keys(trial)) {
    for (const value of [undefined, String(trial[key]), trial[key] + 1])
      assert.throws(() => checkRestoreInventory(trial, { ...trial, [key]: value }))
  }
})
