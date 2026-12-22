import assert from 'node:assert/strict'
import { test } from 'node:test'
import { checkTagImage, verifyTagReceipt } from './installed_image_tag.mjs'

function fixture() {
  const imageId = 'sha256:' + 'c'.repeat(64)
  const build = { jobId: '00000000-0000-4000-8000-000000000001', target: 'installedqa:proof', imageId }
  const result = { imageId, target: 'installedqa:local' }
  const job = { id: '00000000-0000-4000-8000-000000000002', jobType: 'containers.image-tag',
    state: 'Succeeded', errorCode: null, progressPercent: 100, completedAtUtc: '2026-12-22T04:00:00Z',
    resultJson: JSON.stringify(result) }
  const details = { imageId, operatingSystem: 'linux', architecture: 'amd64', containers: [], tags: [build.target] }
  const common = { jobId: job.id, action: job.jobType, actorSubject: 'owner' }
  const audit = [
    { ...common, result: 'Succeeded', targetType: 'images', targetId: job.id },
    { ...common, result: 'Accepted', targetType: 'containers', targetId: 'image:' + imageId },
  ]
  return { build, result, job, details, audit }
}

test('only a fresh, unused QA image is eligible before confirmation', () => {
  const { build, details } = fixture()
  checkTagImage(build, details)
  for (const change of [
    { tags: [] }, { tags: ['other:proof'] }, { tags: [build.target, 'installedqa:local'] },
    { imageId: 'sha256:' + 'a'.repeat(64) }, { containers: [{ id: 'running' }] },
    { architecture: 'arm64' }, { operatingSystem: 'windows' },
  ]) assert.throws(() => checkTagImage(build, { ...details, ...change }))
})

test('both Docker tags, task and two audit records agree without exporting actor data', () => {
  const { build, job, details, audit, result } = fixture()
  details.tags.push(result.target)
  for (const tags of [details.tags, [...details.tags].reverse()]) {
    assert.deepEqual(verifyTagReceipt(build, job, { ...details, tags }, audit), {
      ...result, jobId: job.id, buildJobId: build.jobId, source: build.target, auditResults: ['Accepted', 'Succeeded'],
    })
  }
})

test('reject unrelated images, changed tags, malformed receipts and inconsistent audit records', () => {
  for (const mutate of [
    f => { f.details.tags.shift() },
    f => { f.details.tags.push('other:local') },
    f => { f.job.state = 'Failed' },
    f => { f.job.progressPercent = 99 },
    f => { f.job.errorCode = 'TAG_FAILED' },
    f => { f.job.jobType = 'containers.image-push' },
    f => { f.job.resultJson = JSON.stringify({ ...f.result, target: 'other:local' }) },
    f => { f.job.resultJson = JSON.stringify({ ...f.result, imageId: 'sha256:' + 'a'.repeat(64) }) },
    f => { f.job.resultJson = JSON.stringify({ ...f.result, extra: 'unexpected' }) },
    f => { f.audit[0].actorSubject = 'peer' },
    f => { f.audit[0].targetId = f.build.jobId },
    f => { f.audit[1].targetId = 'image:other' },
    f => { f.audit.pop() },
    f => { f.audit.push(f.audit[0]) },
  ]) {
    const f = fixture()
    f.details.tags.push(f.result.target)
    mutate(f)
    assert.throws(() => verifyTagReceipt(f.build, f.job, f.details, f.audit))
  }
})
