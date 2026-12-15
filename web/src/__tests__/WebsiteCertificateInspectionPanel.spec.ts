import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import WebsiteCertificatesPanel from '@/components/WebsiteCertificatesPanel.vue'
import { ApiError } from '@/services/apiClient'
import type { CertificateEntry, CertificateInspection } from '@/services/websiteCertificates'

const controls = vi.hoisted(() => ({
  identity: null as null | ((subject: string | null, admin?: boolean) => void),
  expiry: vi.fn<(signal: AbortSignal) => Promise<unknown>>(),
  list: vi.fn<(after?: string) => Promise<unknown>>(),
  inspect:
    vi.fn<(id: string, version: number, signal: AbortSignal) => Promise<CertificateInspection>>(),
  save: vi.fn<(...args: unknown[]) => Promise<unknown>>(),
  remove: vi.fn<(...args: unknown[]) => Promise<unknown>>(),
  receipt: vi.fn<(...args: unknown[]) => Promise<unknown>>(),
}))
vi.mock('@/services/authSession', async () => {
  const { ref } = await import('vue')
  const authenticated = ref(true)
  const user = ref<{ subject: string; isAdministrator: boolean } | null>({
    subject: 'owner',
    isAdministrator: true,
  })
  controls.identity = (subject, admin = true) => {
    user.value = subject ? { subject, isAdministrator: admin } : null
    authenticated.value = subject !== null
  }
  return { authSession: { authenticated, user } }
})
vi.mock('@/services/websiteCertificates', () => ({ websiteCertificates: controls }))

const entry = (
  id = '11111111-1111-4111-8111-111111111111',
  name = '检查证书',
): CertificateEntry => ({
  certificate: {
    id,
    displayName: name,
    origin: 'SelfSigned',
    state: 'Active',
    version: 1,
    createdAtUtc: '2026-12-15T00:00:00Z',
    updatedAtUtc: '2026-12-15T00:00:00Z',
    information: {
      sha256: 'a'.repeat(64),
      subject: 'CN=check.test',
      issuer: 'CN=QA issuer',
      notBeforeUtc: '2026-12-14T00:00:00Z',
      notAfterUtc: '2027-01-14T00:00:00Z',
      keyAlgorithm: 'ECDSA',
      keyBits: 256,
      dnsNames: ['check.test'],
      ipAddresses: [],
      trustValidated: false,
    },
  },
  keyState: 'unavailable',
})
const result = (certificate = entry().certificate): CertificateInspection => ({
  certificateId: certificate.id,
  certificateVersion: certificate.version,
  publicSha256: 'b'.repeat(64),
  report: {
    leafSha256: certificate.information.sha256,
    checkedAtUtc: '2026-12-15T00:05:00Z',
    systemChainTrusted: true,
    trustErrors: [],
    revocationStatus: 'Unknown',
    revocationErrors: ['RevocationStatusUnknown'],
    builtChainSha256: ['a'.repeat(64)],
    trustStore: 'System',
    revocationMode: 'Offline',
    networkChecksPerformed: false,
    hostnameChecked: false,
  },
})
const wrappers: VueWrapper[] = []
beforeEach(() => {
  for (const mock of [
    controls.expiry,
    controls.list,
    controls.inspect,
    controls.save,
    controls.remove,
    controls.receipt,
  ])
    mock.mockReset()
  controls.identity!('owner')
  controls.expiry.mockResolvedValue({ items: [] })
  controls.list.mockResolvedValue({
    items: [entry(), entry('22222222-2222-4222-8222-222222222222', '另一张证书')],
    nextAfter: null,
  })
  controls.inspect.mockResolvedValue(result())
})
afterEach(() => wrappers.splice(0).forEach((wrapper) => wrapper.unmount()))
async function click(wrapper: VueWrapper, name: string) {
  const target = wrapper.findAll('button').find((button) => button.text() === name)
  expect(target).toBeDefined()
  await target!.trigger('click')
}
async function create() {
  const wrapper = mount(WebsiteCertificatesPanel, { global: { plugins: [ElementPlus] } })
  wrappers.push(wrapper)
  await flushPromises()
  await wrapper.get('.certificate-cards article button').trigger('click')
  await flushPromises()
  return wrapper
}

it('checks public material with an unavailable key and keeps trusted issuer separate from unknown revocation', async () => {
  const wrapper = await create()
  await click(wrapper, '检查本机信任')
  await flushPromises()
  expect(controls.inspect).toHaveBeenCalledWith(entry().certificate.id, 1, expect.any(AbortSignal))
  const text = wrapper.get('[aria-label="本机证书检查结果"]').text()
  expect(text).toContain('本机签发链：受信任')
  expect(text).toContain('吊销状态：未知')
  expect(text).toContain('没有联网检查')
  expect(controls.save).not.toHaveBeenCalled()
})

it('marks revoked status as an alert rather than an overall success', async () => {
  const value = result()
  value.report.revocationStatus = 'Revoked'
  controls.inspect.mockResolvedValue(value)
  const wrapper = await create()
  await click(wrapper, '检查本机信任')
  await flushPromises()
  expect(wrapper.get('[aria-label="本机证书检查结果"] [role="alert"]').text()).toContain('已撤销')
})

it('shows an untrusted chain without treating unknown revocation as clean', async () => {
  const value = result()
  value.report.systemChainTrusted = false
  value.report.trustErrors = ['UntrustedRoot']
  controls.inspect.mockResolvedValue(value)
  const wrapper = await create()
  await click(wrapper, '检查本机信任')
  await flushPromises()
  const text = wrapper.get('[aria-label="本机证书检查结果"]').text()
  expect(text).toContain('不受信任或链无效')
  expect(text).toContain('吊销状态：未知')
})

it.each([
  ['GoodFromCache', '本地缓存显示未撤销'],
  ['NotChecked', '本次未检查'],
] as const)('labels %s without claiming a fresh network check', async (status, text) => {
  const value = result()
  value.report.revocationStatus = status
  controls.inspect.mockResolvedValue(value)
  const wrapper = await create()
  await click(wrapper, '检查本机信任')
  await flushPromises()
  const resultText = wrapper.get('[aria-label="本机证书检查结果"]').text()
  expect(resultText).toContain(text)
  expect(resultText).toContain('没有联网检查')
})

it.each(['id', 'version', 'fingerprint'])(
  'does not display a result with a different %s',
  async (mode) => {
    const value = result()
    if (mode === 'id') value.certificateId = '22222222-2222-4222-8222-222222222222'
    if (mode === 'version') value.certificateVersion = 2
    if (mode === 'fingerprint') value.report.leafSha256 = 'c'.repeat(64)
    controls.inspect.mockResolvedValue(value)
    const wrapper = await create()
    await click(wrapper, '检查本机信任')
    await flushPromises()
    expect(wrapper.find('[aria-label="本机证书检查结果"]').exists()).toBe(false)
    expect(wrapper.text()).toContain('检查未完成')
  },
)

it.each(['close', 'other-certificate', 'refresh', 'unmount'])(
  'aborts and ignores a late response after %s',
  async (action) => {
    let complete!: (value: CertificateInspection) => void
    controls.inspect.mockReturnValue(
      new Promise((resolve) => {
        complete = resolve
      }),
    )
    const wrapper = await create()
    await click(wrapper, '检查本机信任')
    await flushPromises()
    const signal = controls.inspect.mock.calls[0]![2] as AbortSignal
    if (action === 'close') await click(wrapper, '关闭证书详情')
    if (action === 'other-certificate')
      await wrapper.findAll('.certificate-cards article')[1]!.get('button').trigger('click')
    if (action === 'refresh') await click(wrapper, '刷新证书')
    if (action === 'unmount') wrapper.unmount()
    expect(signal.aborted).toBe(true)
    complete(result())
    await flushPromises()
    expect(wrapper.find('[aria-label="本机证书检查结果"]').exists()).toBe(false)
  },
)

it.each(['logout', 'new-user', 'permission'])(
  'clears checks on %s and refuses the old response',
  async (action) => {
    let complete!: (value: CertificateInspection) => void
    controls.inspect.mockReturnValue(
      new Promise((resolve) => {
        complete = resolve
      }),
    )
    const wrapper = await create()
    await click(wrapper, '检查本机信任')
    await flushPromises()
    const signal = controls.inspect.mock.calls[0]![2] as AbortSignal
    controls.list.mockResolvedValue({ items: [], nextAfter: null })
    controls.identity!(
      action === 'logout' ? null : action === 'new-user' ? 'peer' : 'owner',
      action !== 'permission',
    )
    complete(result())
    await flushPromises()
    expect(signal.aborted).toBe(true)
    expect(wrapper.find('[aria-label="本机证书检查结果"]').exists()).toBe(false)
    expect(wrapper.find('[aria-label="网站证书详情"]').exists()).toBe(false)
  },
)

it.each([403, 409])('clears an existing report on HTTP %s', async (status) => {
  const wrapper = await create()
  await click(wrapper, '检查本机信任')
  await flushPromises()
  expect(wrapper.find('[aria-label="本机证书检查结果"]').exists()).toBe(true)
  controls.inspect.mockRejectedValue(new ApiError('Refused', status, {}))
  await click(wrapper, '检查本机信任')
  await flushPromises()
  expect(wrapper.find('[aria-label="本机证书检查结果"]').exists()).toBe(false)
  expect(wrapper.text()).toContain(status === 403 ? '登录或管理权限已失效' : '证书已变化或已删除')
})

it('aborts the expiry query on account change and ignores the old reply', async () => {
  let finish!: (value: unknown) => void
  controls.expiry.mockReturnValueOnce(
    new Promise((resolve) => {
      finish = resolve
    }),
  )
  const wrapper = await create()
  const signal = controls.expiry.mock.calls[0]![0]
  controls.identity!('another')
  await flushPromises()
  expect(signal.aborted).toBe(true)
  finish({
    items: [
      {
        certificateId: 'old',
        displayName: '上个账号的证书',
        version: 1,
        stage: 'Expired',
        publishedSites: [],
        notAfterUtc: '2026-01-01T00:00:00Z',
      },
    ],
  })
  await flushPromises()
  expect(wrapper.text()).not.toContain('上个账号的证书')
})

it('does not retain certificate data after the expiry endpoint denies access', async () => {
  controls.expiry.mockRejectedValue(new ApiError('Refused', 403, {}))
  const wrapper = mount(WebsiteCertificatesPanel, { global: { plugins: [ElementPlus] } })
  wrappers.push(wrapper)
  await flushPromises()
  expect(wrapper.text()).toContain('管理权限已失效')
  expect(wrapper.findAll('.certificate-cards article')).toHaveLength(0)
})
