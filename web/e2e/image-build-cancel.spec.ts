import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const [width, colorScheme] of [
  [320, 'light'],
  [1440, 'dark'],
] as const) {
  test('镜像构建取消等待主机回执 ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 840 })
    await page.emulateMedia({ colorScheme })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const id = '1f540830-55e0-4529-8db4-407df3bd7cc0'
    const createdAtUtc = new Date().toISOString()
    const job = {
      id,
      createdAtUtc,
      jobType: 'containers.image-build',
      state: 'Running',
      phase: 'BuildStep:RUN:2/2',
      progressPercent: 30,
      resultJson: null,
      errorCode: null,
      completedAtUtc: null as string | null,
    }
    const errors: string[] = []
    page.on('pageerror', (error) => errors.push(error.message))
    const requests: string[] = []
    let finish!: () => void
    const hostConfirmation = new Promise<void>((resolve) => {
      finish = resolve
    })
    await page.route('**/api/v1/**', async (route) => {
      const request = route.request()
      const path = new URL(request.url()).pathname.slice('/api/v1/'.length)
      if (request.method() === 'POST') {
        requests.push(path)
        if (
          path !== 'jobs/' + id + '/cancel' ||
          request.headers()['x-csrf-token'] !== 'synthetic-csrf'
        )
          return route.fulfill({ status: 403 })
        job.state = 'CancelRequested'
        return route.fulfill({ status: 202, body: '' })
      }
      if (path === 'jobs') return route.fulfill({ json: [job] })
      if (path === 'jobs/' + id) return route.fulfill({ json: job })
      if (path === 'jobs/' + id + '/events') {
        await hostConfirmation
        job.state = 'Canceled'
        job.phase = 'Canceled'
        job.completedAtUtc = new Date().toISOString()
        const event = {
          sequence: 1,
          state: job.state,
          phase: job.phase,
          progressPercent: 30,
          messageCode: 'JOB_CANCELED',
          occurredAtUtc: job.completedAtUtc,
        }
        return route.fulfill({
          contentType: 'text/event-stream',
          body: 'id: 1\nevent: progress\ndata: ' + JSON.stringify(event) + '\n\n',
        })
      }
      return route.fulfill({ json: configurationResponse(request.url()) })
    })
    try {
      await page.goto('/jobs')
      await page.getByRole('button', { name: '详情', exact: true }).click()
      const drawer = page.locator('.el-drawer')
      await expect(drawer.getByText('当前阶段第 2/2 步 · RUN', { exact: true })).toBeVisible()
      const cancel = drawer.getByRole('button', { name: '取消任务', exact: true })
      await cancel.click()
      await page.getByRole('button', { name: '继续执行', exact: true }).click()
      await expect(cancel).toBeEnabled()
      expect(requests).toEqual([])
      await cancel.click()
      await page.getByRole('button', { name: '请求取消', exact: true }).click()
      await expect(drawer.getByText('已请求停止构建，正在等待主机确认。')).toBeVisible()
      await expect(cancel).toHaveCount(0)
      finish()
      await expect(drawer.getByText(/构建已取消/)).toBeVisible()
      await expect(cancel).toHaveCount(0)
      expect(errors).toEqual([])
      expect(requests).toEqual(['jobs/' + id + '/cancel'])
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
        true,
      )
    } finally {
      finish()
    }
  })
}
