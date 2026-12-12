import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const width of [1440, 390])
  for (const colorScheme of ['light', 'dark'] as const)
    test(`${width}px ${colorScheme}: Chinese application confirmation and automatic restart readiness`, async ({
      page,
    }) => {
      const errors: string[] = []
      const submitted: Record<string, unknown>[] = []
      page.on('pageerror', (error) => errors.push(error.message))
      await page.setViewportSize({ width, height: 1000 })
      await page.emulateMedia({ colorScheme })
      await page.addInitScript(() =>
        sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
      )
      await page.route('**/api/v1/**', async (route) => {
        const request = route.request()
        const path = new URL(request.url()).pathname.replace('/api/v1/', '')
        if (path === 'applications/update/plan')
          return route.fulfill({
            json: {
              planHash: 'd'.repeat(64),
              expiresAtUtc: new Date(Date.now() + 60_000).toISOString(),
              changes: ['重新应用已安装的随包版本；使用本机固定镜像，不拉取或构建镜像'],
              warnings: ['保留当前配置和数据卷；启动失败时请显式修复'],
            },
          })
        if (request.method() === 'POST') {
          if (path !== 'applications/update')
            return route.fulfill({ status: 500, json: { title: 'Unexpected mutation' } })
          submitted.push(request.postDataJSON())
          return route.fulfill({ status: 202, json: { id: 'localized-update-job' } })
        }
        const response = configurationResponse(request.url())
        return route.fulfill({
          json:
            path === 'applications'
              ? (response as { type: string; state: string }[]).map((item) =>
                  item.type === 'ComposeApplication' ? { ...item, state: 'Restarting' } : item,
                )
              : response,
        })
      })
      await page.goto('/applications')
      const row = page.locator('.installed-row').filter({ hasText: 'demo' })
      await expect(row.locator('.el-tag').filter({ hasText: '自动重启，未就绪' })).toHaveClass(
        /el-tag--warning/,
      )
      await expect(row.getByRole('status')).toContainText('应用尚未就绪')
      await expect(row.getByText('已启动', { exact: true })).toHaveCount(0)
      await expect(page.locator('.installed-row').filter({ hasText: 'whaledeck' })).toContainText(
        '受保护',
      )
      await row.screenshot({
        path: `test-results/application-readiness-${width}-${colorScheme}.png`,
      })

      await row.getByRole('button', { name: '参数', exact: true }).click()
      const configuration = page.getByRole('dialog', { name: '应用参数', exact: true })
      await expect(
        configuration.locator('.el-select__placeholder').filter({ hasText: '请选择' }).first(),
      ).toBeVisible()
      await configuration.getByRole('button', { name: '取消', exact: true }).click()

      const confirm = page.getByRole('dialog', { name: '应用操作确认', exact: true })
      for (const accept of [false, true]) {
        await row.getByRole('button', { name: '更多', exact: true }).click()
        await page.getByRole('menuitem', { name: '更新', exact: true }).click()
        await expect(confirm).toContainText('保留当前配置和数据卷')
        await expect(confirm.getByRole('button', { name: '取消', exact: true })).toBeVisible()
        await expect(confirm.getByRole('button', { name: '确定', exact: true })).toBeVisible()
        expect(submitted).toHaveLength(0)
        expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
          width + 1,
        )
        if (!accept)
          await confirm.screenshot({
            path: `test-results/application-chinese-confirm-${width}-${colorScheme}.png`,
          })
        await confirm.getByRole('button', { name: accept ? '确定' : '取消', exact: true }).click()
        await expect(confirm).not.toBeVisible()
        if (!accept) expect(submitted).toHaveLength(0)
      }
      await expect(page.getByText('任务已提交：localized-update-job')).toBeVisible()
      expect(submitted).toHaveLength(1)
      expect(submitted[0]).toMatchObject({
        parameters: { slug: 'demo', deleteVolumes: 'false' },
        confirmed: true,
        planHash: 'd'.repeat(64),
      })
      expect(errors).toEqual([])
    })
