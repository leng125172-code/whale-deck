import { apiRequest } from './apiClient'

export interface CertificateInformation {
  sha256: string
  subject: string
  issuer: string
  notBeforeUtc: string
  notAfterUtc: string
  keyAlgorithm: string
  keyBits: number
  dnsNames: string[]
  ipAddresses: string[]
  trustValidated: boolean
}
export interface CertificateSnapshot {
  id: string
  displayName: string
  origin: 'Imported' | 'SelfSigned' | 'Acme'
  state: 'Active' | 'Deleted'
  version: number
  information: CertificateInformation
  createdAtUtc: string
  updatedAtUtc: string
}
export interface CertificateEntry {
  certificate: CertificateSnapshot
  keyState: 'stored' | 'unavailable'
}
export interface CertificatePage {
  items: CertificateEntry[]
  nextAfter: string | null
}
export interface CertificateResult {
  certificate: CertificateSnapshot
  replayed: boolean
}
export interface CertificateChainReport {
  leafSha256: string
  checkedAtUtc: string
  systemChainTrusted: boolean
  trustErrors: string[]
  revocationStatus: 'GoodFromCache' | 'Revoked' | 'Unknown' | 'NotChecked'
  revocationErrors: string[]
  builtChainSha256: string[]
  trustStore: 'System'
  revocationMode: 'Offline'
  networkChecksPerformed: false
  hostnameChecked: false
}
export interface CertificateInspection {
  onlineStatus?: 'Revoked' | 'NotListed' | 'Unknown'
  certificateId: string
  certificateVersion: number
  publicSha256: string
  report: CertificateChainReport
}
const hash = (value: unknown): value is string =>
  typeof value === 'string' && /^[a-f0-9]{64}$/.test(value)
const record = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value)
const errors = (value: unknown): value is string[] =>
  Array.isArray(value) &&
  value.length <= 64 &&
  value.every((item) => typeof item === 'string' && /^[A-Za-z0-9_, ]{1,512}$/.test(item))

async function readInspection(response: Response): Promise<CertificateInspection> {
  return parseInspection(await response.json())
}
function parseInspection(value: unknown): CertificateInspection {
  if (!record(value) || !record(value.report))
    throw new Error('CERTIFICATE_INSPECTION_RESPONSE_INVALID')
  const report = value.report
  if (
    typeof value.certificateId !== 'string' ||
    !/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/.test(value.certificateId) ||
    !Number.isSafeInteger(value.certificateVersion) ||
    (value.certificateVersion as number) < 1 ||
    !hash(value.publicSha256) ||
    !hash(report.leafSha256) ||
    typeof report.checkedAtUtc !== 'string' ||
    !/(Z|[+-]\d{2}:\d{2})$/.test(report.checkedAtUtc) ||
    !Number.isFinite(Date.parse(report.checkedAtUtc)) ||
    typeof report.systemChainTrusted !== 'boolean' ||
    !errors(report.trustErrors) ||
    !errors(report.revocationErrors) ||
    typeof report.revocationStatus !== 'string' ||
    !['GoodFromCache', 'Revoked', 'Unknown', 'NotChecked'].includes(report.revocationStatus) ||
    !Array.isArray(report.builtChainSha256) ||
    report.builtChainSha256.length > 256 ||
    !report.builtChainSha256.every(hash) ||
    report.trustStore !== 'System' ||
    report.revocationMode !== 'Offline' ||
    report.networkChecksPerformed !== false ||
    report.hostnameChecked !== false ||
    (report.systemChainTrusted &&
      (report.trustErrors.length !== 0 || report.builtChainSha256[0] !== report.leafSha256)) ||
    (report.revocationStatus === 'GoodFromCache' && !report.systemChainTrusted)
  )
    throw new Error('CERTIFICATE_INSPECTION_RESPONSE_INVALID')
  if ('onlineStatus' in value) throw new Error('CERTIFICATE_INSPECTION_RESPONSE_INVALID')
  return value as unknown as CertificateInspection
}
export interface CertificateExpiry {
  checkedAtUtc: string
  items: {
    certificateId: string
    version: number
    displayName: string
    notAfterUtc: string
    isCurrent: boolean
    stage: 'Expired' | 'Day' | 'Week' | 'Month'
    publishedSites: { siteId: string; displayName: string }[]
  }[]
}
export interface AcmeRenewal {
  revision: number
  state: 'Scheduled' | 'Paused' | 'Disabled'
  dueAtUtc: string | null
}
export interface AcmeOrder {
  renewal?: AcmeRenewal | null
  id: string
  siteId: string
  certificateId: string
  publishedVersion: number
  expectedCertificateVersion: number
  domains: string[]
  state:
    | 'Submitting'
    | 'ReceiptPending'
    | 'Closed'
    | 'Ordered'
    | 'Queued'
    | 'Verifying'
    | 'VerificationFailed'
    | 'Issued'
    | 'Stored'
  updatedAtUtc: string
  closeAfterUtc?: string | null
}
export interface AcmeApplication {
  siteId: string
  publishedVersion: number
  certificateId: string
  expectedVersion: number
  domains: string[]
  acceptedTerms: string | null
  confirmed: true
}
const base = 'websites/certificates'
export const websiteCertificates = {
  directory: (signal: AbortSignal) =>
    apiRequest<{ authority: string; terms: string | null }>(`${base}/acme/directory`, {
      method: 'POST',
      signal,
      timeoutMs: 35000,
      body: JSON.stringify({ confirmed: true }),
    }),
  submitOrder: (id: string, body: AcmeApplication, signal: AbortSignal) =>
    apiRequest<AcmeOrder>(`${base}/acme/${encodeURIComponent(id)}/submit`, {
      method: 'POST',
      signal,
      timeoutMs: 180000,
      headers: { 'Idempotency-Key': id },
      body: JSON.stringify(body),
    }),
  reviewOrder: (id: string, signal: AbortSignal) =>
    apiRequest<AcmeOrder>(`${base}/acme/${encodeURIComponent(id)}/review`, {
      method: 'POST',
      signal,
      timeoutMs: 65000,
      headers: { 'Idempotency-Key': id },
      body: JSON.stringify({ confirmed: true }),
    }),
  setRenewal: (order: AcmeOrder, enabled: boolean, signal: AbortSignal) =>
    apiRequest<AcmeRenewal>(`${base}/acme/${encodeURIComponent(order.id)}/renewal`, {
      method: 'POST',
      signal,
      headers: { 'Idempotency-Key': order.id },
      body: JSON.stringify({
        certificateId: order.certificateId,
        certificateVersion: order.expectedCertificateVersion + 1,
        revision: order.renewal?.revision,
        enabled,
        confirmed: true,
      }),
    }),
  closeOrder: (order: AcmeOrder, signal: AbortSignal) =>
    apiRequest<AcmeOrder>(`${base}/acme/${encodeURIComponent(order.id)}/close`, {
      method: 'POST',
      signal,
      headers: { 'Idempotency-Key': order.id },
      body: JSON.stringify({
        certificateId: order.certificateId,
        expectedState: order.state,
        confirmed: true,
      }),
    }),
  verifyOrder: (id: string, signal: AbortSignal) =>
    apiRequest<AcmeOrder>(`${base}/acme/${encodeURIComponent(id)}/verify`, {
      method: 'POST',
      signal,
      headers: { 'Idempotency-Key': id },
      body: JSON.stringify({ confirmed: true }),
    }),
  orders: (signal: AbortSignal, after?: string) =>
    apiRequest<{ items: AcmeOrder[]; nextAfter: string | null }>(
      `${base}/acme${after ? '?after=' + encodeURIComponent(after) : ''}`,
      { signal },
    ),
  storeOrder: (order: AcmeOrder, displayName: string, signal: AbortSignal) =>
    apiRequest<CertificateResult>(`${base}/acme/${encodeURIComponent(order.id)}/store`, {
      method: 'POST',
      signal,
      headers: { 'Idempotency-Key': order.id },
      body: JSON.stringify({
        displayName,
        certificateId: order.certificateId,
        expectedVersion: order.expectedCertificateVersion,
        confirmed: true,
      }),
    }),
  expiry: (signal: AbortSignal) => apiRequest<CertificateExpiry>(`${base}/expiry`, { signal }),
  inspectOnline: (id: string, expectedVersion: number, signal: AbortSignal) =>
    apiRequest<CertificateInspection>(
      `${base}/${encodeURIComponent(id)}/inspection/online`,
      {
        method: 'POST',
        body: JSON.stringify({ expectedVersion, confirmed: true }),
        signal,
        timeoutMs: 25000,
      },
      async (response) => {
        const value: unknown = await response.json()
        if (!record(value) || !record(value.report))
          throw new Error('CERTIFICATE_INSPECTION_RESPONSE_INVALID')
        const { local, status, entries } = value.report
        const result = parseInspection({ ...value, report: local })
        const chain = result.report.builtChainSha256
        if (
          !Array.isArray(entries) ||
          entries.length > 15 ||
          (status !== 'NotListed' && status !== 'Revoked' && status !== 'Unknown') ||
          entries.some(
            (item, index) =>
              !record(item) ||
              !hash(item.certificateSha256) ||
              item.certificateSha256 !== chain[index] ||
              !record(item.result) ||
              typeof item.result.status !== 'string' ||
              !['NotListed', 'Revoked', 'Unknown'].includes(item.result.status),
          ) ||
          (status === 'Revoked' &&
            result.report.revocationStatus !== 'Revoked' &&
            !entries.some((item) => item.result.status === 'Revoked')) ||
          (status !== 'Revoked' &&
            (result.report.revocationStatus === 'Revoked' ||
              entries.some((item) => item.result.status === 'Revoked'))) ||
          (status === 'NotListed' &&
            (!result.report.systemChainTrusted ||
              entries.length === 0 ||
              entries.length !== chain.length - 1 ||
              entries.some(
                (item) =>
                  item.result.status !== 'NotListed' ||
                  item.result.errorCode !== null ||
                  !hash(item.result.crlSha256) ||
                  !(Date.parse(item.result.nextUpdateUtc) > Date.parse(result.report.checkedAtUtc)),
              )))
        )
          throw new Error('CERTIFICATE_INSPECTION_RESPONSE_INVALID')
        return { ...result, onlineStatus: status }
      },
    ),
  inspect: (id: string, version: number, signal: AbortSignal) =>
    apiRequest<CertificateInspection>(
      `${base}/${encodeURIComponent(id)}/inspection?${new URLSearchParams({ expectedVersion: String(version) })}`,
      { signal },
      readInspection,
    ),
  list: (after?: string) =>
    apiRequest<CertificatePage>(
      `${base}?${new URLSearchParams({ take: '30', ...(after ? { after } : {}) })}`,
    ),
  receipt: (key: string) =>
    apiRequest<CertificateResult>(`${base}/changes/${encodeURIComponent(key)}`),
  save: (id: string, key: string, mode: 'import' | 'self-signed', body: object) =>
    apiRequest<CertificateResult>(`${base}/${encodeURIComponent(id)}/${mode}`, {
      method: 'PUT',
      headers: { 'Idempotency-Key': key },
      body: JSON.stringify(body),
    }),
  remove: (id: string, key: string, expectedVersion: number) =>
    apiRequest<CertificateResult>(`${base}/${encodeURIComponent(id)}/delete`, {
      method: 'POST',
      headers: { 'Idempotency-Key': key },
      body: JSON.stringify({ expectedVersion, confirmed: true }),
    }),
}
