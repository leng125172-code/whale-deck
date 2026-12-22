import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const width of [320, 1440]) {
  test('按闲置时间查看构建缓存 ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 850 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const calls: string[] = []
    await page.route('**/api/v1/**', (route) => {
      const url = route.request().url()
      if (url.endsWith('/images')) return route.fulfill({ json: [] })
      if (url.endsWith('/images/build-cache')) {
        calls.push(route.request().method())
        if (calls.length === 1) return route.fulfill({ json: [{ state: 'Running' }] })
        if (calls.length > 2)
          return route.fulfill({ json: [{ name: 'summary', state: 'Unavailable' }] })
        return route.fulfill({
          json: [
            {
              name: 'build-cache',
              state: 'Complete',
              attributes: {
                count: '9',
                sizeBytes: '10485760',
                activeCount: '1',
                sharedBytes: '1048576',
                reclaimableBytes: '4194304',
                idle7Count: '3',
                idle7Bytes: '2097152',
                idle30Count: '1',
                idle30Bytes: '1024',
                sampledAt: '2026-12-22T00:00:00Z',
              },
            },
          ],
        })
      }
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/docker/images')
    const panel = page.getByRole('region', { name: '构建缓存' })
    await expect(panel).toBeVisible()
    expect(calls).toHaveLength(0)
    await panel.getByRole('button', { name: '查看占用' }).click()
    await expect(panel).toContainText('3 项，合计 2.0 MiB', { timeout: 12000 })
    await expect(panel).toContainText('使用中 1 项')
    await expect(panel).toContainText('其中共享 1.0 MiB')
    await panel.locator('.el-select__wrapper').click()
    await page.getByRole('option', { name: '30 天' }).click()
    await expect(panel).toContainText('1 项，合计 1.0 KiB')
    expect(
      await panel.evaluate(
        (el) =>
          el.scrollWidth <= el.clientWidth + 1 &&
          el.getBoundingClientRect().right <= innerWidth + 1,
      ),
    ).toBe(true)
    expect(calls).toEqual(['GET', 'GET'])
    await panel.getByRole('button', { name: '查看占用' }).click()
    await expect(panel.locator('.el-alert')).toBeVisible()
    await expect(panel).not.toContainText('1.0 KiB')
  })
}
