import assert from 'node:assert/strict'
import { test } from 'node:test'
import { verifyPullReceipt, verifyDigestReceipt } from './installed_image_pull.mjs'

function fixture() {
  const imageId = 'sha256:' + 'a'.repeat(64)
  const target = 'wd-guest-fixture:verified'
  const digest = 'sha256:' + 'b'.repeat(64)
  const after = { sourceId: imageId, imageId, target, remote: { digest, layerDigest: 'sha256:' + 'c'.repeat(64),
    fileSha256: 'cacecba691378f836b063860a48b24eee61e09c48f98648b36d4f68da133a284' } }
  const before = { ...after, imageId: null, remote: { ...after.remote } }
  const job = { id: '00000000-0000-4000-8000-000000000002', jobType: 'containers.pull',
    state: 'Succeeded', errorCode: null, progressPercent: 100, completedAtUtc: '2026-12-22T04:00:00Z',
    resultJson: JSON.stringify({ imageId, target }) }
  const common = { jobId: job.id, action: job.jobType, actorSubject: 'owner' }
  const audit = [
    { ...common, result: 'Succeeded', targetType: 'images', targetId: job.id },
    { ...common, result: 'Accepted', targetType: 'containers', targetId: 'new' },
  ]
  return { before, after, job, audit }
}

test('pull evidence binds local image, remote file, manifest and audit without actor data', () => {
  const { before, after, job, audit } = fixture()
  assert.deepEqual(verifyPullReceipt(before, after, job, audit), {
    jobId: job.id, target: before.target, imageId: before.sourceId, ...after.remote, auditResults: ['Accepted', 'Succeeded'],
  })
})

test('reject existing local tag, wrong content, changed source, failed job or unrelated audit', () => {
  for (const change of [
    f => { f.before.imageId = f.after.imageId },
    f => { f.after.target = 'other:latest' },
    f => { f.after.imageId = 'sha256:' + 'd'.repeat(64) },
    f => { f.after.remote.digest = f.after.remote.layerDigest },
    f => { f.after.remote.fileSha256 = 'd'.repeat(64) },
    f => { f.after.remote.layerDigest = 'invalid' },
    f => { f.job.resultJson = JSON.stringify({ ...JSON.parse(f.job.resultJson), extra: true }) },
    f => { f.job.jobType = 'containers.image-tag' },
    f => { f.job.state = 'Running' },
    f => { f.job.errorCode = 'FAILED' },
    f => { f.audit[1].targetId = 'image:other' },
    f => { f.audit[0].actorSubject = 'other' },
    f => { f.audit.pop() },
    f => { f.audit.push(f.audit[0]) },
  ]) {
    const f = fixture()
    change(f)
    assert.throws(() => verifyPullReceipt(f.before, f.after, f.job, f.audit))
  }
})

test('digest pull requires a new job and image, unchanged original tag, and exact manifest', () => {
  const original = { target: 'wd-guest-fixture:verified', jobId: '00000000-0000-4000-8000-000000000001',
    imageId: 'sha256:' + 'd'.repeat(64), digest: 'sha256:' + 'e'.repeat(64) }
  const { before, after, job, audit } = fixture()
  before.originalId = after.originalId = original.imageId
  before.target = after.target = 'wd-guest-fixture@' + before.remote.digest
  job.resultJson = JSON.stringify({ imageId: after.imageId, target: before.target })
  const check = (prev, start, end) => verifyDigestReceipt(prev, start, end, job, audit)
  assert.equal(check(original, before, after).target, before.target)
  for (const key of ['jobId', 'imageId', 'digest']) {
    const value = { jobId: job.id, imageId: after.imageId, digest: before.remote.digest }[key]
    assert.throws(() => check({ ...original, [key]: value }, before, after))
  }
  assert.throws(() => check(original, before, { ...after, originalId: after.imageId }))
  assert.throws(() => check(original, { ...before, target: original.target }, after))
  job.resultJson = JSON.stringify({ imageId: after.imageId, target: original.target })
  assert.throws(() => check(original, before, after))
})
