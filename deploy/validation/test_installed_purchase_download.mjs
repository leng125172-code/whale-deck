import assert from 'node:assert/strict'
import test from 'node:test'
import { purchaseBackup } from './installed_purchase_download.mjs'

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
