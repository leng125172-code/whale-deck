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
const base = 'websites/certificates'
export const websiteCertificates = {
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
