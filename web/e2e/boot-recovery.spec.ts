import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const slow of [false, true]) {
  test('网站入口加载' + (slow ? '缓慢时可以继续等待' : '失败后可以手动重载'), async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 760 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const writes: string[] = []
    await page.route('**/api/v1/**', (route) => {
      if (route.request().method() !== 'GET') writes.push(route.request().method())
      return route.fulfill({ json: configurationResponse(route.request().url()) })
    })
    let release!: () => void
    const hold = new Promise<void>((resolve) => {
      release = resolve
    })
    let unavailable = true
    await page.route(
      /\/(src\/views\/WebsitesView\.vue|assets\/WebsitesView-[^/]+\.js)(\?.*)?$/,
      async (route) => {
        if (route.request().resourceType() !== 'script' || !unavailable) return route.continue()
        if (!slow) return route.abort('failed')
        await hold
        await route.continue()
      },
    )
    try {
      await page.goto('/websites', { waitUntil: 'commit' })
      const retry = page.getByRole('button', { name: '重新加载页面' })
      await expect(retry).toBeVisible({ timeout: 25000 })
      await expect(page.getByText(slow ? /可以继续等待/ : /页面加载失败/)).toBeVisible()
      unavailable = false
      if (slow) release()
      else await retry.click()
      await expect(retry).toBeHidden()
      await expect(page.getByRole('button', { name: '创建静态网站', exact: true })).toBeVisible({
        timeout: 12000,
      })
      expect(writes).toEqual([])
    } finally {
      release()
    }
  })
}
