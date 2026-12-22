import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const scenario of ['confirm', 'desktop', 'expired', 'empty', 'invalid', 'duplicate']) {
  test('清理悬空镜像 ' + scenario, async ({ page }) => {
    await page.setViewportSize({ width: scenario === 'desktop' ? 1440 : 320, height: 800 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const id = 'sha256:' + 'a'.repeat(64)
    const options = { resourceId: null, parameters: { images: 'true', volumes: 'false' } }
    const reasons =
      '保留 4 个（内置应用需要 1 个，标记保留 1 个，容器引用 1 个，带标签或仓库摘要 1 个）。'
    const jobs: unknown[] = []
    const previews: unknown[] = []
    await page.route('**/api/v1/**', (route) => {
      const request = route.request()
      const url = request.url()
      if (url.endsWith('/images')) return route.fulfill({ json: [] })
      if (url.endsWith('/containers/prune/plan')) {
        previews.push(request.postDataJSON())
        return route.fulfill({
          json: {
            planHash: 'plan-' + previews.length,
            expiresAtUtc: new Date(
              Date.now() + (scenario === 'expired' ? -60000 : 60000),
            ).toISOString(),
            changes: [
              '预计最多回收 42 B',
              ...(scenario === 'empty' ? [] : [scenario === 'invalid' ? 'bad' : id]),
              ...(scenario === 'duplicate' ? [id] : []),
            ],
            warnings: [reasons + '不清理数据卷和构建缓存，也不递归删除父镜像。'],
          },
        })
      }
      if (url.endsWith('/containers/prune')) {
        jobs.push(request.postDataJSON())
        return route.fulfill({ json: { id: 'bcdf0940-e3b0-4754-8f17-fbb37f129721' } })
      }
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/docker/images')
    const open = page.getByRole('button', { name: '清理悬空镜像' })
    const dialog = page.getByRole('dialog', { name: '清理悬空镜像' })
    const confirm = dialog.getByRole('button', { name: '确认清理' })
    await open.click()
    if (!['invalid', 'duplicate'].includes(scenario))
      await expect(dialog.getByText(reasons, { exact: false })).toBeVisible()
    if (scenario === 'invalid' || scenario === 'duplicate') {
      await expect(page.getByText('清理清单不完整，请重新检查。')).toBeVisible()
      await expect(dialog).toHaveCount(0)
    } else if (scenario === 'empty') {
      await expect(dialog.getByText('没有可清理的悬空镜像。')).toBeVisible()
      await expect(confirm).toHaveCount(0)
    } else {
      await expect(dialog.getByText(id)).toBeVisible()
      expect(await dialog.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
      await dialog.getByRole('button', { name: '关闭', exact: true }).last().click()
      await expect(dialog).toBeHidden()
      expect(jobs).toHaveLength(0)
      await open.click()
      await confirm.click()
      if (scenario === 'expired')
        await expect(page.getByText('清单已过期，请重新检查。')).toBeVisible()
      else {
        await expect(page.getByText(/清理任务已提交/)).toBeVisible()
        const link = page.getByRole('link', { name: '查看任务详情' })
        await expect(link).toHaveAttribute(
          'href',
          '/jobs?jobId=bcdf0940-e3b0-4754-8f17-fbb37f129721',
        )
        await page.locator('.image-job').getByText('收起').click()
        await expect(link).toHaveCount(0)
      }
    }
    expect(previews[0]).toEqual(options)
    expect(jobs).toEqual(
      scenario === 'confirm' || scenario === 'desktop'
        ? [expect.objectContaining({ ...options, confirmed: true, planHash: 'plan-2' })]
        : [],
    )
  })
}
