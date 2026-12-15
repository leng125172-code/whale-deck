import { expect, test, type Page } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'
import type { CertificateEntry, CertificateInspection } from '../src/services/websiteCertificates'

const id = '11111111-1111-4111-8111-111111111111'
const certificate: CertificateEntry = {
  certificate: {
    id,
    displayName: '检查网站证书',
    origin: 'SelfSigned',
    state: 'Active',
    version: 1,
    createdAtUtc: '2026-12-15T00:00:00Z',
    updatedAtUtc: '2026-12-15T00:00:00Z',
    information: {
      sha256: 'a'.repeat(64),
      subject: 'CN=inspection.test',
      issuer: 'CN=QA issuer',
      notBeforeUtc: '2026-12-14T00:00:00Z',
      notAfterUtc: '2027-01-14T00:00:00Z',
      keyAlgorithm: 'ECDSA',
      keyBits: 256,
      dnsNames: ['inspection.test'],
      ipAddresses: [],
      trustValidated: false,
    },
  },
  keyState: 'unavailable',
}
function inspection(): CertificateInspection {
  return {
    certificateId: id,
    certificateVersion: 1,
    publicSha256: 'b'.repeat(64),
    report: {
      leafSha256: 'a'.repeat(64),
      checkedAtUtc: '2026-12-15T00:05:00Z',
      systemChainTrusted: true,
      trustErrors: [],
      revocationStatus: 'Unknown',
      revocationErrors: ['RevocationStatusUnknown'],
      builtChainSha256: ['a'.repeat(64), 'c'.repeat(64)],
      trustStore: 'System',
      revocationMode: 'Offline',
      networkChecksPerformed: false,
      hostnameChecked: false,
    },
  }
}
async function fixture(page: Page) {
  let status = 200
  let wait: Promise<void> | undefined
  const reads: { method: string; version: string | null; body: string | null }[] = []
  let writes = 0
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request()
    const url = new URL(request.url())
    const path = url.pathname.replace('/api/v1/', '')
    if (path === 'websites/runtime')
      return route.fulfill({ json: { enabled: false, allocation: [] } })
    if (path === 'websites') return route.fulfill({ json: { items: [], nextAfter: null } })
    if (path === 'websites/certificates')
      return route.fulfill({ json: { items: [certificate], nextAfter: null } })
    if (path === `websites/certificates/${id}/inspection`) {
      reads.push({
        method: request.method(),
        version: url.searchParams.get('expectedVersion'),
        body: request.postData(),
      })
      if (wait) await wait
      return status === 200
        ? route.fulfill({ json: inspection() })
        : route.fulfill({ status, json: { code: 'REFUSED' } })
    }
    if (path.startsWith('websites/certificates/') && request.method() !== 'GET') {
      writes++
      return route.fulfill({ status: 503, json: { code: 'UNEXPECTED_WRITE' } })
    }
    return route.fulfill({ json: configurationResponse(request.url()) ?? [] })
  })
  return {
    reads,
    writes: () => writes,
    status: (value: number) => {
      status = value
    },
    wait: (value: Promise<void>) => {
      wait = value
    },
  }
}
async function open(page: Page) {
  await page.goto('/websites')
  const panel = page.getByRole('region', { name: '网站证书', exact: true })
  const row = panel
    .getByRole(page.viewportSize()!.width < 600 ? 'listitem' : 'row')
    .filter({ hasText: '检查网站证书' })
  await row.getByRole('button', { name: '查看证书', exact: true }).click()
  return panel
}

for (const width of [320, 1440])
  for (const colorScheme of ['light', 'dark'] as const)
    test(`${width}px ${colorScheme}: system issuer trust and unknown revocation stay separate`, async ({
      page,
    }, info) => {
      await page.setViewportSize({ width, height: 1100 })
      await page.emulateMedia({ colorScheme })
      const backend = await fixture(page)
      const panel = await open(page)
      await panel.getByRole('button', { name: '检查本机信任', exact: true }).click()
      const result = panel.getByRole('region', { name: '本机证书检查结果' })
      await expect(result).toContainText('本机签发链：受信任')
      await expect(result).toContainText('吊销状态：未知')
      await expect(result).toContainText('没有联网检查')
      await expect(panel).toContainText('密钥不可用')
      await expect(result).toContainText('检查版本：v1')
      expect(backend.reads).toEqual([{ method: 'GET', version: '1', body: null }])
      expect(backend.writes()).toBe(0)
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
        width + 1,
      )
      await panel.screenshot({ path: info.outputPath('certificate-inspection.png') })
    })

test('closing details aborts a delayed inspection without reopening the result', async ({
  page,
}) => {
  const backend = await fixture(page)
  let release!: () => void
  backend.wait(
    new Promise((resolve) => {
      release = resolve
    }),
  )
  const panel = await open(page)
  try {
    await panel.getByRole('button', { name: '检查本机信任', exact: true }).click()
    await expect.poll(() => backend.reads.length).toBe(1)
    await panel.getByRole('button', { name: '关闭证书详情', exact: true }).click()
  } finally {
    release()
  }
  await expect(panel.getByRole('region', { name: '网站证书详情' })).toHaveCount(0)
  await expect(panel.getByRole('region', { name: '本机证书检查结果' })).toHaveCount(0)
  expect(backend.writes()).toBe(0)
})

for (const status of [403, 409])
  test(`HTTP ${status} removes a previously displayed report`, async ({ page }) => {
    const backend = await fixture(page)
    const panel = await open(page)
    await panel.getByRole('button', { name: '检查本机信任', exact: true }).click()
    await expect(panel.getByRole('region', { name: '本机证书检查结果' })).toBeVisible()
    backend.status(status)
    await panel.getByRole('button', { name: '检查本机信任', exact: true }).click()
    await expect(panel.getByRole('region', { name: '本机证书检查结果' })).toHaveCount(0)
    await expect(panel).toContainText(
      status === 403 ? '登录或管理权限已失效' : '证书已变化或已删除',
    )
    expect(backend.writes()).toBe(0)
  })

for (const status of ['Revoked', 'Unknown', 'NotListed'])
  test('online inspection requires confirmation and shows ' + status, async ({ page }) => {
    await fixture(page)
    let calls = 0
    await page.route('**/api/v1/auth/csrf', (route) =>
      route.fulfill({ json: { headerName: 'X-XSRF-TOKEN', token: 'fixture' } }),
    )
    await page.route('**/inspection/online', (route) => {
      calls++
      const request = route.request()
      expect(request.method()).toBe('POST')
      expect(request.postDataJSON()).toEqual({ expectedVersion: 1, confirmed: true })
      expect(request.headers()['x-xsrf-token']).toBe('fixture')
      const value = inspection()
      return route.fulfill({
        json: {
          ...value,
          report: {
            local: value.report,
            status,
            entries: [
              {
                certificateSha256: value.report.leafSha256,
                result: {
                  status,
                  errorCode: null,
                  crlSha256: 'd'.repeat(64),
                  thisUpdateUtc: '2026-12-14T00:00:00Z',
                  nextUpdateUtc: '2026-12-16T00:00:00Z',
                },
              },
            ],
          },
        },
      })
    })
    const panel = await open(page)
    const start = panel.getByRole('button', { name: '联网检查吊销状态' })
    await start.click()
    await expect(panel).toContainText('阻止你用它再次发布')
    await panel.getByRole('button', { name: '取消', exact: true }).click()
    expect(calls).toBe(0)
    await start.click()
    await panel.getByRole('button', { name: '确认联网检查' }).click()
    const result = panel.getByRole('region', { name: '本机证书检查结果' })
    await expect(result).toContainText(
      status === 'Revoked' ? '已撤销' : status === 'Unknown' ? '未能核实' : '均未列出',
    )
    await expect(result).not.toContainText('没有联网检查')
    await expect(result.getByText('已禁止使用这张证书发布。', { exact: false })).toHaveCount(
      status === 'Revoked' ? 1 : 0,
    )
    expect(calls).toBe(1)
  })
