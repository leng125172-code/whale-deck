import { test, expect } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const width of [320, 1440]) {
  test('按标签检查仓库摘要 ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 840 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const version = 'sha256:' + '1'.repeat(64)
    const resourceId = 'image:' + version
    const local = 'sha256:' + '2'.repeat(64)
    const remote = 'sha256:' + '3'.repeat(64)
    const requests: unknown[] = []
    await page.route('**/api/v1/**', (route) => {
      const req = route.request()
      const url = req.url()
      if (url.endsWith('/images'))
        return route.fulfill({
          json: [
            {
              id: resourceId,
              version,
              name: 'demo',
              state: 'Unused',
              isProtected: false,
              attributes: { tags: 'demo:old,demo:release' },
            },
          ],
        })
      if (url.endsWith('/images/check-update')) {
        requests.push(req.postDataJSON())
        const status = ['Changed', 'Current', 'NoBaseline', 'Current'][requests.length - 1]
        return route.fulfill({
          json: {
            status,
            localDigests: status === 'NoBaseline' ? [] : [local],
            remoteDigest: requests.length === 2 ? local : remote,
          },
        })
      }
      if (url.includes('/containers/')) requests.push(url)
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/docker/images')
    await page.getByRole('button', { name: '检查更新' }).click()
    const dialog = page.getByRole('dialog', { name: '检查镜像更新' })
    expect(requests).toHaveLength(0)
    await dialog.getByText('开始检查').click()
    await expect(dialog.getByText('仓库中该标签的摘要已变化。本地镜像未更新。')).toBeVisible()
    await expect(dialog.getByText(remote)).toBeVisible()
    expect(await dialog.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
    await dialog.locator('.el-select__wrapper').click()
    await page.getByRole('option', { name: 'demo:release' }).click()
    await expect(dialog.getByText(remote)).toHaveCount(0)
    await dialog.getByText('开始检查').click()
    await expect(dialog.getByText('本地摘要与仓库一致。')).toBeVisible()
    await dialog.getByText('重新检查').click()
    await expect(dialog.getByText(/本地没有这个仓库/)).toBeVisible()
    await dialog.getByText('重新检查').click()
    await expect(dialog.getByText(/未能获取仓库摘要/)).toBeVisible()
    expect(requests).toEqual(
      ['demo:old', 'demo:release', 'demo:release', 'demo:release'].map((reference) => ({
        resourceId,
        reference,
      })),
    )
  })
}
