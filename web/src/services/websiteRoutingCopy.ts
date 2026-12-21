import type { WebsiteDraft } from './websites'

export const routingCopyLimit = 64 * 1024
const format = 'whaledeck.static-routing.v1'

function requireValue(condition: unknown): asserts condition {
  if (!condition) throw new Error('INVALID_WEBSITE_ROUTING_COPY')
}

function bounded(value: unknown, maximum: number): value is string {
  return (
    typeof value === 'string' &&
    value.length > 0 &&
    value.length <= maximum &&
    value.trim() === value &&
    !/[\p{Cc}\p{Cf}]/u.test(value)
  )
}

function integer(value: number, max: number) {
  return Number.isSafeInteger(value) && value >= 0 && value <= max
}

// Local bindings are hints only. Never serialize a complete site, certificate or content root.
export function routingCopy(draft: WebsiteDraft) {
  const routing = draft.routing
  const limits = routing.transferLimits
  const redirect = routing.httpsRedirect
  return {
    format,
    displayName: draft.displayName,
    hostnames: [...routing.hostnames],
    isDefault: routing.isDefault,
    allowHttp01: routing.allowHttp01 ?? false,
    listeners: routing.listeners.map(({ address, port }) => ({
      address,
      port,
      tls: !!draft.tls?.listeners.some((l) => l.address === address && l.port === port),
    })),
    httpsRedirect: redirect?.statusCode
      ? {
          hostname: redirect.hostname,
          port: redirect.port,
          statusCode: redirect.statusCode,
        }
      : null,
    transferLimits: limits
      ? {
          maxConcurrentRequests: limits.maxConcurrentRequests,
          downloadKiBPerSecond: limits.downloadKiBPerSecond,
        }
      : null,
  }
}

export type RoutingCopy = ReturnType<typeof routingCopy>

export function readRoutingCopy(raw: string): RoutingCopy {
  requireValue(raw.length <= routingCopyLimit)
  const value = JSON.parse(raw) as RoutingCopy
  requireValue(value?.format === format && bounded(value.displayName, 96))
  requireValue(typeof value.isDefault === 'boolean' && typeof value.allowHttp01 === 'boolean')
  requireValue(
    Array.isArray(value.hostnames) &&
      value.hostnames.length <= 32 &&
      (value.isDefault || value.hostnames.length) &&
      new Set(value.hostnames).size === value.hostnames.length &&
      value.hostnames.every((h) => bounded(h, 255) && !/[\s/\\?#@%]/.test(h)),
  )
  requireValue(
    Array.isArray(value.listeners) && value.listeners.length > 0 && value.listeners.length <= 16,
  )
  const seen = new Set<string>()
  for (const listener of value.listeners) {
    requireValue(
      bounded(listener?.address, 64) &&
        /^[\da-fA-F:.]+$/.test(listener.address) &&
        integer(listener.port, 65535) &&
        listener.port > 0 &&
        typeof listener.tls === 'boolean',
    )
    const key = JSON.stringify([listener.address, listener.port])
    requireValue(!seen.has(key))
    seen.add(key)
  }
  const redirect = value.httpsRedirect
  if (redirect !== null) {
    requireValue(
      (redirect.statusCode === 307 || redirect.statusCode === 308) &&
        value.hostnames.includes(redirect.hostname) &&
        value.listeners.some((l) => l.tls && l.port === redirect.port) &&
        value.listeners.some((l) => !l.tls),
    )
  }
  const limits = value.transferLimits
  if (limits !== null)
    requireValue(
      integer(limits.maxConcurrentRequests, 65535) && integer(limits.downloadKiBPerSecond, 1048576),
    )
  // Only accept the exact exported representation, including unique keys and no hidden fields.
  const clean = {
    format,
    displayName: value.displayName,
    hostnames: value.hostnames,
    isDefault: value.isDefault,
    allowHttp01: value.allowHttp01,
    listeners: value.listeners.map(({ address, port, tls }) => ({ address, port, tls })),
    httpsRedirect: redirect && {
      hostname: redirect.hostname,
      port: redirect.port,
      statusCode: redirect.statusCode,
    },
    transferLimits: limits && {
      maxConcurrentRequests: limits.maxConcurrentRequests,
      downloadKiBPerSecond: limits.downloadKiBPerSecond,
    },
  }
  requireValue(JSON.stringify(clean, null, 2) === raw.trim())
  return clean
}

export function serializeRoutingCopy(draft: WebsiteDraft) {
  const copy = routingCopy(draft)
  requireValue(
    !draft.tls ||
      (draft.tls.listeners.length > 0 &&
        copy.listeners.filter((l) => l.tls).length === draft.tls.listeners.length),
  )
  const raw = JSON.stringify(copy, null, 2) + '\n'
  requireValue(new TextEncoder().encode(raw).byteLength <= routingCopyLimit)
  readRoutingCopy(raw)
  return raw
}
