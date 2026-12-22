import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const width of [320, 1440]) {
  test('拉取镜像按回车只提交一次并显示任务入口 ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 840 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const id = '42b86986-7b50-45e5-a146-e29cde76197a'
    const image = 'docker.io/library/nginx:alpine'
    const imageId = 'sha256:' + 'a'.repeat(64)
    const invalid = 'team//nginx:alpine'
    const rejected: string[] = []
    const requests: unknown[] = []
    let release!: () => void
    const pending = new Promise<void>((resolve) => {
      release = resolve
    })
    await page.route('**/api/v1/**', async (route) => {
      const request = route.request()
      const url = request.url()
      if (url.endsWith('/images')) return route.fulfill({ json: [] })
      if (new URL(url).pathname.endsWith('/jobs')) return route.fulfill({ json: [] })
      if (url.endsWith('/jobs/' + id))
        return route.fulfill({
          json: {
            id,
            jobType: 'containers.pull',
            createdAtUtc: new Date().toISOString(),
            state: 'Succeeded',
            phase: 'Succeeded',
            progressPercent: 100,
            resultJson: JSON.stringify({ target: image, imageId }),
          },
        })
      if (url.endsWith('/jobs/' + id + '/events'))
        return route.fulfill({ contentType: 'text/event-stream', body: '' })
      if (url.endsWith('/containers/pull')) {
        if (request.postDataJSON().parameters.image === invalid) {
          rejected.push(invalid)
          return route.fulfill({ json: { code: 'VALIDATION_FAILED' }, status: 400 })
        }
        requests.push(request.postDataJSON())
        await pending
        return route.fulfill({ json: { id }, status: 202 })
      }
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/docker/images')
    await page.getByRole('button', { name: '拉取镜像', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '拉取 OCI 镜像' })
    const input = dialog.getByRole('textbox')
    await input.fill(invalid)
    await input.press('Enter')
    await expect(
      page.getByText('请检查镜像名称、标签或摘要，并确认仓库在允许列表中。'),
    ).toBeVisible()
    await expect(input).toHaveValue(invalid)
    await expect(input).toBeEnabled()
    await expect(page.getByRole('link', { name: '查看任务详情' })).toHaveCount(0)
    expect(rejected).toEqual([invalid])
    try {
      await input.fill(image)
      await input.press('Enter')
      await expect.poll(() => requests.length).toBeGreaterThan(0)
      await dialog.evaluate((el) => el.querySelector('form')!.requestSubmit())
    } finally {
      release()
    }
    await expect(dialog).toBeHidden()
    await expect(page.getByText('已提交拉取任务 · ' + image)).toBeVisible()
    await expect(page.getByRole('link', { name: '查看任务详情' })).toHaveAttribute(
      'href',
      '/jobs?jobId=' + id,
    )
    await page.getByRole('link', { name: '查看任务详情' }).click()
    await expect(page.getByText('已拉取 ' + image)).toBeVisible()
    await expect(page.getByText(imageId, { exact: true })).toBeVisible()
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
    ).toBeTruthy()
    expect(requests).toEqual([expect.objectContaining({ parameters: { image } })])
  })
}
