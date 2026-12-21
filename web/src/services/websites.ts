import { apiRequest } from './apiClient'

export interface WebsiteListener {
  address: string
  port: number
}
export interface WebsiteHttpsRedirect {
  hostname: string
  port: number
  statusCode: 0 | 307 | 308
}

export function sameRedirect(a?: WebsiteHttpsRedirect, b?: WebsiteHttpsRedirect) {
  if (a == null || b == null) return a == null && b == null
  return (
    a.hostname === b.hostname &&
    a.port === b.port &&
    a.statusCode === b.statusCode &&
    (a.statusCode === 0
      ? a.port === 0 && a.hostname === ''
      : (a.statusCode === 307 || a.statusCode === 308) &&
        Number.isInteger(a.port) &&
        a.port > 0 &&
        a.port <= 65535 &&
        !!a.hostname)
  )
}

export function redirectSummary(target?: WebsiteHttpsRedirect) {
  if (!target?.statusCode) return '不跳转到 HTTPS'
  const authority = target.hostname + (target.port === 443 ? '' : ':' + target.port)
  return `HTTP ${target.statusCode === 307 ? '临时' : '永久'}跳转到 https://${authority}（${target.statusCode}）`
}

export interface WebsiteTransferLimits {
  maxConcurrentRequests: number
  downloadKiBPerSecond: number
}

export function sameTransferLimits(a?: WebsiteTransferLimits, b?: WebsiteTransferLimits) {
  if (a == null || b == null) return a == null && b == null
  return (
    Number.isInteger(a.maxConcurrentRequests) &&
    a.maxConcurrentRequests >= 0 &&
    a.maxConcurrentRequests <= 65535 &&
    Number.isInteger(a.downloadKiBPerSecond) &&
    a.downloadKiBPerSecond >= 0 &&
    a.downloadKiBPerSecond <= 1048576 &&
    a.maxConcurrentRequests === b.maxConcurrentRequests &&
    a.downloadKiBPerSecond === b.downloadKiBPerSecond
  )
}

export function transferSummary(value?: WebsiteTransferLimits) {
  if (!value || (value.maxConcurrentRequests === 0 && value.downloadKiBPerSecond === 0))
    return '不限并发和下载速度'
  const requests = value.maxConcurrentRequests
  const rate = value.downloadKiBPerSecond
  return [
    requests ? `全站最多同时处理 ${requests} 个请求` : '不限并发',
    rate ? `单个请求限速 ${rate} KiB/s` : '不限下载速度',
  ].join('，')
}

export interface WebsiteRouting {
  id: string
  listeners: WebsiteListener[]
  hostnames: string[]
  isDefault: boolean
  allowHttp01?: boolean
  httpsRedirect?: WebsiteHttpsRedirect
  transferLimits?: WebsiteTransferLimits
}
export interface WebsiteTlsChange {
  certificateId: string
  certificateVersion: number
  listeners: WebsiteListener[]
}
export interface WebsiteTlsSnapshot extends WebsiteTlsChange {
  publicSha256: string
}
export interface WebsiteDraft {
  siteId: string
  displayName: string
  contentRootId: string
  tls?: WebsiteTlsSnapshot | null
  routing: WebsiteRouting
  version: number
  catalogRevision: number
  state: string
  createdAtUtc: string
  updatedAtUtc: string
}
export interface WebsitePublication {
  id: string
  siteId: string
  action: string
  state: string
  version: number
  expectedPublishedVersion: number
  expectedHostVersion: number
  resultCode: string | null
  replayed: boolean
}
export interface WebsiteStatus {
  draft: WebsiteDraft
  publishedVersion: number
  hostVersion: number
  publishedDraft: WebsiteDraft | null
  hostBusy: boolean
  activePublication: WebsitePublication | null
  latestPublication: WebsitePublication | null
}
export interface WebsiteRuntime {
  enabled: boolean
  supportsTls?: boolean
  supportsTraffic?: boolean
  supportsHomepageCheck?: boolean
  supportsHttpsRedirect?: boolean
  supportsTransferLimits?: boolean
  allocation: WebsiteListener[]
}
export interface WebsitePage {
  items: WebsiteDraft[]
  nextAfter: string | null
}
export interface WebsiteChange {
  tls?: WebsiteTlsChange | null
  displayName: string
  listeners: WebsiteListener[]
  hostnames: string[]
  isDefault: boolean
  allowHttp01?: boolean
  httpsRedirect?: WebsiteHttpsRedirect
  transferLimits?: WebsiteTransferLimits
  expectedVersion: number
}
export interface WebsitePlanCommand {
  draftVersion: number
  publishedVersion: number
  hostVersion: number
  action: 'Publish' | 'Unpublish'
}
export interface WebsitePlan extends WebsitePlanCommand {
  httpsRedirect?: WebsiteHttpsRedirect
  transferLimits?: WebsiteTransferLimits
  id: string
  siteId: string
  state: string
  expiresAtUtc: string
  confirmation: string
  notice: string
  tls?: WebsiteTlsSnapshot | null
}
export interface WebsiteRegistration {
  state: string
  publication: WebsitePublication | null
}

const path = (id: string) => `websites/${encodeURIComponent(id)}`
function write<T>(url: string, key: string, body: unknown, method = 'POST') {
  return apiRequest<T>(url, {
    method,
    headers: { 'Idempotency-Key': key },
    body: JSON.stringify(body),
  })
}
export interface WebsiteTrafficSearch {
  minDurationMs: number
  minBodyBytes: number
  order: 'recent' | 'slowest' | 'largest'
}
export interface WebsiteTraffic extends WebsiteTrafficSearch {
  p95Ms: number | null
  siteId: string
  publishedVersion: number
  checkedAtUtc: string
  hours: number
  statusClass: number | null
  status: number | null
  containerLineLimit: number
  requests: number
  bodyBytes: number
  clientErrors: number
  serverErrors: number
  averageMs: number | null
  recent: { atUtc: string; status: number; bodyBytes: number; durationMs: number }[]
}

export interface WebsiteAvailability {
  siteId: string
  publishedVersion: number
  revision: number
  listenerIndex: number
  hostnameIndex: number
  state: 'Disabled' | 'Paused' | 'Pending' | 'Up' | 'Down' | 'Indeterminate'
  consecutiveFailures: number
  lastResult:
    | 'Response'
    | 'Timeout'
    | 'ConnectionFailed'
    | 'TlsFailed'
    | 'GenerationMismatch'
    | 'CheckFailed'
    | null
  lastStatus: number | null
  checkedAtUtc: string | null
  issueCode?:
    | 'AdministratorRequired'
    | 'AuthorizationRequired'
    | 'RuntimeChanged'
    | 'IdentityUnavailable'
    | null
  pausedAtUtc?: string | null
  dueAtUtc: string | null
}

export interface WebsiteHomepageReport {
  siteId: string
  publishedVersion: number
  listenerIndex: number
  hostnameIndex: number
  checkedAtUtc: string
  observation: {
    result: 'Response' | 'Timeout' | 'ConnectionFailed' | 'GenerationMismatch' | 'TlsFailed'
    status: number | null
    elapsedMs: number
    tls: boolean
  }
}

export const websites = {
  availability: (
    id: string,
    signal: AbortSignal,
    input?: Pick<
      WebsiteAvailability,
      'publishedVersion' | 'revision' | 'listenerIndex' | 'hostnameIndex'
    > & { enabled: boolean },
  ) =>
    apiRequest<WebsiteAvailability>(
      `${path(id)}/availability`,
      input ? { method: 'PUT', body: JSON.stringify(input), signal } : { signal },
    ),
  checkHomepage: (
    id: string,
    publishedVersion: number,
    listenerIndex: number,
    hostnameIndex: number,
    signal: AbortSignal,
  ) =>
    apiRequest<WebsiteHomepageReport>(`${path(id)}/homepage-checks`, {
      method: 'POST',
      body: JSON.stringify({ publishedVersion, listenerIndex, hostnameIndex }),
      timeoutMs: 25000,
      signal,
    }),
  traffic: (
    id: string,
    hours: number,
    statusClass: number,
    search: WebsiteTrafficSearch,
    signal: AbortSignal,
  ) => {
    const query = new URLSearchParams({ hours: String(hours) })
    if (search.minDurationMs) query.set('minDurationMs', String(search.minDurationMs))
    if (search.minBodyBytes) query.set('minBodyBytes', String(search.minBodyBytes))
    if (search.order !== 'recent') query.set('order', search.order)
    if (statusClass) query.set(statusClass >= 100 ? 'status' : 'statusClass', String(statusClass))
    // Allow the agent's 20-second budget plus the BFF's scope and session checks.
    return apiRequest<WebsiteTraffic>(`${path(id)}/traffic?${query}`, { signal, timeoutMs: 25_000 })
  },
  runtime: () => apiRequest<WebsiteRuntime>('websites/runtime'),
  list: (after?: string) =>
    apiRequest<WebsitePage>(
      `websites?${new URLSearchParams({ take: '30', ...(after ? { after } : {}) })}`,
    ),
  get: (id: string) => apiRequest<WebsiteStatus>(path(id)),
  saveReceipt: (id: string, key: string) =>
    apiRequest<{ siteId: string; revisionId: string; version: number }>(
      `${path(id)}/draft/receipt`,
      {
        headers: { 'Idempotency-Key': key },
        cache: 'no-store',
      },
    ),
  save: (id: string, key: string, change: WebsiteChange) =>
    write<{ draft: WebsiteDraft; revisionId: string; replayed: boolean }>(
      `${path(id)}/draft`,
      key,
      change,
      'PUT',
    ),
  deleteDraft: (id: string, key: string, expectedVersion: number) =>
    write<{ draft: WebsiteDraft }>(`${path(id)}/draft/delete`, key, { expectedVersion }),
  prepare: (id: string, key: string, command: WebsitePlanCommand) =>
    write<WebsitePlan>(`${path(id)}/publication-plans`, key, command),
  confirm: (plan: WebsitePlan) =>
    write<WebsitePublication>(
      `websites/publication-plans/${encodeURIComponent(plan.id)}/confirm`,
      plan.id,
      {
        confirmation: plan.confirmation,
        confirmed: true,
      },
    ),
  resolve: (plan: WebsitePlan) =>
    write<WebsiteRegistration>(
      `websites/publication-plans/${encodeURIComponent(plan.id)}/resolve`,
      plan.id,
      {
        confirmation: plan.confirmation,
      },
    ),
  publication: (id: string) =>
    apiRequest<WebsitePublication>(`websites/publications/${encodeURIComponent(id)}`),
  cancel: (publication: WebsitePublication) =>
    write<WebsitePublication>(
      `websites/publications/${encodeURIComponent(publication.id)}/cancel`,
      publication.id,
      {
        expectedVersion: publication.version,
      },
    ),
}

export function websiteListenerLabel(listener: WebsiteListener) {
  return `${listener.address.includes(':') ? `[${listener.address}]` : listener.address}:${listener.port}`
}
export function websitePublicationLabel(state: string) {
  return (
    (
      {
        Queued: '等待执行',
        Executing: '发布执行中',
        Applied: '配置已发布',
        Restored: '本次发布失败，原配置已恢复',
        Unknown: '结果未知，需要核实',
        Cancelled: '已取消',
      } as Record<string, string>
    )[state] || state
  )
}
export function websitePublicationTerminal(state: string) {
  return ['Applied', 'Restored', 'Unknown', 'Cancelled'].includes(state)
}
