import assert from 'node:assert/strict'
import test from 'node:test'
import { verifyCancellation } from './installed_image_cancellation.mjs'

const id = '33333333-3333-4333-8333-333333333333'
const action = 'containers.image-build'
const job = { id, jobType: action, state: 'Canceled', completedAtUtc: '2026-12-22T00:00:00Z',
  errorCode: null, resultJson: null }
const before = { contextSha256: 'f'.repeat(64), agent: 200, folders: 1, tagged: false, buildx: true, running: true }
const after = { ...before, folders: 0, running: false, buildx: false }
const accepted = { action, jobId: id, actorSubject: 'owner', targetType: 'containers',
  targetId: 'build:cancelqa:' + before.contextSha256, result: 'Accepted' }
const terminal = { ...accepted, targetId: id, targetType: 'images', result: 'Canceled' }
const audit = [terminal, accepted]

test('requires an active build and a matching terminal audit', () => {
  assert.equal(verifyCancellation(job, audit, before, after).jobId, id)
  assert.throws(() => verifyCancellation(job, audit, after, after))
  assert.throws(() => verifyCancellation(job, [accepted], before, after))
  assert.throws(() => verifyCancellation(job, [accepted, { ...terminal, actorSubject: 'peer' }], before, after))
  assert.throws(() => verifyCancellation({ ...job, state: 'CancelRequested' }, audit, before, after))
})

test('rejects leftover resources or a restarted agent', () => {
  for (const field of [{ agent: 400 }, { tagged: true }, { folders: 1 }, { running: true }, { buildx: true }])
    assert.throws(() => verifyCancellation(job, audit, before, { ...after, ...field }))
})
