import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import test from 'node:test'
import { verifyTrafficDelta } from './installed_website_business.mjs'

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
    clientErrors: 1, serverErrors: 0, averageMs: 2,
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
