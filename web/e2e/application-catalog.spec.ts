import { expect, test, type Page } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

const images = Array.from({ length: 20 }, (_, i) => ({
  id: 'tool-' + (i + 1),
  name: 'Tool ' + (i + 1),
  image: 'library/tool-' + (i + 1),
  source: 'xuanyuan',
  version: 'latest',
  category: i % 2 === 0 ? '数据库与缓存' : '网站与代理',
  description: '',
  installed: false,
  state: null,
  iconUrl: null,
}))
const local = ['采购单生成器', '.NET 示例', 'Node/Vue 示例', 'Python 示例'].map((name, i) => ({
  ...images[0],
  id: 'local-' + i,
  name,
  image: 'local/example-' + i,
  source: i ? 'site-example' : 'bundled',
  category: i ? '网站示例' : '办公',
  version: ['1.0', '10', '22', '3.14'][i],
  available: i !== 3,
  unavailableReason: i === 3 ? '缺少镜像' : null,
}))
async function openCatalog(page: Page, snapshot: () => unknown) {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', (route) => {
    const url = route.request().url()
    return route.fulfill({
      json: new URL(url).pathname.endsWith('/applications/popular')
        ? snapshot()
        : configurationResponse(url),
    })
  })
  await page.goto('/applications')
  await page.getByText('热门目录', { exact: true }).click()
}
async function select(page: Page, field: string, value: string) {
  await page
    .locator('.el-select__wrapper')
    .filter({ has: page.getByRole('combobox', { name: field }) })
    .click()
  await page.getByRole('option', { name: value, exact: true }).click()
}
for (const width of [1440, 390, 320])
  test('catalog navigation and filtering ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 980 })
    await page.emulateMedia({ colorScheme: width === 390 ? 'dark' : 'light' })
    let entries = [...local, ...images]
    await openCatalog(page, () => ({
      applications: entries,
      isStale: false,
      fetchedAtUtc: '2026-12-15T19:00:00Z',
      expiresAtUtc: '2026-12-15T20:00:00Z',
    }))
    const cards = page.locator('.catalog-card')
    await expect(cards).toHaveCount(12)
    await expect(page.locator('.catalog-meta')).toContainText('有效期至')
    await expect(cards.nth(3).getByRole('button')).toBeDisabled()
    await page.screenshot({ path: test.info().outputPath('catalog.png') })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width + 1,
    )
    expect(
      await cards.evaluateAll((list) => list.every((el) => el.scrollWidth <= el.clientWidth + 1)),
    ).toBeTruthy()
    await page.locator('.catalog .btn-next').click()
    await expect(cards.last()).toContainText('Tool 20')
    await select(page, '按来源筛选', '轩辕')
    await expect(cards.first()).toContainText('Tool 1')
    await select(page, '按分类筛选', '网站与代理')
    await expect(cards).toHaveCount(10)
    await select(page, '按版本或标签筛选', 'latest')
    await page.getByRole('textbox', { name: '搜索应用' }).fill('LIBRARY/tool-20')
    await expect(cards).toHaveCount(1)
    await expect(cards).toContainText('Tool 20')
    await page.getByRole('button', { name: '清除筛选' }).click()
    await select(page, '按版本或标签筛选', '22')
    await expect(cards).toHaveCount(1)
    await expect(cards).toContainText('Node/Vue 示例')
    await page.getByRole('button', { name: '清除筛选' }).click()
    await page.locator('.catalog .btn-next').click()
    entries = local
    await page.locator('.page-heading').getByRole('button', { name: '刷新' }).click()
    await expect(cards).toHaveCount(4)
    await expect(cards.first()).toContainText('采购单生成器')
  })
for (const isFallback of [false, true])
  test('unavailable ranking with fallback=' + isFallback, async ({ page }) => {
    await openCatalog(page, () => ({
      applications: [
        ...local,
        ...images
          .slice(0, 6)
          .map((row) => ({ ...row, source: isFallback ? 'builtin' : 'xuanyuan' })),
      ],
      isStale: true,
      isFallback,
      fetchedAtUtc: isFallback ? null : '2026-12-15T19:00:00Z',
    }))
    await expect(page.locator('.catalog-meta')).toContainText(
      isFallback ? '还未获取轩辕榜单' : '上次保存的结果',
    )
    await expect(page.locator('.catalog-card').last()).toContainText(
      isFallback ? '内置推荐' : '轩辕',
    )
    await expect(page.locator('.catalog-card').first().getByRole('button')).toBeEnabled()
    await expect(page.getByText(/同步于/)).toHaveCount(isFallback ? 0 : 1)
  })
