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
    const pulls: unknown[] = []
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
        const status = ['Changed', 'Current', 'NoBaseline', 'Current', 'Changed', 'Changed'][
          requests.length - 1
        ]
        return route.fulfill({
          json: {
            status,
            localDigests: status === 'NoBaseline' ? [] : [local],
            remoteDigest: requests.length === 2 ? local : remote,
          },
        })
      }
      if (url.endsWith('/containers/pull')) {
        pulls.push(req.postDataJSON().parameters)
        return route.fulfill({ status: 202, json: { id: '42b86986-7b50-45e5-a146-e29cde76197a' } })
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
    const review = dialog.getByRole('button', { name: '按摘要拉取' })
    await expect(review).toBeVisible()
    await dialog.locator('.el-select__wrapper').click()
    await page.getByRole('option', { name: 'demo:release' }).click()
    await expect(review).toHaveCount(0)
    await expect(dialog.getByText(remote)).toHaveCount(0)
    await dialog.getByText('开始检查').click()
    await expect(dialog.getByText('本地摘要与仓库一致。')).toBeVisible()
    await expect(review).toHaveCount(0)
    await dialog.getByText('重新检查').click()
    await expect(dialog.getByText(/本地没有这个仓库/)).toBeVisible()
    await expect(review).toHaveCount(0)
    await dialog.getByText('重新检查').click()
    await expect(dialog.getByText(/未能获取仓库摘要/)).toBeVisible()
    await expect(review).toHaveCount(0)
    expect(requests).toEqual(
      ['demo:old', 'demo:release', 'demo:release', 'demo:release'].map((reference) => ({
        resourceId,
        reference,
      })),
    )
    const confirm = page.getByRole('dialog', { name: '拉取 OCI 镜像' })
    await dialog.getByText('重新检查').click()
    await review.click()
    await expect(confirm.locator('code')).toHaveText('demo@' + remote)
    expect(await confirm.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
    await confirm.getByText('取消').click()
    await page.getByRole('button', { name: '拉取镜像', exact: true }).click()
    await expect(confirm.getByRole('textbox')).toHaveValue('')
    await confirm.getByText('取消').click()
    await page.getByRole('button', { name: '检查更新' }).click()
    await dialog.getByText('开始检查').click()
    await review.click()
    expect(pulls).toEqual([])
    await confirm.getByText('提交拉取').click()
    await expect(page.getByText('已提交拉取任务 · demo@' + remote)).toBeVisible()
    expect(pulls).toEqual([{ image: 'demo@' + remote }])
  })
}

for (const width of [320, 1440]) {
  test('从本地详情查看第 21 个标签和停止的容器 ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 860 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const imageId = 'sha256:' + 'a'.repeat(64)
    const id = 'image:' + imageId
    const tags = Array.from({ length: 21 }, (_, i) => 'ghcr.io/team/demo:v' + (i + 1))
    const digest = 'ghcr.io/team/demo@sha256:' + 'c'.repeat(64)
    const warnings: string[] = []
    page.on('console', (message) => {
      if (message.text().includes('Failed to resolve component')) warnings.push(message.text())
    })
    let calls = 0
    await page.route('**/api/v1/**', (route) => {
      const url = new URL(route.request().url())
      if (url.pathname.endsWith('/images'))
        return route.fulfill({
          json: [
            {
              id,
              name: tags[0],
              version: imageId,
              state: 'InUse',
              isProtected: false,
              attributes: {
                tags: tags.slice(0, 20).join(','),
                moreTags: 'true',
                containerCount: '1',
              },
            },
          ],
        })
      if (url.pathname.endsWith('/images/details')) {
        expect(url.searchParams.get('resourceId')).toBe(id)
        calls++
        return route.fulfill({
          json: {
            imageId: calls === 1 ? imageId : 'wrong',
            tags,
            repoDigests: [digest],
            operatingSystem: 'linux',
            architecture: 'amd64',
            containers: [
              { id: 'b'.repeat(64), name: 'demo-stopped', state: 'exited', isProtected: false },
            ],
          },
        })
      }
      return route.fulfill({ json: configurationResponse(url.href) })
    })
    await page.goto('/docker/images')
    const open = page.getByRole('button', { name: '镜像详情' })
    await expect(open).toBeVisible()
    expect(calls).toBe(0)
    await open.click()
    const dialog = page.getByRole('dialog', { name: '镜像详情' })
    await expect(dialog.getByText(digest)).toBeVisible()
    await expect(dialog.getByText('demo-stopped')).toBeVisible()
    await expect(dialog.locator('.reference')).toContainText('已停止')
    await expect(dialog.getByText(tags[20]!, { exact: true })).toBeVisible()
    expect(await dialog.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
    await dialog.getByRole('button', { name: '推送' }).click()
    const push = page.getByRole('dialog', { name: '推送镜像' })
    await push.locator('.el-select__wrapper').click()
    await page.getByRole('option', { name: tags[20], exact: true }).click()
    await expect(push.locator('code').last()).toHaveText(tags[20]!)
    await push.getByText('取消').click()
    await open.click()
    await expect(dialog.getByText(/无法读取这个镜像/)).toBeVisible()
    await expect(dialog.getByText(digest)).toHaveCount(0)
    await expect(dialog.getByRole('button', { name: '推送' })).toHaveCount(0)
    expect(warnings).toEqual([])
  })
}

test('保护镜像和格式错误的摘要不能直接拉取', async ({ page }) => {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  const digest = 'sha256:' + 'a'.repeat(64)
  const rows = [true, false].map((isProtected, i) => ({
    id: 'image:sha256:' + String(i).repeat(64),
    version: 'sha256:' + String(i).repeat(64),
    name: 'sample' + i,
    state: 'Unused',
    isProtected,
    attributes: { tags: 'sample' + i + ':latest' },
  }))
  await page.route('**/api/v1/**', (route) => {
    const url = route.request().url()
    if (url.endsWith('/images')) return route.fulfill({ json: rows })
    if (url.endsWith('/images/check-update')) {
      const protectedRow = route.request().postDataJSON().resourceId === rows[0]!.id
      return route.fulfill({
        json: {
          status: 'Changed',
          localDigests: ['sha256:' + 'b'.repeat(64)],
          remoteDigest: protectedRow ? digest : [digest],
        },
      })
    }
    return route.fulfill({ json: configurationResponse(url) })
  })
  await page.goto('/docker/images')
  for (const [index, message] of [/摘要已变化/, /未能获取仓库摘要/].entries()) {
    await page.getByRole('button', { name: '检查更新' }).nth(index).click()
    const dialog = page.getByRole('dialog', { name: '检查镜像更新' })
    await dialog.getByText('开始检查').click()
    await expect(dialog.getByText(message)).toBeVisible()
    await expect(dialog.getByText('按摘要拉取')).toHaveCount(0)
    await dialog.getByText('关闭', { exact: true }).click()
  }
})
