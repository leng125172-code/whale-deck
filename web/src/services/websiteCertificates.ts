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
  origin: 'Imported' | 'SelfSigned'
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
  const value: unknown = await response.json()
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
    !['GoodFromCache', 'Revoked', 'Unknown', 'NotChecked'].includes(
      String(report.revocationStatus),
    ) ||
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
  return value as unknown as CertificateInspection
}
const base = 'websites/certificates'
export const websiteCertificates = {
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
