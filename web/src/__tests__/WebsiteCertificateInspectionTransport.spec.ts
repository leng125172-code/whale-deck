import { beforeEach, expect, it, vi } from 'vitest'
import { websiteCertificates } from '@/services/websiteCertificates'

const { request } = vi.hoisted(() => ({
  request:
    vi.fn<
      (
        path: string,
        init: RequestInit,
        read: (response: Response) => Promise<unknown>,
      ) => Promise<unknown>
    >(),
}))
vi.mock('@/services/apiClient', () => ({ apiRequest: request }))
const id = '11111111-1111-4111-8111-111111111111'
const report = () => ({
  leafSha256: 'a'.repeat(64),
  checkedAtUtc: '2026-12-15T00:00:00Z',
  systemChainTrusted: true,
  trustErrors: [],
  revocationStatus: 'Unknown',
  revocationErrors: ['RevocationStatusUnknown'],
  builtChainSha256: ['a'.repeat(64), 'c'.repeat(64)],
  trustStore: 'System',
  revocationMode: 'Offline',
  networkChecksPerformed: false,
  hostnameChecked: false,
})
const result = () => ({
  certificateId: id,
  certificateVersion: 1,
  publicSha256: 'b'.repeat(64),
  report: report(),
})
function respond(value: unknown) {
  request.mockImplementation(
    async (_path: string, _init: RequestInit, read: (response: Response) => Promise<unknown>) => {
      return read(new Response(JSON.stringify(value)))
    },
  )
}
beforeEach(() => {
  request.mockReset()
})

it('sends an abortable version-bound read and preserves unknown revocation independently of issuer trust', async () => {
  respond(result())
  const controller = new AbortController()
  const value = await websiteCertificates.inspect(id, 1, controller.signal)
  expect(request).toHaveBeenCalledWith(
    `websites/certificates/${id}/inspection?expectedVersion=1`,
    { signal: controller.signal },
    expect.any(Function),
  )
  expect(value.report.systemChainTrusted).toBe(true)
  expect(value.report.revocationStatus).toBe('Unknown')
  expect(value.report.hostnameChecked).toBe(false)
})

it.each([
  ['missing response', null],
  ['missing report', { ...result(), report: null }],
  ['unsafe version', { ...result(), certificateVersion: Number.MAX_SAFE_INTEGER + 1 }],
  ['bad public digest', { ...result(), publicSha256: 'not-a-digest' }],
  ['string trust flag', { ...result(), report: { ...report(), systemChainTrusted: 'false' } }],
  ['invalid timestamp', { ...result(), report: { ...report(), checkedAtUtc: 'not-a-date' } }],
  ['unrecognized revocation', { ...result(), report: { ...report(), revocationStatus: 'Valid' } }],
  ['claimed network check', { ...result(), report: { ...report(), networkChecksPerformed: true } }],
  ['claimed hostname check', { ...result(), report: { ...report(), hostnameChecked: true } }],
  [
    'contradictory trust error',
    { ...result(), report: { ...report(), trustErrors: ['UntrustedRoot'] } },
  ],
  [
    'wrong built leaf',
    { ...result(), report: { ...report(), builtChainSha256: ['d'.repeat(64)] } },
  ],
  [
    'clean revocation without trust',
    {
      ...result(),
      report: { ...report(), systemChainTrusted: false, revocationStatus: 'GoodFromCache' },
    },
  ],
])('rejects %s instead of rendering an unchecked success', async (_name, payload) => {
  respond(payload)
  await expect(websiteCertificates.inspect(id, 1, new AbortController().signal)).rejects.toThrow(
    'CERTIFICATE_INSPECTION_RESPONSE_INVALID',
  )
})
