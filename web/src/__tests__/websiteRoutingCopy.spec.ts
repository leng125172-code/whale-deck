import { describe, expect, it } from 'vitest'
import { readRoutingCopy, routingCopy, serializeRoutingCopy } from '../services/websiteRoutingCopy'
import {
  clearSiteArchives,
  expectedSiteArchive,
  readMigration,
  rememberArchive,
  siteForPacking,
  snapshotRouting,
} from '../services/websiteMigration'
import type { WebsiteDraft } from '../services/websites'

const endpoint = { address: '::1', port: 8443 }
const draft: WebsiteDraft = {
  siteId: 'original-id',
  displayName: '测试站',
  version: 2,
  state: 'Draft',
  catalogRevision: 4,
  createdAtUtc: '',
  updatedAtUtc: '',
  contentRootId: 'host-only',
  routing: {
    id: 'original-id',
    listeners: [{ address: '127.0.0.1', port: 8080 }, endpoint],
    hostnames: ['example.test'],
    isDefault: false,
    httpsRedirect: { hostname: 'example.test', port: 8443, statusCode: 308 },
    transferLimits: { maxConcurrentRequests: 12, downloadKiBPerSecond: 1024 },
  },
  tls: {
    certificateId: 'do-not-copy',
    certificateVersion: 3,
    publicSha256: 'local-fingerprint',
    listeners: [endpoint],
  },
}

describe('portable routing copy', () => {
  it('round trips public settings without local identities', () => {
    const text = serializeRoutingCopy(draft)
    expect(text).not.toMatch(/original-id|host-only|do-not-copy|local-fingerprint/)
    const copy = readRoutingCopy(text)
    expect(copy.httpsRedirect).toEqual(draft.routing.httpsRedirect)
    expect(copy.transferLimits).toEqual(draft.routing.transferLimits)
    expect(copy.listeners.map((l) => l.tls)).toEqual([false, true])
  })
  it('does not downgrade missing certificate listeners', () => {
    expect(() => serializeRoutingCopy({ ...draft, tls: { ...draft.tls!, listeners: [] } })).toThrow(
      'INVALID_WEBSITE_ROUTING_COPY',
    )
  })
  it('rejects duplicate fields', () => {
    expect(() =>
      readRoutingCopy(serializeRoutingCopy(draft).replace('{', '{"format":"old",')),
    ).toThrow('INVALID_WEBSITE_ROUTING_COPY')
  })
  const copy = routingCopy(draft)
  it.each([
    { format: 'new' },
    { siteId: 'existing' },
    { tls: { privateKey: 'invalid' } },
    { listeners: [...copy.listeners, copy.listeners[0]] },
    { hostnames: ['wrong.test'] },
    { hostnames: ['a\nb'] },
    { listeners: copy.listeners.map((l) => ({ ...l, tls: false })) },
    { transferLimits: { ...copy.transferLimits, maxConcurrentRequests: -1 } },
    { httpsRedirect: { ...copy.httpsRedirect, statusCode: 301 } },
  ])('rejects incompatible input %j', (patch) => {
    expect(() => readRoutingCopy(JSON.stringify({ ...copy, ...patch }, null, 2))).toThrow(
      'INVALID_WEBSITE_ROUTING_COPY',
    )
  })
})

describe('site migration manifest', () => {
  const archive = { bytes: 1024, sha256: 'A'.repeat(64), draftVersion: 2 }
  const manifest = { format: 'whaledeck.static-migration.v1', routing: routingCopy(draft), archive }
  const raw = JSON.stringify(manifest, null, 2)
  const folder = '123456781234423489011234567890ab'
  const path = folder + '/public'
  const siteId = siteForPacking(path)
  it('retains standalone routing imports', () => {
    expect(readMigration(serializeRoutingCopy(draft))).toEqual({
      routing: manifest.routing,
      archive: null,
    })
    expect(readMigration(raw)).toEqual({ routing: manifest.routing, archive })
  })
  it.each([
    { bytes: 0 },
    { bytes: 17 * 1024 ** 3 + 1 },
    { sha256: 'x' },
    { draftVersion: 1.5 },
    { file: '/etc' },
  ])('rejects invalid archive fields %j', (patch) => {
    expect(() =>
      readMigration(JSON.stringify({ ...manifest, archive: { ...archive, ...patch } }, null, 2)),
    ).toThrow('INVALID_WEBSITE_MIGRATION')
  })
  it('rejects hidden, duplicate and nested extra fields', () => {
    for (const data of [
      raw.replace('{', '{"format":"old",'),
      raw.replace('"bytes":', '"bytes":7,"bytes":'),
      raw.replace('"routing": {', '"routing": {"key":"hidden",'),
    ]) {
      expect(() => readMigration(data)).toThrow(/INVALID_WEBSITE/)
    }
  })
  it('requires the exact site and registered website root', () => {
    const local = { ...draft, siteId, contentRootId: 'whaledeck.files.sites' }
    expect(snapshotRouting(local, path).version).toBe(2)
    expect(() => snapshotRouting({ ...local, siteId: 'wrong' }, path)).toThrow(
      'INVALID_WEBSITE_MIGRATION',
    )
    expect(() =>
      snapshotRouting({ ...local, contentRootId: 'whaledeck.files.shared' }, path),
    ).toThrow('INVALID_WEBSITE_MIGRATION')
    expect(() => siteForPacking(path + '/nested')).toThrow('INVALID_WEBSITE_MIGRATION')
  })
  it('scopes the expected archive to the target and current subject', () => {
    try {
      rememberArchive('first', siteId, archive)
      expect(expectedSiteArchive('first', path)).toEqual(archive)
      expect(expectedSiteArchive('other', path)).toBeNull()
      expect(expectedSiteArchive('first', 'b'.repeat(32) + '/public')).toBeNull()
    } finally {
      clearSiteArchives()
    }
    expect(expectedSiteArchive('first', path)).toBeNull()
  })
})
