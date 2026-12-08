import { expect, test, type Page } from '@playwright/test'

const productionPreview = process.env.WHALEDECK_PRODUCTION_PREVIEW_URL
if (productionPreview) test.use({ baseURL: productionPreview })

const reportSha256 = 'a'.repeat(64)
const report = {
  reportSha256,
  releaseSha256: 'b'.repeat(64),
  sourceRevision: 'c'.repeat(40),
  databaseRevision: 'd'.repeat(40),
  architecture: 'amd64',
  generatorVersion: '1.57.2',
  scannerVersion: '0.122.1',
  databaseBuiltAt: '2026-12-08T06:21:43Z',
  sizeBytes: 153600,
  images: [{ target: 'app-api', manifestDigest: `sha256:${'e'.repeat(64)}`, packages: 154 }],
}

async function installFixture(page: Page, administrator: boolean) {
  const state = { calls: 0, denied: false }
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', async (route) => {
    const path = new URL(route.request().url()).pathname.replace('/api/v1/', '')
    if (path === 'auth/me')
      return route.fulfill({
        json: {
          subject: 'release-audit-fixture',
          name: 'Audit Fixture',
          groups: [],
          isAdministrator: administrator,
          permissionExpiresAtUtc: new Date(Date.now() + 60_000).toISOString(),
        },
      })
    if (path === 'security/release-audits') {
      state.calls++
      if (state.denied) return route.fulfill({ status: 403, json: { title: '访问已拒绝' } })
      return route.fulfill({ json: { reports: [report], unavailableReports: 0 } })
    }
    if (path === `security/release-audits/${reportSha256}`)
      return route.fulfill({
        json: {
          report,
          findings: {
            scannedAt: '2026-12-08T06:40:00Z',
            matches: 5,
            openMatches: 3,
            exceptedMatches: 2,
            matchesWithFixes: 4,
          },
        },
      })
    if (path.startsWith('notifications'))
      return route.fulfill({ json: { items: [], unreadCount: 0, nextCursor: null } })
    return route.fulfill({ json: [] })
  })
  return state
}

test('the mobile administrator can inspect a report and a refusal clears it', async ({
  page,
}, testInfo) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.emulateMedia({ colorScheme: 'dark' })
  const fixture = await installFixture(page, true)
  await page.goto('/security/release-audits')
  await expect(page.getByRole('heading', { name: '镜像审计报告' })).toBeVisible()
  await expect
    .poll(() => page.evaluate(() => document.documentElement.classList.contains('dark')))
    .toBe(true)
  await page.getByRole('button', { name: '查看', exact: true }).click()
  await expect(page.getByText('5 条 · 3 条待处理 · 2 条例外 · 4 条含修复版本')).toBeVisible()
  await expect(page.getByRole('link', { name: '下载 ZIP' })).toHaveAttribute(
    'href',
    `/api/v1/security/release-audits/${reportSha256}/download`,
  )
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  )
  await testInfo.attach('mobile-release-audit', {
    body: await page.screenshot(),
    contentType: 'image/png',
  })

  fixture.denied = true
  await page.getByRole('button', { name: '刷新', exact: true }).click()
  await expect(page.getByText('访问已拒绝')).toBeVisible()
  await expect(page.getByRole('link', { name: '下载 ZIP' })).toHaveCount(0)
})

test.describe('production report navigation', () => {
  test.skip(!productionPreview, 'Requires a built production preview')
  test('an ordinary member cannot open the report route or request the report list', async ({
    page,
  }) => {
    const fixture = await installFixture(page, false)
    await page.goto('/security/release-audits')
    await expect(page).toHaveURL(/\/forbidden$/)
    await expect(page.getByRole('heading', { name: '镜像审计报告' })).toHaveCount(0)
    expect(fixture.calls).toBe(0)
  })
})
