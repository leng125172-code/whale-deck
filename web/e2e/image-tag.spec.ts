import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const width of [320, 1440]) {
  test('添加本地标签 ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 860 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const version = 'sha256:' + '1'.repeat(64)
    const resourceId = 'image:' + version
    const jobs: unknown[] = []
    const plans: unknown[] = []
    await page.route('**/api/v1/**', (route) => {
      const req = route.request()
      const url = req.url()
      if (url.endsWith('/images'))
        return route.fulfill({
          json: [false, true].map((isProtected, index) => ({
            id: index ? resourceId.replaceAll('1', '2') : resourceId,
            name: index ? 'reserved' : 'sample',
            state: 'Unused',
            version,
            isProtected,
            attributes: { tags: 'sample:old' },
          })),
        })
      if (url.endsWith('/containers/image-tag/plan')) {
        if (req.postDataJSON().parameters.target === 'sample:old')
          return route.fulfill({ status: 409, json: { code: 'AGENT_PRECONDITION_FAILED' } })
        plans.push(req.postDataJSON())
        return route.fulfill({
          json: {
            planHash: 'preview-' + plans.length,
            expiresAtUtc: new Date(Date.now() + 60000).toISOString(),
            changes: ['添加 ' + req.postDataJSON().parameters.target],
            warnings: ['不会推送。'],
          },
        })
      }
      if (url.endsWith('/containers/image-tag')) {
        jobs.push(req.postDataJSON())
        return route.fulfill({ json: { id: 'tag-job' } })
      }
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/docker/images')
    const buttons = page.getByRole('button', { name: '添加标签' })
    await expect(buttons.last()).toBeDisabled()
    await buttons.first().click()
    const dialog = page.getByRole('dialog', { name: '添加本地标签' })
    const entry = dialog.getByRole('textbox')
    await entry.fill('sample:old')
    await dialog.getByText('检查标签').click()
    await expect(dialog.getByText('这个标签已被使用，请换一个版本号。')).toBeVisible()
    await expect(dialog.getByText('确认添加')).toHaveCount(0)
    await entry.fill('sample:v1')
    await dialog.getByText('检查标签').click()
    await expect(entry).toBeDisabled()
    await dialog.getByText('修改').click()
    await entry.fill('sample:v2')
    await dialog.getByText('检查标签').click()
    await expect(dialog.getByText('添加 sample:v2')).toBeVisible()
    expect(await dialog.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
    expect(jobs).toHaveLength(0)
    await dialog.getByText('确认添加').click()
    await expect(page.getByText(/已提交标签任务/)).toBeVisible()
    expect(plans).toEqual(
      ['sample:v1', 'sample:v2'].map((target) => ({ resourceId, parameters: { target } })),
    )
    expect(jobs).toEqual([
      expect.objectContaining({
        resourceId,
        parameters: { target: 'sample:v2' },
        planHash: 'preview-2',
        confirmed: true,
      }),
    ])
  })
}
