import { expect, test, type Page } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

const siteId = '11111111-1111-4111-8111-111111111111'
const planId = '22222222-2222-4222-8222-222222222222'
const listener = { address: '127.0.0.1', port: 8088 }
const draft = {
  siteId,
  displayName: '白色小站',
  contentRootId: 'site-content',
  routing: {
    id: siteId,
    listeners: [listener],
    hostnames: ['xn--fsqu00a.xn--0zwm56d'],
    isDefault: false,
  },
  version: 3,
  catalogRevision: 8,
  state: 'Draft',
  createdAtUtc: '2026-12-13T00:00:00Z',
  updatedAtUtc: '2026-12-13T00:00:00Z',
}
const operation = {
  id: planId,
  siteId,
  action: 'Publish',
  state: 'Queued',
  version: 1,
  expectedPublishedVersion: 2,
  expectedHostVersion: 4,
  resultCode: null,
  replayed: false,
}
async function fixture(
  page: Page,
  options: {
    offline?: boolean
    lost?: boolean
    disabled?: boolean
    reader?: boolean
    noContentAccess?: boolean
  } = {},
) {
  const mutations: { path: string; body: Record<string, unknown>; key: string | undefined }[] = []
  let resolveCount = 0
  let canceled = false
  let saved: typeof draft | null = null
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname.replace('/api/v1/', '')
    if (path === 'auth/me' && options.reader)
      return route.fulfill({
        json: {
          subject: 'reader',
          name: 'Reader',
          groups: [],
          isAdministrator: false,
          permissionExpiresAtUtc: new Date(Date.now() + 60000).toISOString(),
        },
      })
    if (path === 'websites/runtime')
      return options.offline
        ? route.fulfill({
            status: 503,
            json: { title: '网站运行环境暂不可用', code: 'WEBSITE_RUNTIME_UNAVAILABLE' },
          })
        : route.fulfill({
            json: { enabled: !options.disabled, allocation: options.disabled ? [] : [listener] },
          })
    if (request.method() === 'GET') {
      if (path === 'websites')
        return route.fulfill({ json: { items: saved ? [saved, draft] : [draft], nextAfter: null } })
      if (saved && path === `websites/${saved.siteId}`)
        return route.fulfill({
          json: {
            draft: saved,
            publishedDraft: null,
            publishedVersion: 0,
            hostVersion: 4,
            hostBusy: false,
            activePublication: null,
            latestPublication: null,
          },
        })
      if (path === `websites/${siteId}`)
        return route.fulfill({
          json: {
            draft,
            publishedDraft: { ...draft, displayName: '上次发布的小站', version: 1 },
            publishedVersion: 2,
            hostVersion: 4,
            hostBusy: false,
            activePublication: null,
            latestPublication: null,
          },
        })
      if (path === `websites/publications/${planId}`)
        return route.fulfill({
          json: {
            ...operation,
            state: canceled ? 'Cancelled' : 'Queued',
            version: canceled ? 2 : 1,
          },
        })
      if (path === 'files/roots')
        return route.fulfill({
          json: options.noContentAccess
            ? []
            : [{ id: 'site-content', name: '网站内容', actions: ['files-list', 'files-mkdir'] }],
        })
      return route.fulfill({ json: configurationResponse(request.url()) ?? [] })
    }
    mutations.push({
      path,
      body: request.postDataJSON(),
      key: request.headers()['idempotency-key'],
    })
    if (path.endsWith('/draft') && request.method() === 'PUT') {
      const input = request.postDataJSON()
      const id = path.split('/')[1]!
      saved = {
        ...draft,
        siteId: id,
        displayName: input.displayName,
        routing: {
          id,
          listeners: input.listeners,
          hostnames: input.hostnames,
          isDefault: input.isDefault,
        },
        version: 1,
      }
      return route.fulfill({ json: { draft: saved, revisionId: planId, replayed: false } })
    }
    if (path.endsWith('/publication-plans'))
      return route.fulfill({
        json: {
          id: planId,
          siteId,
          action: request.postDataJSON().action,
          draftVersion: 3,
          publishedVersion: 2,
          hostVersion: 4,
          state: 'Ready',
          expiresAtUtc: new Date(Date.now() + 60000).toISOString(),
          confirmation: 'synthetic-confirmation-never-in-storage',
          notice: '发布将替换本机网站配置，其他网站保留。结果未知时不会自动重做。',
        },
      })
    if (path.endsWith('/confirm'))
      return options.lost ? route.abort('failed') : route.fulfill({ status: 202, json: operation })
    if (path.endsWith('/resolve'))
      return route.fulfill({
        json:
          ++resolveCount === 1
            ? { state: 'Ready', publication: null }
            : { state: 'Registered', publication: operation },
      })
    if (path.endsWith('/cancel')) {
      canceled = true
      return route.fulfill({ status: 202, json: { ...operation, state: 'Cancelled', version: 2 } })
    }
    return route.fulfill({ status: 400, json: { title: 'Unexpected mutation' } })
  })
  return mutations
}

for (const width of [1440, 390])
  for (const colorScheme of ['light', 'dark'] as const)
    test(`${width}px ${colorScheme}: website draft, frozen preview and dedicated queued cancellation`, async ({
      page,
    }, info) => {
      await page.setViewportSize({ width, height: 1000 })
      await page.emulateMedia({ colorScheme })
      const errors: string[] = []
      page.on('pageerror', (error) => errors.push(error.message))
      const submitted = await fixture(page)
      await page.goto('/websites')
      await expect(page.getByRole('heading', { name: '网站', exact: true })).toBeVisible()
      await page.getByRole('button', { name: '查看', exact: true }).click()
      const detail = page.getByRole('region', { name: '网站详情' })
      await expect(detail).toContainText('当前草稿 · v3')
      await expect(detail).toContainText('上次发布的小站 · 草稿 v1')
      await expect(detail).toContainText('11111111111141118111111111111111/public')
      await detail.getByRole('button', { name: '预览发布', exact: true }).click()
      const approval = page.getByRole('region', { name: '发布确认' })
      await expect(approval).toContainText('主机发布版本 4')
      await expect(approval.getByRole('button', { name: '确认执行' })).toBeDisabled()
      expect(submitted).toHaveLength(1)
      await expect(page.getByRole('button', { name: '创建静态网站' })).toBeDisabled()
      await expect(page.getByRole('button', { name: '编辑草稿', exact: true })).toBeDisabled()
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
        width + 1,
      )
      await approval.screenshot({ path: info.outputPath('website-confirmation.png') })
      await approval.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
      await approval.getByRole('button', { name: '确认执行' }).click()
      const task = page.getByRole('region', { name: '发布任务' })
      await expect(task).toContainText('等待执行')
      expect(submitted.filter((item) => item.path.endsWith('/confirm'))).toEqual([
        {
          path: `websites/publication-plans/${planId}/confirm`,
          key: planId,
          body: { confirmed: true, confirmation: 'synthetic-confirmation-never-in-storage' },
        },
      ])
      expect(
        await page.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage })),
      ).not.toContain('synthetic-confirmation')
      await task.getByRole('button', { name: '取消尚未执行的任务' }).click()
      await expect(task).toContainText('已取消')
      expect(submitted.at(-1)).toEqual({
        path: `websites/publications/${planId}/cancel`,
        key: planId,
        body: { expectedVersion: 1 },
      })
      expect(submitted.some((item) => item.path.startsWith('jobs/'))).toBe(false)
      await task.screenshot({ path: info.outputPath('website-task.png') })
      expect(errors).toEqual([])
    })

test('lost confirmation queries the original registration without a second confirmation', async ({
  page,
}) => {
  const submitted = await fixture(page, { lost: true })
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).click()
  await page.getByRole('button', { name: '预览发布', exact: true }).click()
  const approval = page.getByRole('region', { name: '发布确认' })
  await approval.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
  await approval.getByRole('button', { name: '确认执行' }).click()
  await expect(approval).toContainText('原确认尚未结算')
  await expect(approval.getByRole('button', { name: '关闭预览' })).toHaveCount(0)
  await approval.getByRole('button', { name: '查询原登记' }).click()
  await expect(approval).toContainText('原确认尚未结算')
  await expect(approval.getByRole('button', { name: '确认执行' })).toHaveCount(0)
  await approval.getByRole('button', { name: '查询原登记' }).click()
  await expect(page.getByRole('region', { name: '发布任务' })).toContainText(planId)
  expect(submitted.filter((item) => item.path.endsWith('/confirm'))).toHaveLength(1)
  expect(
    submitted.filter((item) => item.path.endsWith('/resolve')).map((item) => item.key),
  ).toEqual([planId, planId])
})

for (const options of [{ offline: true }, { disabled: true }])
  test(`${JSON.stringify(options)}: history remains readable while new writes are disabled`, async ({
    page,
  }) => {
    const submitted = await fixture(page, options)
    await page.goto('/websites')
    await expect(page.getByRole('button', { name: '创建静态网站' })).toBeDisabled()
    await page.getByRole('button', { name: '查看', exact: true }).click()
    await expect(page.getByRole('region', { name: '网站详情' })).toContainText('上次发布的小站')
    await expect(page.getByRole('button', { name: '预览发布', exact: true })).toBeDisabled()
    expect(submitted).toEqual([])
  })

test('ordinary production identity cannot enter the administrator website route', async ({
  page,
}) => {
  test.skip(
    !process.env.WHALEDECK_PRODUCTION_PREVIEW_URL,
    'requires the production BFF identity fixture',
  )
  const submitted = await fixture(page, { reader: true })
  await page.goto('/websites')
  await expect(page).toHaveURL(/\/forbidden$/)
  await expect(page.getByRole('heading', { name: '没有管理权限' })).toBeVisible()
  expect(submitted).toEqual([])
})

test('creating an IDN draft saves only metadata and never implicitly publishes or creates files', async ({
  page,
}) => {
  const submitted = await fixture(page)
  await page.goto('/websites')
  await page.getByRole('button', { name: '创建静态网站' }).click()
  const editor = page.getByRole('region', { name: '编辑网站草稿' })
  await expect(editor.getByRole('button', { name: '保存草稿' })).toBeDisabled()
  await editor.getByLabel('网站名称', { exact: true }).fill('新的网站')
  await editor.getByLabel('域名（最多 32 个）', { exact: true }).fill('例子.测试\nexample.test')
  await editor.getByRole('button', { name: '保存草稿' }).click()
  await expect(page.getByRole('region', { name: '网站详情' })).toContainText('新的网站')
  await expect(page.getByRole('region', { name: '网站详情' })).toContainText('未发布或已停用')
  expect(submitted).toHaveLength(1)
  expect(submitted[0]?.path).toMatch(/^websites\/[0-9a-f-]{36}\/draft$/)
  expect(submitted[0]?.body).toEqual({
    displayName: '新的网站',
    listeners: [listener],
    hostnames: ['例子.测试', 'example.test'],
    isDefault: false,
    expectedVersion: 0,
  })
  expect(submitted[0]?.key).toMatch(/^[0-9a-f-]{36}$/)
})

test('content navigation requires a current authorized file root', async ({ page }) => {
  const submitted = await fixture(page, { noContentAccess: true })
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).click()
  await page.getByRole('button', { name: '打开内容根目录' }).click()
  await expect(page.getByRole('region', { name: '网站详情' })).toContainText(
    '本站内容目录尚未授权给文件管理',
  )
  await expect(page).toHaveURL(/\/websites$/)
  expect(
    await page.evaluate(() => sessionStorage.getItem('whaledeck-files-location-v1')),
  ).toBeNull()
  expect(submitted).toEqual([])
})
