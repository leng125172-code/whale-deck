import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import test from 'node:test'
import { mkdtemp, readFile, rm, stat } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { requireTrafficResponse, waitForScheduledSample, availabilityDiagnostic, verifyTransferLimits, verifyAvailability, verifyHomepageReport, verifyTrafficDelta, verifyTrafficSearch } from './installed_website_business.mjs'

const siteId = '11111111-1111-4111-8111-111111111111'
const checkedAtUtc = '2026-12-15T08:30:00Z'
const home = Buffer.from('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>WhaleDeck website QA</title><p>whaledeck-website-business-proof-v1</p></html>\n')
const row = { atUtc: checkedAtUtc, durationMs: 2, bodyBytes: 152, status: 404 }

function sample() {
  const native = {
    siteId, publication: { siteId, active: true, publishedVersion: 3, generation: 'published' },
    missingRequest: { status: 404, bodyBytes: row.bodyBytes, generation: 'published' },
    nativeHttp: { status: 200, bodySha256: createHash('sha256').update(home).digest('hex') },
  }
  const before = {
    siteId, publishedVersion: 3, hours: 24, checkedAtUtc, containerLineLimit: 256, status: 404,
    statusClass: null, requests: 1, bodyBytes: 142, recent: [{ ...row, bodyBytes: 142 }],
    clientErrors: 1, serverErrors: 0, averageMs: 2, p95Ms: 2,
    minDurationMs: 0, minBodyBytes: 0, order: 'recent',
  }
  const filtered = { ...before, recent: [{ ...row }, ...before.recent], requests: 2, clientErrors: 2, bodyBytes: 294 }
  const all = { ...filtered, status: null, requests: 3, bodyBytes: 294 + home.length,
    recent: [...filtered.recent, { ...row, status: 200, bodyBytes: home.length }] }
  return { before, all, filtered, native }
}

test('checks the new response independently of an earlier 404', () => {
  const { before, all, filtered, native } = sample()
  assert.deepEqual(verifyTrafficDelta(before, all, filtered, native), {
    publishedVersion: 3, requests: 3, before404: 1, after404: 2,
    beforeBytes: 142, afterBytes: 294, missingBytes: 152,
  })
})

for (const [reason, alter] of Object.entries({
  'incorrect percentile': x => { x.all.p95Ms = 0 },
  'unrequested sorting': x => { x.filtered.order = 'largest' },
  'unrequested byte threshold': x => { x.filtered.minBodyBytes = 1024 },
  'unrequested duration threshold': x => { x.before.minDurationMs = 50 },
  'wrong website': x => { x.filtered.siteId = '22222222-2222-4222-8222-222222222222' },
  'old publication': x => { x.before.publishedVersion-- },
  'inactive site': x => { x.native.publication.active = false },
  'different generation': x => { x.native.missingRequest.generation = 'other' },
  'no new request': x => { x.filtered = x.before },
  'another host counted': x => { x.filtered.requests++; x.filtered.clientErrors++; x.filtered.recent.push(row); x.filtered.bodyBytes += row.bodyBytes },
  'wrong byte count': x => { x.native.missingRequest.bodyBytes++ },
  'unfiltered row': x => { x.filtered.recent[0].status = 200 },
  'raw request in row': x => { x.filtered.recent[0].uri = '/should-not-appear' },
  'unexpected field': x => { x.all.clientAddress = 'redacted' },
  'missing homepage': x => { x.all.recent.at(-1).bodyBytes = 0 },
})) {
  test('rejects ' + reason, () => {
    const x = sample()
    alter(x)
    assert.throws(() => verifyTrafficDelta(x.before, x.all, x.filtered, x.native), assert.AssertionError)
  })
}

test('compares the panel check with the published HTTP homepage and the guest response', () => {
  const { native } = sample()
  const observation = { result: 'Response', status: 200, tls: false, elapsedMs: 8 }
  const report = { siteId, checkedAtUtc, publishedVersion: 3, hostnameIndex: 0, listenerIndex: 0, observation }
  assert.deepEqual(verifyHomepageReport(report, native), observation)
  for (const invalid of [
    { siteId: 'other' }, { publishedVersion: 2 }, { listenerIndex: 1 }, { hostnameIndex: 1 },
    { observation: { ...observation, status: 404 } }, { observation: { ...observation, tls: true } },
    { observation: { ...observation, elapsedMs: -1 } }, { observation: { ...observation, detail: 'unexpected' } },
  ]) assert.throws(() => verifyHomepageReport({ ...report, ...invalid }, native), assert.AssertionError)
  native.nativeHttp.status = 403
  assert.throws(() => verifyHomepageReport(report, native), assert.AssertionError)
})

test('slowest ordering keeps the same sample and a size filter can eliminate all rows', () => {
  const { filtered } = sample()
  filtered.recent[1].durationMs = 30
  filtered.averageMs = 16
  filtered.p95Ms = 30
  const sorted = { ...filtered, order: 'slowest', recent: [...filtered.recent].reverse() }
  const empty = { ...filtered, minBodyBytes: 1024, requests: 0, clientErrors: 0,
    bodyBytes: 0, averageMs: null, p95Ms: null, recent: [] }
  verifyTrafficSearch(filtered, sorted, empty)
  for (const invalid of [filtered, { ...sorted, recent: filtered.recent }, { ...sorted, url: 'unsupported' }])
    assert.throws(() => verifyTrafficSearch(filtered, invalid, empty), assert.AssertionError)
  for (const invalid of [{ ...empty, p95Ms: 0 }, { ...empty, minBodyBytes: 0 }, { ...empty, serverErrors: 1 }])
    assert.throws(() => verifyTrafficSearch(filtered, sorted, invalid), assert.AssertionError)
})

test('requires a matching scheduled HTTP 200 and no approval data', () => {
  const dueAtUtc = '2026-12-15T08:35:00Z'
  const initial = { siteId, publishedVersion: 3, revision: 0, state: 'Disabled', consecutiveFailures: 0,
    listenerIndex: 0, hostnameIndex: 0, checkedAtUtc: null, dueAtUtc: null, lastResult: null, lastStatus: null }
  verifyAvailability(initial, siteId, 3, 'Disabled')
  const pending = { ...initial, revision: 1, state: 'Pending', dueAtUtc }
  verifyAvailability(pending, siteId, 3, 'Pending')
  const ok = { ...pending, state: 'Up', lastResult: 'Response', lastStatus: 200, checkedAtUtc }
  verifyAvailability(ok, siteId, 3, 'Up')
  for (const invalid of [pending, { ...ok, dueAtUtc: checkedAtUtc }, { ...ok, publishedVersion: 2 },
    { ...ok, lastStatus: 403 }, { ...ok, consecutiveFailures: 1 }, { ...ok, protectedGrant: 'unexpected' }]) {
    assert.throws(() => verifyAvailability(invalid, siteId, 3, 'Up'), assert.AssertionError)
  }
})

test('requires the exact site-wide concurrency and per-request rate settings', () => {
  const value = { maxConcurrentRequests: 8, downloadKiBPerSecond: 1024 }
  assert.deepEqual(verifyTransferLimits(value), value)
  for (const invalid of [null, undefined, {}, { ...value, maxConcurrentRequests: 0 },
    { ...value, downloadKiBPerSecond: 1023 }, { ...value, extra: 0 }]) {
    assert.throws(() => verifyTransferLimits(invalid))
  }
})

test('availability diagnostic limits output to known codes and never accepts a paused check', () => {
  const data = { state: 'Paused', issueCode: 'RuntimeChanged', pausedAtUtc: checkedAtUtc, owner: 'private',
    detail: 'never publish', protectedGrant: 'never publish' }
  assert.deepEqual(availabilityDiagnostic(data), {
    state: 'Paused', issue: 'RuntimeChanged', pausedAtUtc: '2026-12-15T08:30:00.000Z',
  })
  assert.deepEqual(availabilityDiagnostic({ state: 'Paused' }), { state: 'Paused', issue: null, pausedAtUtc: null })
  assert.deepEqual(availabilityDiagnostic({ state: 'unexpected', issueCode: 'private', pausedAtUtc: 'unknown' }),
    { state: 'Unknown', issue: null, pausedAtUtc: null })
  assert.throws(() => verifyAvailability(data, siteId, 3, 'Up'), assert.AssertionError)
})


const saved = { siteId, publishedVersion: 3, revision: 1, state: 'Up', consecutiveFailures: 0,
  listenerIndex: 0, hostnameIndex: 0, checkedAtUtc, dueAtUtc: '2026-12-15T08:35:00Z', lastResult: 'Response', lastStatus: 200 }

test('a postboot HTTP 200 is evidence only after a newer scheduled check', async () => {
  const newer = { ...saved, checkedAtUtc: saved.dueAtUtc, dueAtUtc: '2026-12-15T08:40:00Z' }
  const queue = [saved, { ...saved, checkedAtUtc: '2026-12-15T16:30:00+08:00' }, newer]
  const proof = await waitForScheduledSample(saved, siteId, 3, async () => queue.shift())
  assert.equal(proof.attempt, 3)
  assert.equal(proof.baseline.checkedAtUtc, checkedAtUtc)
  assert.equal(proof.current.checkedAtUtc, newer.checkedAtUtc)
  assert.equal(queue.length, 0)
})

test('a stale scheduled check times out, and a backwards clock fails immediately', async () => {
  let calls = 0
  await assert.rejects(waitForScheduledSample(saved, siteId, 3, async () => { calls++; return saved }),
    /No new scheduled homepage check/)
  assert.equal(calls, 39)
  const earlier = { ...saved, checkedAtUtc: '2026-12-15T08:25:00Z', dueAtUtc: checkedAtUtc }
  await assert.rejects(waitForScheduledSample(saved, siteId, 3, async () => earlier), /moved backwards/)
})

test('failed, paused or replaced schedules never pass by retrying an invalid observation', async () => {
  for (const invalid of [{ ...saved, state: 'Paused' }, { ...saved, lastStatus: 503 },
    { ...saved, publishedVersion: 4 }, { ...saved, issueCode: 'IdentityUnavailable' }, { ...saved, revision: 2 }]) {
    let calls = 0
    const read = async () => { calls++; return invalid }
    await assert.rejects(waitForScheduledSample(invalid, siteId, 3, read), assert.AssertionError)
    assert.equal(calls, 0)
    await assert.rejects(waitForScheduledSample(saved, siteId, 3, read), assert.AssertionError)
    assert.equal(calls, 1)
  }
})

test('traffic failure retains only the first safe request id and still fails validation', async t => {
  const traceId = '0HN12ABCD3456:0000000F'
  for (const [code, value, expected] of [
    ['WEBSITE_RUNTIME_UNAVAILABLE', traceId, traceId],
    ['WEBSITE_RUNTIME_UNAVAILABLE', 'private detail', null],
    ['OTHER', traceId, null],
    [null, null, null],
  ]) {
    const lab = await mkdtemp(join(tmpdir(), 'wd-traffic-test-'))
    t.after(() => rm(lab, { recursive: true, force: true }))
    const response = {
      status: () => 503,
      json: async () => {
        if (!code) throw new SyntaxError('not JSON')
        return { code, traceId: value, detail: 'private detail' }
      },
    }
    await assert.rejects(requireTrafficResponse(response, 'slowest', lab), /slowest failed with HTTP 503/)
    await assert.rejects(requireTrafficResponse(response, 'open', lab), { code: 'EEXIST' })
    const file = join(lab, 'website-traffic-failure.json')
    assert.deepEqual(JSON.parse(await readFile(file, 'utf8')), { step: 'slowest', status: 503, traceId: expected })
    assert.equal((await stat(file)).mode & 0o077, 0)
  }
})

test('traffic success still requires no-store and the original reply', async () => {
  const row = { requests: 1 }
  const response = { status: () => 200, json: async () => row, headers: () => ({}) }
  await assert.rejects(requireTrafficResponse(response, 'filter-404'), /no-store/)
  response.headers = () => ({ 'cache-control': 'no-store' })
  assert.equal(await requireTrafficResponse(response, 'filter-404'), row)
})
