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
      const url = new URL(route.request().url())
      if (url.pathname === '/api/v1/websites/runtime')
        return route.fulfill({
          json: { enabled: true, allocation: [{ address: '127.0.0.1', port: 8088 }] },
        })
      if (url.pathname === '/api/v1/websites' || url.pathname === '/api/v1/websites/certificates')
        return route.fulfill({ json: { items: [], nextAfter: null } })
      return route.fulfill({ json: configurationResponse(url.href) })
    })
    let release!: () => void
    const hold = new Promise<void>((resolve) => {
      release = resolve
    })
    let unavailable = true
    let interruptedScripts = 0
    const moduleUrl = /\/(src\/views\/WebsitesView\.vue|assets\/WebsitesView-[^/]+\.js)(\?.*)?$/
    await page.route(moduleUrl, async (route) => {
      if (route.request().resourceType() !== 'script' || !unavailable) return route.continue()
      interruptedScripts++
      if (!slow) return route.abort('failed')
      await hold
      await route.continue()
    })
    try {
      await page.goto('/websites', { waitUntil: 'commit' })
      const retry = page.getByRole('button', { name: '重新加载页面' })
      await expect(retry).toBeVisible({ timeout: 25000 })
      await expect(page.getByText(slow ? /可以继续等待/ : /页面加载失败/)).toBeVisible()
      expect(interruptedScripts).toBeGreaterThan(0)
      const loaded = page.waitForResponse(
        (response) =>
          moduleUrl.test(response.url()) &&
          response.request().resourceType() === 'script' &&
          response.ok(),
        { timeout: 12000 },
      )
      unavailable = false
      if (slow) {
        release()
        await loaded
      } else {
        // The old document disappears before the replacement module is ready.
        await Promise.all([
          loaded,
          page.waitForEvent('framenavigated', {
            predicate: (frame) =>
              frame === page.mainFrame() && new URL(frame.url()).pathname === '/websites',
            timeout: 12000,
          }),
          retry.click(),
        ])
      }
      await expect(page).toHaveURL(/\/websites$/)
      await expect(retry).toBeHidden()
      await expect(page.getByRole('button', { name: '创建静态网站', exact: true })).toBeVisible({
        timeout: 12000,
      })
      await expect(page.getByText('还没有保存的网站草稿')).toBeVisible()
      expect(writes).toEqual([])
    } finally {
      release()
    }
  })
}
