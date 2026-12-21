import { describe, expect, it } from 'vitest'
import { readRoutingCopy, routingCopy, serializeRoutingCopy } from '../services/websiteRoutingCopy'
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
