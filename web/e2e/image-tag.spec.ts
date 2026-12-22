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
        return route.fulfill({ json: { id: '93bf9e40-93fa-477c-87ac-7060cd743cd1' } })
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
    await expect(page.getByRole('link', { name: '查看任务详情' })).toHaveAttribute(
      'href',
      /jobId=93bf9e40-93fa-477c-87ac-7060cd743cd1$/,
    )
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
  test('推送镜像 ' + width, async ({ page }) => {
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
            attributes: { tags: 'ghcr.io/team/demo:v1,ghcr.io/team/demo:v2' },
          })),
        })
      if (url.endsWith('/containers/image-push/plan')) {
        if (req.postDataJSON().parameters.target === 'ghcr.io/team/demo:v1')
          return route.fulfill({ status: 400, json: { code: 'AGENT_INVALID_ARGUMENT' } })
        plans.push(req.postDataJSON())
        return route.fulfill({
          json: {
            planHash: 'preview-' + plans.length,
            expiresAtUtc: new Date(Date.now() + 60000).toISOString(),
            changes: ['推送到 ' + req.postDataJSON().parameters.target],
            warnings: ['远端同名标签可能被覆盖。'],
          },
        })
      }
      if (url.endsWith('/containers/image-push')) {
        jobs.push(req.postDataJSON())
        return route.fulfill({ json: { id: '93bf9e40-93fa-477c-87ac-7060cd743cd2' } })
      }
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/docker/images')
    const buttons = page.getByRole('button', { name: '推送', exact: true })
    await expect(buttons.last()).toBeDisabled()
    await buttons.first().click()
    const dialog = page.getByRole('dialog', { name: '推送镜像' })
    await dialog.getByText('检查推送目标').click()
    await expect(dialog.getByText(/没有可用的推送配置/)).toBeVisible()
    await expect(dialog.getByText('确认推送')).toHaveCount(0)
    await dialog.locator('.el-select__wrapper').click()
    await page.getByRole('option', { name: 'ghcr.io/team/demo:v2' }).click()
    await dialog.getByText('检查推送目标').click()
    await expect(dialog.getByText('推送到 ghcr.io/team/demo:v2')).toBeVisible()
    await expect(dialog.getByText('远端同名标签可能被覆盖。')).toBeVisible()
    expect(await dialog.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
    expect(jobs).toHaveLength(0)
    await dialog.getByText('确认推送').click()
    await expect(page.getByText(/已提交推送任务/)).toBeVisible()
    await expect(page.getByRole('link', { name: '查看任务详情' })).toHaveAttribute(
      'href',
      /jobId=93bf9e40-93fa-477c-87ac-7060cd743cd2$/,
    )
    expect(jobs).toEqual([
      expect.objectContaining({
        resourceId,
        parameters: { target: 'ghcr.io/team/demo:v2' },
        planHash: 'preview-1',
        confirmed: true,
      }),
    ])
  })
}

for (const width of [320, 1440]) {
  test('构建本地镜像 ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 860 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    const hash = 'a'.repeat(64)
    const id = 'build:demo:' + hash
    const target = 'team/demo:v1'
    const jobId = '93bf9e40-93fa-477c-87ac-7060cd743cd4'
    const jobs: unknown[] = []
    let configured = false
    await page.route('**/api/v1/**', (route) => {
      const req = route.request()
      const url = req.url()
      if (url.endsWith('/images')) return route.fulfill({ json: [] })
      if (url.endsWith('/jobs')) return route.fulfill({ json: [] })
      if (url.endsWith('/jobs/' + jobId))
        return route.fulfill({
          json: {
            id: jobId,
            jobType: 'containers.image-build',
            createdAtUtc: new Date().toISOString(),
            state: 'Running',
            phase: 'BuildStep:RUN:2/2',
            progressPercent: 30,
          },
        })
      if (url.endsWith('/jobs/' + jobId + '/events'))
        return route.fulfill({ contentType: 'text/event-stream', body: '' })
      if (url.endsWith('/images/builds'))
        return route.fulfill({
          json: configured ? [{ id, name: 'demo', version: hash, attributes: {} }] : [],
        })
      if (url.endsWith('/containers/image-build/plan')) {
        const input = req.postDataJSON()
        if (input.parameters.target === 'demo:used')
          return route.fulfill({ status: 409, json: { code: 'AGENT_PRECONDITION_FAILED' } })
        expect(input).toEqual({ resourceId: id, parameters: { target } })
        return route.fulfill({
          json: {
            planHash: 'build-approved',
            expiresAtUtc: new Date(Date.now() + 60000).toISOString(),
            changes: ['构建 ' + target + ' ' + hash],
            warnings: ['请核对构建包'],
          },
        })
      }
      if (url.endsWith('/containers/image-build')) {
        jobs.push(req.postDataJSON())
        return route.fulfill({ json: { id: jobId } })
      }
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/docker/images')
    const open = page.getByRole('button', { name: '构建镜像', exact: true })
    await open.click()
    const dialog = page.getByRole('dialog', { name: '构建镜像' })
    await expect(dialog.getByText(/没有可用的构建包/)).toBeVisible()
    await dialog.getByRole('button', { name: '关闭', exact: true }).click()
    configured = true
    await open.click()
    const field = dialog.getByPlaceholder('例如 team/site:1.0')
    await field.fill('demo:used')
    await dialog.getByText('检查构建包').click()
    await expect(dialog.getByText(/本地已有这个标签/)).toBeVisible()
    await field.fill(target)
    await dialog.getByText('检查构建包').click()
    await expect(dialog.getByText('请核对构建包')).toBeVisible()
    await expect(field).toBeDisabled()
    expect(await dialog.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBeTruthy()
    expect(jobs).toHaveLength(0)
    await dialog.getByText('确认构建').click()
    await expect(page.getByText('已提交构建任务 · ' + target)).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    await page.getByRole('link', { name: '查看任务详情' }).click()
    await expect(page).toHaveURL(new RegExp('/jobs\\?jobId=' + jobId + '$'))
    await expect(page.locator('.el-drawer').getByText('当前阶段第 2/2 步 · RUN')).toBeVisible()
    expect(jobs).toEqual([
      expect.objectContaining({
        resourceId: id,
        parameters: { target },
        confirmed: true,
        planHash: 'build-approved',
      }),
    ])
  })
}
