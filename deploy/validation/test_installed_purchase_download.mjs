import assert from 'node:assert/strict'
import test from 'node:test'
import { checkTrialReceipt, purchaseBackup } from './installed_purchase_download.mjs'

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
