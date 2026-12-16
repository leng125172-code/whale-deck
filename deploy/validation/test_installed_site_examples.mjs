import assert from 'node:assert/strict'
import test from 'node:test'
import { limitSnapshot, settingsJobState, verifyPackingCalculations, verifySettingsSubmission } from './installed_bundled_application.mjs'

const source = 'c'.repeat(40)
const bootId = '12345678-0000-4000-8000-abcdef123456'
const receipt = { postbootAccepted: true, source, native: { source, bootId } }
const calculations = ['dotnet', 'node', 'python'].map((name, i) => ({
  id: 'packing-' + name, port: 18771 + i, capacity: 25, invalidQuantityStatus: 400,
  samples: [{ pieces: 125, boxes: 5, lastBox: 25 }, { pieces: 126, boxes: 6, lastBox: 1 }],
}))
const valid = { source, bootId, calculations }

test('bind the calculations to this build and boot', () => {
  assert.deepEqual(verifyPackingCalculations(valid, receipt), valid)
  for (const before of [{ ...receipt, postbootAccepted: false }, { ...receipt, source: 'd'.repeat(40) },
    { ...receipt, native: { source, bootId: 'not-a-boot' } }])
    assert.throws(() => verifyPackingCalculations(valid, before))
})

test('reject stale, incomplete, duplicate, incorrect or unsolicited fields', () => {
  const [a, b, c] = calculations
  for (const wrong of [{ ...valid, source: 'b'.repeat(40) }, { ...valid, bootId: bootId.replace('1', 'a') },
    { ...valid, extra: 'private' }, ...[[a, b], [a, b, c, a], [a, a, c], [a, b, { ...c, port: 18771 }],
      [a, { ...b, samples: [] }, c], [{ ...a, capacity: 12 }, b, c], [a, b, { ...c, invalidQuantityStatus: 200 }]]
      .map(rows => ({ ...valid, calculations: rows }))]) {
    assert.throws(() => verifyPackingCalculations(wrong, receipt),
      error => error.message === 'Installed site example results differ from the selected settings')
  }
})

test('saved limits remain pending until redeploy and keep the original port', () => {
  const item = { id: 'packing-node', image: 'sha256:' + 'a'.repeat(64), port: 18772, version: '24.15.0' }
  const service = { name: 'app', image: item.image, cpus: 0.5, memoryMb: 192 }
  const running = { hostPort: item.port, cpus: 0.5, memoryMb: 192, matchesSaved: true }
  const data = { resourceId: 'application:' + item.id, services: [service],
    siteExample: { hostPort: item.port, version: item.version, state: 'Healthy', running } }
  assert.deepEqual(limitSnapshot(data, item, 'initial').live, [0.5, 192])
  Object.assign(service, { cpus: 0.75, memoryMb: 256 })
  assert.throws(() => limitSnapshot(data, item, 'saved'))
  running.matchesSaved = false
  assert.deepEqual(limitSnapshot(data, item, 'saved').live, [0.5, 192])
  assert.throws(() => limitSnapshot(data, item, 'applied'))
  Object.assign(running, { cpus: 0.75, memoryMb: 256, matchesSaved: true })
  assert.throws(() => limitSnapshot(data, item, 'saved'))
  assert.deepEqual(limitSnapshot(data, item, 'applied').live, [0.75, 256])
  for (const patch of [{ hostPort: 18771 }, { cpus: 1 }, { memoryMb: 192 }, { matchesSaved: false }]) {
    const changed = structuredClone(data)
    Object.assign(changed.siteExample.running, patch)
    assert.throws(() => limitSnapshot(changed, item, 'applied'))
  }
})

test('bind the configuration request to its preview without logging private values', () => {
  const slug = 'packing-python'
  const resourceId = 'application:' + slug
  const preview = { resourceId, expectedFingerprint: 'before', inputTicket: 'private-test' }
  const plan = { planHash: 'approved' }
  const parameters = { slug, inputTicket: preview.inputTicket, inputKind: 'environment', expectedFingerprint: 'before' }
  const request = { resourceId, parameters, planHash: plan.planHash, confirmed: true }
  verifySettingsSubmission(slug, preview, plan, request)
  for (const patch of [{ confirmed: false }, { resourceId: 'application:packing-node' }, { planHash: 'other' },
    ...[{ slug: 'packing-node' }, { environment: 'private-test' }, { expectedFingerprint: 'after' },
      { inputKind: 'other' }, { inputTicket: 'other' }].map(change => ({ parameters: { ...parameters, ...change } }))])
    assert.throws(() => verifySettingsSubmission(slug, preview, plan, { ...request, ...patch }),
      error => error.message === 'Configuration submission differs from the approved preview')
  assert.throws(() => verifySettingsSubmission(slug, preview, {}, { ...request, planHash: undefined }))
})

test('a different successful job cannot satisfy the configuration check', () => {
  assert.throws(() => settingsJobState('a', { id: 'b', state: 'Succeeded' }))
  for (const state of ['Succeeded', 'Failed', 'Canceled', 'RolledBack'])
    assert.equal(settingsJobState('a', { id: 'a', state }), state)
  assert.equal(settingsJobState('a', { id: 'a', state: 'Running' }), 'waiting')
})
