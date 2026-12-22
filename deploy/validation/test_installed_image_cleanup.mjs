import assert from 'node:assert/strict'
import test from 'node:test'
import { checkCleanupPlan, checkCleanupReceipt } from './installed_image_cleanup.mjs'

const image = c => 'sha256:' + c.repeat(64)
const before = { candidate: image('a'), marked: image('b'), referenced: image('c'),
  baseline: 'f'.repeat(64), present: true }
const after = { ...before, present: false }
const plan = { changes: ['summary', before.candidate], expiresAtUtc: '2099-01-01T00:00:00Z', planHash: 'qa' }
const job = { id: 'job1', jobType: 'containers.prune', state: 'Succeeded', errorCode: null,
  resultJson: JSON.stringify({ removed: [before.candidate] }) }
const accepted = { jobId: job.id, action: job.jobType, result: 'Accepted', actorSubject: 'owner',
  targetType: 'containers', targetId: 'new' }
const done = { ...accepted, result: 'Succeeded', targetType: 'images', targetId: 'dangling' }

test('only confirm a fresh plan containing exactly the synthetic image', () => {
  checkCleanupPlan(plan, before)
  for (const ids of [[], [before.marked], [before.referenced], [image('d')], [before.candidate, image('d')]])
    assert.throws(() => checkCleanupPlan({ ...plan, changes: ['summary', ...ids] }, before))
  assert.throws(() => checkCleanupPlan({ ...plan, expiresAtUtc: '2000-01-01T00:00:00Z' }, before))
  assert.throws(() => checkCleanupPlan(plan, { ...before, marked: before.candidate }))
  assert.throws(() => checkCleanupPlan(plan, after))
})

test('receipt must match inventory and both audit records', () => {
  const audit = [done, accepted]
  checkCleanupReceipt(job, before, after, audit)
  for (const change of [{ present: true }, { baseline: 'd'.repeat(64) }, { marked: image('d') }])
    assert.throws(() => checkCleanupReceipt(job, before, { ...after, ...change }, audit))
  assert.throws(() => checkCleanupReceipt({ ...job, resultJson: '{"removed":[]}' }, before, after, audit))
  assert.throws(() => checkCleanupReceipt(job, before, after, [done]))
  assert.throws(() => checkCleanupReceipt(job, before, after, [accepted, { ...done, actorSubject: 'peer' }]))
})
