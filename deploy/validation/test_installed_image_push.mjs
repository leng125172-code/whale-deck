import assert from 'node:assert/strict'
import { test } from 'node:test'
import { verifyPushReceipt } from './installed_image_push.mjs'

function fixture() {
  const imageId = 'sha256:' + 'a'.repeat(64)
  const target = '127.0.0.1:5000/library/wd-guest-fixture:verified'
  const digest = 'sha256:' + 'b'.repeat(64)
  const before = { imageId, target, remote: null }
  const after = { imageId, target, remote: { digest, layerDigest: 'sha256:' + 'c'.repeat(64),
    fileSha256: 'cacecba691378f836b063860a48b24eee61e09c48f98648b36d4f68da133a284' } }
  const job = { id: '00000000-0000-4000-8000-000000000002', jobType: 'containers.image-push',
    state: 'Succeeded', errorCode: null, progressPercent: 100, completedAtUtc: '2026-12-22T04:00:00Z',
    resultJson: JSON.stringify({ imageId, target, digest }) }
  const common = { jobId: job.id, action: job.jobType, actorSubject: 'owner' }
  const audit = [
    { ...common, result: 'Succeeded', targetType: 'images', targetId: job.id },
    { ...common, result: 'Accepted', targetType: 'containers', targetId: 'image:' + imageId },
  ]
  return { before, after, job, audit }
}

test('push evidence binds local image, remote file, manifest and audit without actor data', () => {
  const { before, after, job, audit } = fixture()
  assert.deepEqual(verifyPushReceipt(before, after, job, audit), {
    jobId: job.id, target: before.target, imageId: before.imageId, ...after.remote, auditResults: ['Accepted', 'Succeeded'],
  })
})

test('reject existing remote tag, wrong content, changed source, failed job or unrelated audit', () => {
  for (const change of [
    f => { f.before.remote = f.after.remote },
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
    assert.throws(() => verifyPushReceipt(f.before, f.after, f.job, f.audit))
  }
})
