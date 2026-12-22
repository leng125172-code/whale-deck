import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { test } from 'node:test'
import { fileURLToPath } from 'node:url'
import { verifyBuildReceipt } from './installed_image_build.mjs'

function fixture() {
  const contextSha256 = execFileSync('python3',
    ['-IB', fileURLToPath(new URL('./installed_image_build.py', import.meta.url)), '--digest'],
    { encoding: 'utf8' }).trim()
  const imageId = 'sha256:' + 'b'.repeat(64)
  const target = 'installedqa:proof'
  const result = { contextSha256, imageId, target }
  const id = '00000000-0000-4000-8000-000000000001'
  const job = { id, jobType: 'containers.image-build', state: 'Succeeded', errorCode: null,
    progressPercent: 100, completedAtUtc: '2026-12-22T04:00:00Z', resultJson: JSON.stringify(result) }
  const details = { imageId, tags: [target], containers: [], operatingSystem: 'linux', architecture: 'amd64' }
  const common = { jobId: id, actorSubject: 'owner', action: job.jobType }
  const audit = [
    { ...common, result: 'Succeeded', targetType: 'images', targetId: id },
    { ...common, result: 'Accepted', targetType: 'containers', targetId: 'build:installedqa:' + contextSha256 },
  ]
  return { job, details, audit, result }
}

test('build evidence matches the generated archive, Docker details, submitter and audit', () => {
  const { job, details, audit, result } = fixture()
  assert.deepEqual(verifyBuildReceipt(job, details, audit),
    { ...result, jobId: job.id, auditResults: ['Accepted', 'Succeeded'] })
})

test('incomplete jobs, mismatched images and missing or duplicate audit records fail', () => {
  const source = fixture()
  for (const mutate of [
    f => { f.job.state = 'Running' },
    f => { f.job.errorCode = 'IMAGE_BUILD_FAILED' },
    f => { f.details.imageId = 'sha256:' + 'a'.repeat(64) },
    f => { f.details.tags = [] },
    f => { f.job.resultJson = JSON.stringify({ ...f.result, contextSha256: 'c'.repeat(64) }) },
    f => { f.job.resultJson = JSON.stringify({ ...f.result, extra: 'unexpected' }) },
    f => { f.audit[0].actorSubject = 'peer' },
    f => { f.audit[0].targetId = 'other' },
    f => { f.audit.pop() },
    f => { f.audit.push(f.audit[0]) },
  ]) {
    const f = structuredClone(source)
    mutate(f)
    assert.throws(() => verifyBuildReceipt(f.job, f.details, f.audit))
  }
})
