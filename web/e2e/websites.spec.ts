import { readFile } from 'node:fs/promises'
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
    limits?: 'supported' | 'mismatch' | 'unsupported'
    http01?: boolean
    offline?: boolean
    lost?: boolean
    disabled?: boolean
    reader?: boolean
    noContentAccess?: boolean
    content?: boolean
    lostContent?: boolean
  } = {},
) {
  const mutations: { path: string; body: Record<string, unknown>; key: string | undefined }[] = []
  let resolveCount = 0
  let canceled = false
  const frozenLimits = { maxConcurrentRequests: 5, downloadKiBPerSecond: 128 }
  const current = options.limits
    ? { ...draft, routing: { ...draft.routing, transferLimits: frozenLimits } }
    : draft
  let saved: typeof draft | null = null
  const contentEntries = new Map<string, Record<string, unknown>>()
  let contentCommand: Record<string, unknown> | null = null
  let contentIntent: Record<string, unknown> | null = null
  let contentCount = 0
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
            json: options.http01
              ? {
                  enabled: true,
                  supportsTls: true,
                  allocation: [{ address: '0.0.0.0', port: 80 }, listener],
                }
              : {
                  enabled: !options.disabled,
                  supportsTransferLimits: !!options.limits && options.limits !== 'unsupported',
                  allocation: options.disabled ? [] : [listener],
                },
          })
    if (path === 'websites/certificates')
      return route.fulfill({ json: { items: [], nextAfter: null } })
    if (request.method() === 'GET') {
      if (options.content && path === 'files/entry') {
        const key = new URL(request.url()).searchParams.get('path')!
        return contentEntries.has(key)
          ? route.fulfill({ json: contentEntries.get(key) })
          : route.fulfill({
              status: 404,
              json: { code: 'RESOURCE_NOT_FOUND', title: '目标不存在' },
            })
      }
      if (options.content && path.startsWith('files/operations/')) {
        if (contentIntent?.state === 'Pending') {
          const target = (contentCommand?.target ?? contentCommand?.source) as { path: string }
          contentEntries.set(target.path, {
            name: target.path.split('/').at(-1),
            kind: contentCommand?.kind === 'mkdir' ? 'Directory' : 'File',
            sizeBytes: 0,
            modifiedAtUnixMs: 0,
            version: 'b'.repeat(64),
            mode: contentCommand?.mode,
            isProtected: false,
          })
          if (target.path.endsWith('/public'))
            contentEntries.set(target.path + '/index.html', {
              name: 'index.html',
              kind: 'File',
              sizeBytes: 32,
              modifiedAtUnixMs: 0,
              version: 'a'.repeat(64),
              mode: '0600',
              isProtected: false,
            })
          contentIntent = { ...contentIntent, state: 'Succeeded', version: 2 }
        }
        return route.fulfill({ json: contentIntent })
      }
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
            draft: current,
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
            : [
                {
                  id: 'site-content',
                  name: '网站内容',
                  actions: ['files-list', 'files-stat', 'files-mutate', 'files-upload'],
                },
              ],
        })
      return route.fulfill({ json: configurationResponse(request.url()) ?? [] })
    }
    mutations.push({
      path,
      body: request.postDataJSON(),
      key: request.headers()['idempotency-key'],
    })
    if (options.content && path === 'files/operations/plan') {
      contentCommand = request.postDataJSON()
      return route.fulfill({
        json: {
          command: contentCommand,
          planHash: 'synthetic-content-plan',
          expiresAtUtc: new Date(Date.now() + 60000).toISOString(),
          sizeBytes: 0,
          warning: '只修改明确批准的目标与版本',
        },
      })
    }
    if (options.content && path === 'files/operations') {
      if (options.lostContent) return route.abort('failed')
      contentIntent = {
        id: `44444444-4444-4444-8444-${String(++contentCount).padStart(12, '0')}`,
        jobId: 'synthetic-content-job',
        command: contentCommand,
        state: 'Pending',
        version: 1,
        sizeBytes: 0,
        expiresAtUtc: '2099-01-01T00:00:00Z',
        resultCode: null,
        publishedVersion: null,
        sourceRetained: false,
      }
      return route.fulfill({ status: 202, json: contentIntent })
    }
    if (options.content && path === 'files/operations/resolve') return route.fulfill({ json: null })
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
          ...(input.transferLimits ? { transferLimits: input.transferLimits } : {}),
          ...(input.allowHttp01 ? { allowHttp01: true } : {}),
        },
        version: input.expectedVersion + 1,
      }
      return route.fulfill({ json: { draft: saved, revisionId: planId, replayed: false } })
    }
    if (path.endsWith('/publication-plans'))
      return route.fulfill({
        json: {
          id: planId,
          siteId,
          action: request.postDataJSON().action,
          ...(options.limits
            ? {
                transferLimits:
                  options.limits === 'mismatch'
                    ? { ...frozenLimits, maxConcurrentRequests: 6 }
                    : frozenLimits,
              }
            : {}),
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

test('revocation cancels the queued publication and explains how to publish again', async ({
  page,
}) => {
  const submitted = await fixture(page)
  await page.route('**/api/v1/websites/publications/' + planId, (route) =>
    route.fulfill({
      json: {
        ...operation,
        state: 'Cancelled',
        version: 2,
        resultCode: 'WEBSITE_CERTIFICATE_REVOKED',
      },
    }),
  )
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).click()
  await page.getByRole('button', { name: '预览发布', exact: true }).click()
  const approval = page.getByRole('region', { name: '发布确认' })
  await approval.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
  await approval.getByRole('button', { name: '确认执行' }).click()
  const task = page.getByRole('region', { name: '发布任务' })
  await expect(task).toContainText('等待执行')
  await task.getByRole('button', { name: '查询原任务' }).click()
  await expect(task).toContainText('网站证书或中间证书已被撤销')
  await expect(task).toContainText('更换证书后重新发布')
  await expect(task).toContainText('WEBSITE_CERTIFICATE_REVOKED')
  await expect(task.getByRole('button', { name: '取消尚未执行的任务' })).toHaveCount(0)
  expect(submitted.filter((item) => item.path.endsWith('/confirm'))).toHaveLength(1)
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
  await expect(approval).toContainText('暂时无法确认是否提交成功')
  await expect(approval.getByRole('button', { name: '关闭预览' })).toHaveCount(0)
  await approval.getByRole('button', { name: '查询提交结果' }).click()
  await expect(approval).toContainText('暂时无法确认是否提交成功')
  await expect(approval.getByRole('button', { name: '确认执行' })).toHaveCount(0)
  await approval.getByRole('button', { name: '查询提交结果' }).click()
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

test('HTTP-01 needs explicit consent and a public listener, and can be turned off', async ({
  page,
}) => {
  const requests = await fixture(page, { http01: true })
  await page.goto('/websites')
  await page.getByRole('button', { name: '创建静态网站' }).click()
  const editor = page.getByRole('region', { name: '编辑网站草稿' })
  const toggle = editor.getByRole('checkbox', { name: /HTTP-01/ })
  const save = editor.getByRole('button', { name: '保存草稿' })
  await expect(toggle).not.toBeChecked()
  await editor.getByLabel('网站名称', { exact: true }).fill('验证测试')
  const names = editor.getByLabel('域名（最多 32 个）', { exact: true })
  await names.fill('*.example.test')
  await editor.getByText(/允许通过 HTTP/).click()
  await expect(save).toBeDisabled()
  await names.fill('site.example.test')
  await editor.getByText('127.0.0.1:8088', { exact: true }).click()
  await editor.getByText('0.0.0.0:80', { exact: true }).click()
  await expect(save).toBeDisabled()
  await editor.getByText('0.0.0.0:80', { exact: true }).click()
  await save.click()
  const details = page.getByRole('region', { name: '网站详情' })
  await expect(details).toContainText('已选择 HTTP-01')
  expect(requests[0]?.body.allowHttp01).toBe(true)
  await details.getByRole('button', { name: '编辑草稿' }).click()
  await expect(toggle).toBeChecked()
  await editor.getByText(/允许通过 HTTP/).click()
  await save.click()
  await expect(editor).toBeHidden()
  await expect(details).not.toContainText('已选择 HTTP-01')
  expect(requests).toHaveLength(2)
  expect(requests[1]?.body).not.toHaveProperty('allowHttp01')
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
  const selectedListener = editor.getByRole('checkbox', { name: '127.0.0.1:8088', exact: true })
  await expect(selectedListener).toBeChecked()
  await editor.getByText('127.0.0.1:8088', { exact: true }).click()
  await expect(selectedListener).not.toBeChecked()
  await expect(editor.getByRole('button', { name: '保存草稿' })).toBeDisabled()
  await editor.getByText('127.0.0.1:8088', { exact: true }).click()
  await expect(selectedListener).toBeChecked()
  await expect(editor.getByRole('button', { name: '保存草稿' })).toBeEnabled()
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

for (const width of [1440, 390])
  test(`${width}px: explicit content directory steps and exact-version public index permission`, async ({
    page,
  }, info) => {
    await page.setViewportSize({ width, height: 1000 })
    const submitted = await fixture(page, { content: true })
    await page.goto('/websites')
    await page.getByRole('button', { name: '查看', exact: true }).click()
    const content = page.getByRole('region', { name: '内容准备' })
    for (const [step, label, mode] of [
      [0, '新建目录', '0755'],
      [1, '新建目录', '0755'],
      [2, '修改权限', '0644'],
    ] as const) {
      await content.getByRole('button', { name: '核对内容准备', exact: true }).click()
      await content.getByRole('button', { name: '预览' + label, exact: true }).click()
      const confirm = content.getByRole('region', { name: '内容操作确认' })
      await expect(confirm).toContainText('权限 ' + mode)
      await expect(confirm.getByRole('button', { name: '确认内容操作' })).toBeDisabled()
      await expect(page.getByRole('button', { name: '预览发布', exact: true })).toBeDisabled()
      await confirm.getByText('确认只执行以上内容操作', { exact: true }).click()
      if (step === 2)
        await confirm.screenshot({ path: info.outputPath('website-content-permission.png') })
      await confirm.getByRole('button', { name: '确认内容操作' }).click()
      await expect(content.getByRole('region', { name: '内容操作任务' })).toContainText('已完成')
    }
    await content.getByRole('button', { name: '核对内容准备', exact: true }).click()
    await expect(content).toContainText('实际网站可读性仍需发布时验证')
    expect(submitted.filter((item) => item.path === 'files/operations')).toHaveLength(3)
    expect(
      submitted.filter((item) => item.path === 'files/operations/plan').map((item) => item.body),
    ).toEqual([
      {
        kind: 'mkdir',
        source: null,
        target: { rootId: 'site-content', path: siteId.replace(/-/g, '') },
        expectedVersion: 'ABSENT',
        mode: '0755',
      },
      {
        kind: 'mkdir',
        source: null,
        target: { rootId: 'site-content', path: siteId.replace(/-/g, '') + '/public' },
        expectedVersion: 'ABSENT',
        mode: '0755',
      },
      {
        kind: 'chmod',
        source: { rootId: 'site-content', path: siteId.replace(/-/g, '') + '/public/index.html' },
        target: null,
        expectedVersion: 'a'.repeat(64),
        mode: '0644',
      },
    ])
    expect(submitted.some((item) => item.path.includes('publication-plans'))).toBe(false)
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width + 1,
    )
  })

test('lost content confirmation locks website publication and resolves the original exact request', async ({
  page,
}) => {
  const submitted = await fixture(page, { content: true, lostContent: true })
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).click()
  const content = page.getByRole('region', { name: '内容准备' })
  await content.getByRole('button', { name: '核对内容准备' }).click()
  await content.getByRole('button', { name: '预览新建目录' }).click()
  await content.getByText('确认只执行以上内容操作', { exact: true }).click()
  await content.getByRole('button', { name: '确认内容操作' }).click()
  await expect(content).toContainText('原内容操作确认未核实')
  await expect(page.getByRole('button', { name: '预览发布', exact: true })).toBeDisabled()
  await expect(content.getByRole('button', { name: '确认内容操作' })).toHaveCount(0)
  await content.getByRole('button', { name: '查询原内容登记' }).click()
  await expect(content).toContainText('原确认已明确过期且未登记')
  expect(submitted.filter((item) => item.path === 'files/operations')).toHaveLength(1)
  const original = submitted.find((item) => item.path === 'files/operations')!
  expect(submitted.find((item) => item.path === 'files/operations/resolve')).toEqual({
    ...original,
    path: 'files/operations/resolve',
  })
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

for (const lost of [false, true])
  test(`ACME uses the published revision, explicit consent and one order even after a lost reply (${lost})`, async ({
    page,
  }) => {
    await fixture(page, { http01: true })
    if (lost) await page.setViewportSize({ width: 320, height: 890 })
    const base = 'websites/certificates/acme'
    const terms = 'https://example.test/terms'
    const actions: string[] = []
    let order: Record<string, unknown> | null = null
    await page.route(`**/api/v1/websites/${siteId}`, (route) =>
      route.fulfill({
        json: {
          draft,
          publishedDraft: {
            ...draft,
            version: 1,
            routing: {
              ...draft.routing,
              allowHttp01: true,
              listeners: [{ address: '0.0.0.0', port: 80 }],
              hostnames: ['one.example.test', 'two.example.test'],
            },
          },
          publishedVersion: 2,
          hostVersion: 4,
          hostBusy: false,
          activePublication: null,
          latestPublication: null,
        },
      }),
    )
    await page.route('**/api/v1/websites/certificates/acme**', async (route) => {
      const req = route.request()
      const path = new URL(req.url()).pathname.replace('/api/v1/', '')
      if (path === base)
        return route.fulfill({ json: { items: order ? [order] : [], nextAfter: null } })
      const action = path.split('/').at(-1)!
      actions.push(action)
      expect(req.method()).toBe('POST')
      if (action === 'directory')
        return route.fulfill({
          json: { authority: 'https://acme-v02.api.letsencrypt.org/directory', terms },
        })
      const id = path.split('/').at(-2)!
      expect(req.headers()['idempotency-key']).toBe(id)
      if (action === 'submit') {
        const body = req.postDataJSON()
        expect(body).toEqual({
          siteId,
          publishedVersion: 2,
          domains: ['one.example.test'],
          expectedVersion: 0,
          certificateId: expect.stringMatching(/^[a-f0-9-]{36}$/),
          confirmed: true,
          acceptedTerms: terms,
        })
        order = {
          id,
          siteId,
          certificateId: body.certificateId,
          expectedCertificateVersion: 0,
          publishedVersion: 2,
          domains: body.domains,
          state: lost ? 'ReceiptPending' : 'Ordered',
          closeAfterUtc: lost ? '2099-12-15T00:10:00Z' : null,
          updatedAtUtc: '2026-12-15T00:00:00Z',
        }
        if (lost) return route.fulfill({ status: 503, json: { code: 'UPSTREAM_LOST' } })
      } else if (action === 'review') {
        expect(id).toBe(order?.id)
        expect(req.postDataJSON()).toEqual({ confirmed: true })
        order = { ...order, state: 'Ordered', closeAfterUtc: null }
      } else {
        expect(action).toBe('verify')
        expect(id).toBe(order?.id)
        expect(req.postDataJSON()).toEqual({ confirmed: true })
        order = { ...order, state: 'Queued' }
        return route.fulfill({ status: 202, json: order })
      }
      return route.fulfill({ json: order })
    })
    await page.goto('/websites')
    await page.getByRole('button', { name: '查看', exact: true }).click()
    const form = page.getByRole('region', { name: '申请网站证书' })
    await expect(form).toBeVisible()
    expect(actions).toEqual([])
    await form.getByRole('button', { name: /查询条款/ }).click()
    await expect(form.getByRole('link')).toHaveAttribute('href', terms)
    const submit = form.getByRole('button', { name: '提交证书申请' })
    await expect(submit).toBeDisabled()
    const secondName = form.getByRole('checkbox', { name: 'two.example.test' })
    const firstName = form.getByRole('checkbox', { name: 'one.example.test' })
    await expect(secondName).toBeChecked()
    await expect(firstName).toBeChecked()
    await form.getByText(/我同意服务条款/).click()
    await expect(submit).toBeEnabled()
    await form.getByText('two.example.test', { exact: true }).click()
    await expect(secondName).not.toBeChecked()
    await expect(submit).toBeDisabled()
    await expect(firstName).toBeChecked()
    await form.getByText(/我同意服务条款/).click()
    await expect(submit).toBeEnabled()
    if (lost) expect(await form.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
    await submit.click()
    await expect(form).toContainText(lost ? '暂时无法确认是否下单' : '申请已提交')
    await expect(submit).toHaveCount(0)
    const orders = page.getByRole('region', { name: 'ACME 签发订单' })
    if (lost) {
      await expect(orders).toContainText('已收到订单地址，待核对')
      await expect(orders.getByRole('button', { name: '关闭本地申请' })).toHaveCount(0)
      await expect(orders.getByRole('button', { name: '验证域名并签发' })).toHaveCount(0)
      await orders.getByRole('button', { name: '核对原订单' }).click()
    }
    await orders.getByRole('button', { name: '验证域名并签发' }).click()
    await expect(orders).toContainText('等待后台验证')
    await expect(orders.getByRole('button', { name: '验证域名并签发' })).toHaveCount(0)
    await orders.getByRole('button', { name: '收起订单' }).click()
    const setState = (state: string) => {
      if (!order) throw new Error('Order missing')
      order.state = state
    }
    setState('Verifying')
    await page.getByRole('button', { name: '查看签发订单' }).click()
    await expect(orders).toContainText('正在验证域名')
    if (lost) {
      setState('VerificationFailed')
      await orders.getByRole('button', { name: '刷新订单' }).click()
      await expect(orders).toContainText('验证或签发未完成')
      await orders.getByRole('button', { name: '验证域名并签发' }).click()
      await expect(orders).toContainText('等待后台验证')
    }
    setState('Issued')
    await orders.getByRole('button', { name: '刷新订单' }).click()
    await expect(orders.getByRole('button', { name: '保存到证书库' })).toBeEnabled()
    expect(actions).toEqual([
      'directory',
      'submit',
      ...(lost ? ['review'] : []),
      'verify',
      ...(lost ? ['verify'] : []),
    ])
  })

test('one runtime 503 after saving a draft allows directory preview without replaying the save', async ({
  page,
}) => {
  const submitted = await fixture(page, { content: true })
  let reads = 0
  await page.route('**/api/v1/websites/runtime', async (route) => {
    expect(route.request().method()).toBe('GET')
    reads++
    if (reads === 2)
      return route.fulfill({ status: 503, json: { code: 'WEBSITE_RUNTIME_UNAVAILABLE' } })
    return route.fallback()
  })
  await page.goto('/websites')
  await page.getByRole('button', { name: '创建静态网站' }).click()
  const editor = page.getByRole('region', { name: '编辑网站草稿' })
  await editor.getByLabel('网站名称', { exact: true }).fill('保存后重试')
  await editor.getByLabel('域名（最多 32 个）', { exact: true }).fill('retry.example.test')
  await editor.getByRole('button', { name: '保存草稿' }).click()
  const panel = page.getByRole('region', { name: '内容准备' })
  await panel.getByRole('button', { name: '核对内容准备', exact: true }).click()
  await panel.getByRole('button', { name: '预览新建目录', exact: true }).click()
  await expect(panel.getByRole('region', { name: '内容操作确认' })).toContainText('0755')
  expect(reads).toBe(3)
  expect(submitted.map((entry) => entry.path)).toEqual([
    expect.stringMatching(/^websites\/[0-9a-f-]{36}\/draft$/),
    'files/operations/plan',
  ])
})

test('a persistent runtime failure shows only the latest trace until refresh succeeds', async ({
  page,
}) => {
  const submitted = await fixture(page)
  let reads = 0
  await page.route('**/api/v1/websites/runtime', async (route) => {
    if (++reads > 2) return route.fallback()
    return route.fulfill({
      status: 503,
      json: {
        code: 'WEBSITE_RUNTIME_UNAVAILABLE',
        traceId: 'request:' + reads,
        detail: 'internal-error-text',
      },
    })
  })
  // Wait for the retry response before timing how long the UI takes to show it.
  const retry = page.waitForResponse(
    (response) =>
      new URL(response.url()).pathname === '/api/v1/websites/runtime' &&
      response.status() === 503 &&
      reads === 2,
  )
  await page.goto('/websites')
  await retry
  await expect(page.getByText('追踪号：request:2')).toBeVisible()
  await expect(page.getByText('追踪号：request:1')).toHaveCount(0)
  await expect(page.getByText('internal-error-text')).toHaveCount(0)
  await page.getByRole('button', { name: '查看', exact: true }).click()
  await expect(page.getByRole('region', { name: '网站详情' })).toBeVisible()
  await expect(page.getByText('追踪号：request:2')).toBeVisible()
  await expect(page.getByRole('button', { name: '预览发布', exact: true })).toBeDisabled()
  await page.getByRole('button', { name: '刷新列表', exact: true }).click()
  await expect(page.getByText('追踪号：request:2')).toHaveCount(0)
  await expect(page.getByRole('button', { name: '预览发布', exact: true })).toBeEnabled()
  expect(reads).toBe(3)
  expect(submitted).toEqual([])
})

for (const width of [320, 1440])
  test(`${width}px: site traffic is opt-in, scoped and cleared on errors`, async ({
    page,
  }, info) => {
    await page.setViewportSize({ width, height: 900 })
    const submitted = await fixture(page)
    await page.route('**/api/v1/websites/runtime', (route) =>
      route.fulfill({ json: { enabled: true, allocation: [listener], supportsTraffic: true } }),
    )
    const second = {
      ...draft,
      siteId: planId,
      displayName: '第二站',
      routing: { ...draft.routing, id: planId },
    }
    await page.route('**/api/v1/websites?*', (route) =>
      route.fulfill({ json: { items: [draft, second], nextAfter: null } }),
    )
    await page.route(`**/api/v1/websites/${planId}`, (route) =>
      route.fulfill({
        json: {
          draft: second,
          publishedDraft: second,
          publishedVersion: 7,
          hostVersion: 4,
          hostBusy: false,
          activePublication: null,
          latestPublication: null,
        },
      }),
    )
    let queries = 0
    let error = 0
    let traceId = '0HN12ABCD3456:0000000F'
    let lastQuery = ''
    let stale = false
    let invalid: 'percentile' | 'order' | 'threshold' | null = null
    await page.route(`**/api/v1/websites/${siteId}/traffic?*`, (route) => {
      const request = route.request()
      expect(request.method()).toBe('GET')
      const params = new URL(request.url()).searchParams
      queries++
      lastQuery = params.toString()
      if (error)
        return route.fulfill({
          status: error,
          json: { code: 'WEBSITE_RUNTIME_UNAVAILABLE', traceId, detail: 'private-detail' },
        })
      const group = Number(params.get('statusClass')) || null
      const exact = Number(params.get('status')) || null
      const visit = { status: 404, bodyBytes: 182, atUtc: '2026-12-15T10:00:00Z', durationMs: 12 }
      const order = params.get('order') || 'recent'
      const minDurationMs = Number(params.get('minDurationMs'))
      const minBodyBytes = Number(params.get('minBodyBytes'))
      const recent = [visit, { ...visit, status: 200, bodyBytes: 1024, durationMs: 6 }].filter(
        (row) =>
          (!group || Math.floor(row.status / 100) === group) &&
          (!exact || row.status === exact) &&
          row.durationMs >= minDurationMs &&
          row.bodyBytes >= minBodyBytes,
      )
      if (order === 'largest' && invalid !== 'order') recent.reverse()
      const durations = recent.map((row) => row.durationMs)
      return route.fulfill({
        json: {
          siteId: stale ? planId : siteId,
          publishedVersion: 2,
          checkedAtUtc: '2026-12-15T10:05:00Z',
          hours: Number(params.get('hours')),
          statusClass: group,
          status: exact,
          containerLineLimit: 256,
          requests: recent.length,
          bodyBytes: recent.reduce((n, v) => n + v.bodyBytes, 0),
          order,
          minDurationMs,
          minBodyBytes: invalid === 'threshold' ? 1 : minBodyBytes,
          clientErrors: recent.filter((row) => row.status === 404).length,
          serverErrors: 0,
          averageMs: durations.length
            ? durations.reduce((a, b) => a + b, 0) / durations.length
            : null,
          p95Ms: invalid === 'percentile' ? 9 : durations.length ? Math.max(...durations) : null,
          recent,
        },
      })
    })
    await page.goto('/websites')
    const details = page.getByRole('button', { name: '查看', exact: true })
    await details.first().click()
    const show = page.getByRole('button', { name: '查看访问统计' })
    await expect(show).toBeVisible()
    expect(queries).toBe(0)
    await show.click()
    const panel = page.getByRole('region', { name: '网站访问统计' })
    await expect(panel).toContainText('平均耗时')
    await expect(panel).toContainText('9 ms')
    await expect(panel).toContainText('最近 256 行')
    await panel.getByText('查看最近 2 条记录').click()
    await expect(panel.getByRole('cell', { name: '404' })).toBeVisible()
    await panel.screenshot({ path: info.outputPath('traffic.png') })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width + 1,
    )
    const select = async (name: string, value: string) => {
      const control = panel
        .locator('.el-select')
        .filter({ has: page.getByRole('combobox', { name, exact: true }) })
      await control.scrollIntoViewIfNeeded()
      await control.click({ timeout: 5000 })
      await page.getByRole('option', { name: value, exact: true }).click()
    }
    await select('响应状态', '4xx')
    await expect(panel).toContainText('查看最近 1 条记录')
    await expect(panel).not.toContainText('9 ms')
    await select('响应状态', '5xx')
    await expect(panel).toContainText('没有符合条件')
    await select('统计时段', '近 1 小时')
    await expect.poll(() => queries).toBe(4)
    await select('响应状态', '全部状态')
    await expect(panel).toContainText('9 ms')
    await select('响应状态', '404')
    await expect(panel).toContainText('12 ms')
    await expect(panel).toContainText('查看最近 1 条记录')
    await select('响应状态', '全部状态')
    await expect(panel).toContainText('9 ms')
    await expect(panel).toContainText('耗时 P95')
    error = 503
    await select('记录排序', '最慢优先')
    await expect(panel).toContainText('统计服务暂时不可用')
    await expect(panel).toContainText(traceId)
    await expect(panel).not.toContainText('private-detail')
    await expect(panel).not.toContainText('9 ms')
    const failedQuery = lastQuery
    expect(failedQuery).toContain('order=slowest')
    traceId = 'unsafe trace value'
    await panel.getByRole('button', { name: '刷新统计' }).click()
    await expect(panel).not.toContainText('请求编号')
    await expect(panel).toContainText('统计服务暂时不可用')
    await expect(panel).not.toContainText(traceId)
    error = 0
    await panel.getByRole('button', { name: '刷新统计' }).click()
    await expect(panel).toContainText('查看最慢的 2 条记录')
    expect(lastQuery).toBe(failedQuery)
    await expect(panel).not.toContainText('统计服务暂时不可用')
    await panel.getByText('查看最慢的 2 条记录').click()
    await expect(panel.locator('tbody tr').first()).toContainText('404')
    await select('记录排序', '响应体最大')
    await panel.getByText('查看响应体最大的 2 条记录').click()
    await expect(panel.locator('tbody tr').first()).toContainText('200')
    await select('最短耗时', '≥ 10 ms')
    await expect(panel).toContainText('查看响应体最大的 1 条记录')
    await expect(panel).toContainText('12 ms')
    await select('最小响应体', '≥ 1.0 KiB')
    await expect(panel).toContainText('没有符合条件')
    await select('最短耗时', '不限耗时')
    await expect(panel).toContainText('6 ms')
    await expect(panel).not.toContainText('12 ms')
    await panel.screenshot({ path: info.outputPath('traffic-search.png') })
    await select('最小响应体', '不限大小')
    await expect(panel).toContainText('9 ms')
    for (const issue of ['order', 'percentile', 'threshold'] as const) {
      invalid = issue
      await panel.getByRole('button', { name: '刷新统计' }).click()
      await expect(panel).toContainText('暂时无法读取')
      await expect(panel).not.toContainText('9 ms')
      invalid = null
      await panel.getByRole('button', { name: '刷新统计' }).click()
      await expect(panel).toContainText('9 ms')
    }
    const reset = panel.getByRole('button', { name: '重置筛选' })
    const beforeReset = queries
    await reset.click()
    await expect(reset).toBeDisabled()
    await expect(panel).toContainText('查看最近 2 条记录')
    expect(queries).toBe(beforeReset + 1)
    await select('最小响应体', '≥ 1.0 KiB')
    await expect(panel).toContainText('6 ms')
    const beforeSwitch = queries
    await details.nth(1).click()
    await expect(page.getByText('本站发布版本 7', { exact: false })).toBeVisible()
    await expect(panel).toHaveCount(0)
    await expect(show).toBeVisible()
    expect(queries).toBe(beforeSwitch)
    await details.first().click()
    await expect(page.getByText('本站发布版本 2', { exact: false })).toBeVisible()
    await show.click()
    await expect(panel).toContainText('9 ms')
    stale = true
    await panel.getByRole('button', { name: '刷新统计' }).click()
    await expect(panel).toContainText('暂时无法读取')
    await expect(panel).not.toContainText('9 ms')
    stale = false
    error = 403
    await panel.getByRole('button', { name: '刷新统计' }).click()
    await expect(panel).toHaveCount(0)
    expect(submitted).toEqual([])
  })

for (const width of [320, 1440]) {
  test(`${width}px: homepage check uses published endpoints and clears obsolete results`, async ({
    page,
  }, info) => {
    await page.setViewportSize({ width, height: 900 })
    const submitted = await fixture(page)
    const secure = { address: '127.0.0.1', port: 8443 }
    const publishedDraft = {
      ...draft,
      routing: {
        ...draft.routing,
        hostnames: ['one.example', 'two.example'],
        listeners: [listener, secure],
      },
      tls: {
        certificateId: planId,
        certificateVersion: 1,
        listeners: [secure],
        publicSha256: 'a'.repeat(64),
      },
    }
    await page.route('**/api/v1/websites/runtime', (route) =>
      route.fulfill({
        json: {
          enabled: true,
          allocation: [listener, secure],
          supportsTls: true,
          supportsHomepageCheck: true,
        },
      }),
    )
    await page.route(`**/api/v1/websites/${siteId}`, (route) =>
      route.fulfill({
        json: {
          draft,
          publishedDraft,
          publishedVersion: 4,
          hostVersion: 6,
          hostBusy: false,
          activePublication: null,
          latestPublication: null,
        },
      }),
    )
    const requests: unknown[] = []
    let result = 'Response'
    let status: number | null = 200
    let stale = false
    let failure = 0
    await page.route(`**/api/v1/websites/${siteId}/homepage-checks`, (route) => {
      const request = route.request()
      expect(request.method()).toBe('POST')
      const input = request.postDataJSON()
      requests.push(input)
      if (failure)
        return route.fulfill({ status: failure, json: { code: 'WEBSITE_PUBLICATION_CHANGED' } })
      return route.fulfill({
        json: {
          siteId,
          publishedVersion: stale ? 3 : 4,
          listenerIndex: input.listenerIndex,
          hostnameIndex: input.hostnameIndex,
          checkedAtUtc: '2026-12-15T14:10:00Z',
          observation: { tls: input.listenerIndex === 1, result, status, elapsedMs: 17 },
        },
      })
    })
    await page.goto('/websites')
    await page.getByRole('button', { name: '查看', exact: true }).click()
    const panel = page.getByRole('region', { name: '首页检查' })
    const check = panel.getByRole('button', { name: '检查首页' })
    await expect(check).toBeVisible()
    expect(requests).toEqual([])
    await check.click()
    await expect(panel).toContainText('首页正常')
    await expect(panel).toContainText('HTTP 200')
    expect(requests).toEqual([{ publishedVersion: 4, listenerIndex: 0, hostnameIndex: 0 }])
    const select = async (name: string, option: RegExp) => {
      await panel
        .locator('.el-select')
        .filter({ has: page.getByRole('combobox', { name, exact: true }) })
        .click()
      await page.getByRole('option', { name: option }).click()
    }
    await select('首页域名', /two\.example/)
    await expect(panel).not.toContainText('HTTP 200')
    await select('首页监听地址', /8443/)
    await expect(panel).toContainText('HTTPS')
    status = 404
    await check.click()
    await expect(panel).toContainText('首页响应异常')
    await expect(panel).toContainText('HTTP 404')
    expect(requests[1]).toEqual({ publishedVersion: 4, listenerIndex: 1, hostnameIndex: 1 })
    await panel.screenshot({ path: info.outputPath('homepage.png') })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width + 1,
    )
    result = 'TlsFailed'
    status = null
    await check.click()
    await expect(panel).toContainText('未能验证 HTTPS')
    await expect(panel).not.toContainText('HTTP 404')
    stale = true
    await check.click()
    await expect(panel).toContainText('未能完成检查')
    failure = 409
    await check.click()
    await expect(panel).toContainText('请刷新网站详情')
    failure = 403
    await check.click()
    await expect(panel).toHaveCount(0)
    expect(requests).toHaveLength(6)
    expect(submitted).toEqual([])
  })
}

for (const width of [320, 1440]) {
  test(`${width}px draft receipt keeps the edit until the exact save is confirmed`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 900 })
    await fixture(page)
    const writes: { key: string; body: string }[] = []
    let queries = 0
    const path = '**/api/v1/websites/' + siteId + '/draft'
    await page.route(path, async (route) => {
      const request = route.request()
      expect(request.method()).toBe('PUT')
      writes.push({ key: request.headers()['idempotency-key']!, body: request.postData()! })
      return route.fulfill({ status: 503, json: { code: 'WEBSITE_RUNTIME_UNAVAILABLE' } })
    })
    await page.route(path + '/receipt', async (route) => {
      expect(route.request().method()).toBe('GET')
      expect(route.request().headers()['idempotency-key']).toBe(writes[0]?.key)
      queries++
      if (queries === 1) return route.fulfill({ status: 404, json: { code: 'RESOURCE_NOT_FOUND' } })
      return route.fulfill({ json: { siteId, revisionId: planId, version: 4 } })
    })
    await page.route('**/api/v1/websites/' + siteId, async (route) => {
      if (queries < 2) return route.fallback()
      return route.fulfill({
        json: {
          draft: { ...draft, version: 5, displayName: '后续修改' },
          publishedVersion: 0,
          hostVersion: 0,
          publishedDraft: null,
          hostBusy: false,
          activePublication: null,
          latestPublication: null,
        },
      })
    })
    await page.goto('/websites')
    await page.getByRole('button', { name: '查看', exact: true }).click()
    await page.getByRole('button', { name: '编辑草稿', exact: true }).click()
    const editor = page.getByRole('region', { name: '编辑网站草稿' })
    const field = editor.getByLabel('网站名称', { exact: true })
    await field.fill('核对这一次')
    await editor.getByRole('button', { name: '保存草稿' }).click()
    const query = editor.getByRole('button', { name: '查询保存结果' })
    await query.click()
    await expect(editor).toContainText('暂时没查到')
    await expect(field).toHaveValue('核对这一次')
    await expect(field).toBeDisabled()
    expect(writes).toHaveLength(1)
    expect(writes[0]?.key).toBeTruthy()
    if (width === 320) {
      await editor.getByRole('button', { name: '按原样重试' }).click()
      await expect(editor.getByRole('button', { name: '按原样重试' })).toHaveCount(0)
      expect(writes[1]).toEqual(writes[0])
    }
    await query.click()
    await expect(editor).toBeHidden()
    await expect(page.getByText(/这次修改已保存为草稿 v4/)).toBeVisible()
    await expect(page.getByRole('region', { name: '网站详情' })).toContainText('当前草稿 · v5')
    expect(queries).toBe(2)
    expect(writes).toHaveLength(width === 320 ? 2 : 1)
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  })
}

for (const width of [320, 1440]) {
  test(`${width}px: website availability opt-in, incident and stale preference`, async ({
    page,
  }, info) => {
    await page.setViewportSize({ width, height: 900 })
    const submitted = await fixture(page)
    const endpoint = { address: '127.0.0.1', port: 8077 }
    const publishedDraft = {
      ...draft,
      routing: {
        ...draft.routing,
        listeners: [listener, endpoint],
        hostnames: ['one.example', 'two.example'],
      },
    }
    await page.route('**/api/v1/websites/runtime', (route) =>
      route.fulfill({
        json: { enabled: true, allocation: [listener, endpoint], supportsHomepageCheck: true },
      }),
    )
    await page.route(`**/api/v1/websites/${siteId}`, (route) =>
      route.fulfill({
        json: {
          draft,
          publishedDraft,
          publishedVersion: 4,
          hostVersion: 6,
          hostBusy: false,
          activePublication: null,
          latestPublication: null,
        },
      }),
    )
    const base = {
      siteId,
      publishedVersion: 4,
      revision: 0,
      state: 'Disabled',
      listenerIndex: 0,
      hostnameIndex: 0,
      consecutiveFailures: 0,
      checkedAtUtc: null as string | null,
      issueCode: null as string | null,
      pausedAtUtc: null as string | null,
      dueAtUtc: null as string | null,
      lastStatus: null as number | null,
      lastResult: null as string | null,
    }
    let current = { ...base }
    const writes: unknown[] = []
    let failure = 0,
      reads = 0
    await page.route(`**/api/v1/websites/${siteId}/availability`, (route) => {
      const request = route.request()
      if (failure)
        return route.fulfill({ status: failure, json: { code: 'WEBSITE_PUBLICATION_CHANGED' } })
      if (request.method() === 'GET') reads++
      else {
        expect(request.method()).toBe('PUT')
        const input = request.postDataJSON()
        writes.push(input)
        expect(input.revision).toBe(current.revision)
        current = {
          ...base,
          listenerIndex: input.listenerIndex,
          hostnameIndex: input.hostnameIndex,
          revision: input.revision + 1,
          state: input.enabled ? 'Pending' : 'Disabled',
          dueAtUtc: input.enabled ? '2026-12-16T01:10:00Z' : null,
        }
      }
      return route.fulfill({ json: current })
    })
    await page.goto('/websites?siteId=' + siteId)
    const show = page.getByRole('button', { name: '首页自动检查' })
    await expect(show).toBeVisible()
    expect(reads).toBe(0)
    await show.click()
    const panel = page.getByRole('region', { name: '首页自动检查' })
    await expect(panel).toContainText('未开启')
    expect(writes).toEqual([])
    await panel.getByRole('button', { name: '开启自动检查' }).click()
    await expect(panel).toContainText('等待首次检查')
    expect(writes).toEqual([
      { publishedVersion: 4, revision: 0, listenerIndex: 0, hostnameIndex: 0, enabled: true },
    ])
    const home = page.getByRole('region', { name: '首页检查', exact: true })
    for (const [name, label] of [
      ['首页监听地址', '8077'],
      ['首页域名', 'two.example'],
    ] as const) {
      await home
        .locator('.el-select')
        .filter({ has: page.getByRole('combobox', { name }) })
        .click()
      await page.getByRole('option', { name: new RegExp(label) }).click()
    }
    await expect(panel).toContainText('one.example')
    await expect(panel).toContainText('two.example')
    await panel.getByRole('button', { name: '改用当前地址' }).click()
    await expect(panel).not.toContainText('one.example')
    expect(writes[1]).toEqual({
      publishedVersion: 4,
      revision: 1,
      listenerIndex: 1,
      hostnameIndex: 1,
      enabled: true,
    })
    const refresh = panel.getByRole('button', { name: '刷新检查状态' })
    const active = current
    current = {
      ...active,
      state: 'Up',
      consecutiveFailures: 1,
      checkedAtUtc: '2026-12-16T01:05:00Z',
      lastResult: 'CheckFailed',
      issueCode: 'IdentityUnavailable',
    }
    await refresh.click()
    await expect(panel).toContainText('身份服务暂不可用')
    await expect(panel).toContainText('下次计划检查')
    await expect(panel.getByRole('button', { name: '关闭自动检查' })).toBeEnabled()
    current = { ...base, state: 'Paused', revision: 3 }
    await refresh.click()
    await expect(panel).toContainText('没有记录暂停原因')
    await expect(panel).not.toContainText('下次计划检查')
    for (const [issueCode, prompt] of [
      ['AdministratorRequired', '没有有效的管理员权限'],
      ['AuthorizationRequired', '未能确认授权'],
      ['RuntimeChanged', '运行实例或地址分配已变更'],
    ] as const) {
      current = { ...current, issueCode, pausedAtUtc: '2026-12-16T01:06:00Z' }
      await refresh.click()
      await expect(panel).toContainText(prompt)
      await expect(panel.locator('time')).toHaveAttribute('datetime', '2026-12-16T01:06:00Z')
      await expect(panel.getByRole('button', { name: '开启自动检查' })).toBeEnabled()
      await expect(panel.getByRole('button', { name: '关闭自动检查' })).toHaveCount(0)
    }
    await panel.screenshot({ path: info.outputPath('paused.png') })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width + 1,
    )
    current = { ...current, issueCode: 'unrecognized-code' }
    await refresh.click()
    await expect(panel).toContainText('暂时无法读取自动检查设置')
    await expect(panel).not.toContainText('unrecognized-code')
    current = active
    current = {
      ...current,
      lastStatus: 403,
      lastResult: 'Response',
      checkedAtUtc: '2026-12-16T01:05:00Z',
      consecutiveFailures: 1,
    }
    await refresh.click()
    await expect(panel).toContainText('等待复查')
    current = { ...current, state: 'Down', consecutiveFailures: 2 }
    await refresh.click()
    await expect(panel).toContainText('首页异常')
    await expect(panel).toContainText('HTTP 403')
    await panel.screenshot({ path: info.outputPath('availability.png') })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width + 1,
    )
    await panel.getByRole('button', { name: '关闭自动检查' }).click()
    await expect(panel).toContainText('未开启')
    expect(writes[2]).toEqual({
      publishedVersion: 4,
      revision: 2,
      listenerIndex: 1,
      hostnameIndex: 1,
      enabled: false,
    })
    failure = 409
    await panel.getByRole('button', { name: '开启自动检查' }).click()
    await expect(panel).toContainText('已变更')
    await expect(panel.getByRole('button', { name: '开启自动检查' })).toHaveCount(0)
    failure = 403
    await refresh.click()
    await expect(panel).toHaveCount(0)
    expect(submitted).toEqual([])
  })
}

test('HTTPS redirect defaults to checking the published destination instead of HTTP', async ({
  page,
}) => {
  await fixture(page)
  const secure = { address: '127.0.0.1', port: 8443 }
  const publishedDraft = {
    ...draft,
    routing: {
      ...draft.routing,
      hostnames: ['alias.example', 'www.example'],
      listeners: [listener, secure],
      httpsRedirect: { hostname: 'www.example', port: 8443, statusCode: 307 },
    },
    tls: {
      certificateId: planId,
      certificateVersion: 1,
      listeners: [secure],
      publicSha256: 'a'.repeat(64),
    },
  }
  await page.route('**/api/v1/websites/runtime', (route) =>
    route.fulfill({
      json: {
        enabled: true,
        allocation: [listener, secure],
        supportsHomepageCheck: true,
        supportsTls: true,
        supportsHttpsRedirect: true,
      },
    }),
  )
  await page.route(`**/api/v1/websites/${siteId}`, (route) =>
    route.fulfill({
      json: {
        draft,
        publishedDraft,
        publishedVersion: 4,
        hostVersion: 6,
        hostBusy: false,
        activePublication: null,
        latestPublication: null,
      },
    }),
  )
  const requests: unknown[] = []
  await page.route(`**/api/v1/websites/${siteId}/homepage-checks`, (route) => {
    const input = route.request().postDataJSON()
    requests.push(input)
    return route.fulfill({
      json: {
        siteId,
        ...input,
        checkedAtUtc: '2026-12-15T14:10:00Z',
        observation: {
          tls: input.listenerIndex === 1,
          result: 'Response',
          status: input.listenerIndex === 1 ? 200 : 307,
          elapsedMs: 17,
        },
      },
    })
  })
  await page.goto('/websites?siteId=' + siteId)
  const panel = page.getByRole('region', { name: '首页检查', exact: true })
  await panel.getByRole('button', { name: '检查首页' }).click()
  await expect(panel).toContainText('首页正常')
  expect(requests).toEqual([{ publishedVersion: 4, listenerIndex: 1, hostnameIndex: 1 }])
  await panel
    .locator('.el-select')
    .filter({ has: page.getByRole('combobox', { name: '首页监听地址' }) })
    .click()
  await page
    .getByRole('option', { name: listener.address + ':' + listener.port, exact: true })
    .click()
  await expect(panel).toContainText('自动检查不会跟随跳转')
  await panel.getByRole('button', { name: '检查首页' }).click()
  await expect(panel).toContainText('收到跳转响应，未访问目标页')
  await expect(panel).toContainText('HTTP 307')
  expect(requests).toHaveLength(2)
})

test('website availability after reboot requires a new automatic sample', async ({
  page,
}, info) => {
  await fixture(page)
  await page.route('**/api/v1/websites/runtime', (route) =>
    route.fulfill({ json: { enabled: true, allocation: [listener], supportsHomepageCheck: true } }),
  )
  await page.route(`**/api/v1/websites/${siteId}`, (route) =>
    route.fulfill({
      json: {
        draft,
        publishedDraft: draft,
        publishedVersion: 4,
        hostVersion: 6,
        hostBusy: false,
        activePublication: null,
        latestPublication: null,
      },
    }),
  )
  const methods: string[] = []
  const first = '2026-12-16T01:05:00Z'
  const next = '2026-12-16T01:10:00Z'
  await page.route(`**/api/v1/websites/${siteId}/availability`, (route) => {
    methods.push(route.request().method())
    return route.fulfill({
      headers: { 'cache-control': 'no-store' },
      json: {
        siteId,
        publishedVersion: 4,
        listenerIndex: 0,
        hostnameIndex: 0,
        revision: 1,
        state: 'Up',
        checkedAtUtc: methods.length === 1 ? first : next,
        dueAtUtc: methods.length === 1 ? next : '2026-12-16T01:15:00Z',
        consecutiveFailures: 0,
        lastResult: 'Response',
        lastStatus: 200,
      },
    })
  })
  const { checkSchedule } = await import('../../deploy/validation/installed_website_business.mjs')
  await page.goto('/websites?siteId=' + siteId)
  const proof = await checkSchedule(
    { page, read: undefined, expect, lab: info.outputDir },
    siteId,
    4,
    'website-postboot',
  )
  expect(methods).toEqual(['GET', 'GET'])
  expect(proof.initialPostbootCheck?.checkedAtUtc).toBe(first)
  expect(proof.availability.checkedAtUtc).toBe(next)
  expect(proof.postbootRefreshCount).toBe(1)
})

test('website availability can be disabled when the runtime is temporarily unavailable', async ({
  page,
}) => {
  await fixture(page, { offline: true })
  await page.route(`**/api/v1/websites/${siteId}`, (route) =>
    route.fulfill({
      json: {
        draft,
        publishedDraft: draft,
        publishedVersion: 4,
        hostVersion: 6,
        hostBusy: false,
        activePublication: null,
        latestPublication: null,
      },
    }),
  )
  const writes: unknown[] = []
  await page.route(`**/api/v1/websites/${siteId}/availability`, (route) => {
    const reading = route.request().method() === 'GET'
    if (!reading) writes.push(route.request().postDataJSON())
    return route.fulfill({
      json: {
        siteId,
        publishedVersion: 4,
        listenerIndex: 0,
        hostnameIndex: 0,
        revision: reading ? 2 : 3,
        state: reading ? 'Indeterminate' : 'Disabled',
        checkedAtUtc: reading ? '2026-12-16T01:05:00Z' : null,
        dueAtUtc: reading ? '2026-12-16T01:10:00Z' : null,
        lastStatus: null,
        lastResult: reading ? 'CheckFailed' : null,
        consecutiveFailures: reading ? 2 : 0,
      },
    })
  })
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).click()
  await page.getByRole('button', { name: '首页自动检查' }).click()
  const panel = page.getByRole('region', { name: '首页自动检查' })
  await expect(panel).toContainText('检查服务异常')
  await expect(panel).not.toContainText('首页异常')
  await panel.getByRole('button', { name: '关闭自动检查' }).click()
  await expect(panel).toContainText('未开启')
  await expect(panel.getByRole('button', { name: '开启自动检查' })).toHaveCount(0)
  expect(writes).toEqual([
    { publishedVersion: 4, revision: 2, listenerIndex: 0, hostnameIndex: 0, enabled: false },
  ])
})

for (const width of [320, 1440]) {
  test(`website transfer limits editing and removal at ${width}px`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 960 })
    const requests = await fixture(page, { limits: 'supported' })
    await page.goto('/websites')
    await page.getByRole('button', { name: '查看', exact: true }).click()
    const details = page.getByRole('region', { name: '网站详情' })
    await expect(details).toContainText('全站最多同时处理 5 个请求')
    await details.getByRole('button', { name: '编辑草稿' }).click()
    const editor = page.getByRole('region', { name: '编辑网站草稿' })
    const concurrent = editor.getByLabel('全站并发请求数', { exact: true })
    const speed = editor.getByLabel('单个请求的下载速度', { exact: true })
    const save = editor.getByRole('button', { name: '保存草稿' })
    await expect(concurrent).toHaveValue('5')
    await expect(speed).toHaveValue('128')
    await concurrent.fill('65536')
    await expect(save).toBeDisabled()
    await concurrent.fill('2')
    for (const value of ['-1', '0.5', '1e3', '1048577', '']) {
      await speed.fill(value)
      await expect(save).toBeDisabled()
    }
    await speed.fill('64')
    await expect(save).toBeEnabled()
    const box = editor.getByRole('group', { name: '访问限制' })
    await expect(box).toContainText('429')
    expect(await box.evaluate((el) => el.scrollWidth <= el.clientWidth + 1)).toBe(true)
    await box.screenshot({ path: info.outputPath('limits.png'), animations: 'disabled' })
    await save.click()
    await expect(details).toContainText('全站最多同时处理 2 个请求，单个请求限速 64 KiB/s')
    expect(requests[0]?.body.transferLimits).toEqual({
      maxConcurrentRequests: 2,
      downloadKiBPerSecond: 64,
    })
    await details.getByRole('button', { name: '编辑草稿' }).click()
    await concurrent.fill('0')
    await speed.fill('0')
    await save.click()
    await expect(details).toContainText('不限并发和下载速度')
    expect(requests[1]?.body.transferLimits).toEqual({
      maxConcurrentRequests: 0,
      downloadKiBPerSecond: 0,
    })
    expect(requests).toHaveLength(2)
  })
}
for (const limits of ['supported', 'mismatch', 'unsupported'] as const) {
  test(`website transfer limits approval ${limits}`, async ({ page }) => {
    const submitted = await fixture(page, { limits })
    await page.goto('/websites')
    await page.getByRole('button', { name: '查看', exact: true }).click()
    const details = page.getByRole('region', { name: '网站详情' })
    const preview = details.getByRole('button', { name: '预览发布' })
    if (limits === 'unsupported') {
      await expect(details.getByRole('button', { name: '编辑草稿' })).toBeDisabled()
      await expect(preview).toBeDisabled()
      await expect(details).toContainText('当前 Agent 不支持网站限速')
      expect(submitted).toHaveLength(0)
      return
    }
    await preview.click()
    const approval = page.getByRole('region', { name: '发布确认' })
    await approval.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
    const confirm = approval.getByRole('button', { name: '确认执行' })
    if (limits === 'mismatch') {
      await expect(approval).toContainText('计划中的访问限制与网站设置不符')
      await expect(confirm).toBeDisabled()
    } else {
      await expect(approval).toContainText(
        '发布后全站最多同时处理 5 个请求，单个请求限速 128 KiB/s',
      )
      await expect(confirm).toBeEnabled()
    }
    expect(submitted).toHaveLength(1)
  })
}

test('installed routing preview closes without writing a draft', async ({ page }) => {
  const { verifyRoutingCopyPreview } =
    await import('../../deploy/validation/installed_website_business.mjs')
  const submitted = await fixture(page, { limits: 'supported' })
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).click()
  const result = await verifyRoutingCopyPreview(page, expect, {
    ...draft,
    routing: {
      ...draft.routing,
      transferLimits: { maxConcurrentRequests: 5, downloadKiBPerSecond: 128 },
    },
  })
  expect(result.writes).toBe(0)
  expect(submitted).toEqual([])
})

for (const width of [360, 1440]) {
  test(
    'routing copy creates a separate draft only after selecting a local listener ' + width,
    async ({ page }, info) => {
      await page.setViewportSize({ width, height: 900 })
      const submitted = await fixture(page, { limits: 'supported' })
      await page.goto('/websites')
      await page.getByRole('button', { name: '查看', exact: true }).click()
      const event = page.waitForEvent('download')
      await page.getByRole('button', { name: '导出草稿路由' }).click()
      const file = await event
      expect(file.suggestedFilename()).toBe('website-routing-v3.json')
      const bytes = await readFile(await file.path())
      await file.delete()
      expect(bytes.toString()).not.toContain(siteId)
      expect(bytes.toString()).not.toContain('site-content')
      const chooser = page.waitForEvent('filechooser')
      await page.getByRole('button', { name: '导入路由草稿' }).click()
      await (
        await chooser
      ).setFiles({ name: 'copy.json', mimeType: 'application/json', buffer: bytes })
      const editor = page.getByRole('region', { name: '编辑网站草稿' })
      await expect(editor.getByLabel('网站名称', { exact: true })).toHaveValue(draft.displayName)
      await expect(editor.getByLabel('域名（最多 32 个）', { exact: true })).toHaveValue(
        draft.routing.hostnames[0]!,
      )
      const save = editor.getByRole('button', { name: '保存草稿' })
      await expect(save).toBeDisabled()
      const address = editor.getByRole('checkbox', { name: '127.0.0.1:8088' })
      await expect(address).not.toBeChecked()
      await editor.getByText('127.0.0.1:8088', { exact: true }).click()
      await expect(address).toBeChecked()
      await expect(save).toBeEnabled()
      expect(submitted).toEqual([])
      await expect(editor.getByRole('heading', { name: '创建静态网站' })).toBeInViewport()
      await page.screenshot({ path: info.outputPath('routing.png') })
      await save.click()
      await expect.poll(() => submitted.length).toBe(1)
      expect(submitted[0]?.path).toMatch(/^websites\/[0-9a-f-]{36}\/draft$/)
      expect(submitted[0]?.path).not.toContain(siteId)
      expect(submitted[0]?.body).toMatchObject({
        expectedVersion: 0,
        displayName: draft.displayName,
        listeners: [listener],
        hostnames: draft.routing.hostnames,
        isDefault: false,
        transferLimits: { maxConcurrentRequests: 5, downloadKiBPerSecond: 128 },
      })
    },
  )
}

test('routing copy rejects oversized and malformed data before opening the editor', async ({
  page,
}) => {
  const submitted = await fixture(page)
  await page.goto('/websites')
  const input = page.locator('input[aria-label="网站路由文件"]')
  await expect(page.getByRole('button', { name: '导入路由草稿' })).toBeEnabled()
  for (const [data, message] of [
    [Buffer.alloc(65537), '不能超过 64 KiB'],
    [Buffer.from('{}'), '无法读取路由文件'],
  ] as const) {
    await input.setInputFiles({ name: 'bad.json', mimeType: 'application/json', buffer: data })
    await expect(page.getByText(message, { exact: false })).toBeVisible()
  }
  await expect(page.getByRole('region', { name: '编辑网站草稿' })).toHaveCount(0)
  expect(submitted).toEqual([])
})

test('routing copy cannot silently replace HTTPS with HTTP or activate a default site', async ({
  page,
}) => {
  const submitted = await fixture(page, { http01: true })
  await page.goto('/websites')
  await expect(page.getByRole('button', { name: '导入路由草稿' })).toBeEnabled()
  const buffer = Buffer.from(
    JSON.stringify(
      {
        format: 'whaledeck.static-routing.v1',
        displayName: '原 HTTPS 网站',
        hostnames: ['www.example.test'],
        isDefault: true,
        allowHttp01: false,
        listeners: [{ address: '192.0.2.55', port: 443, tls: true }],
        httpsRedirect: null,
        transferLimits: null,
      },
      null,
      2,
    ),
  )
  await page
    .locator('input[aria-label="网站路由文件"]')
    .setInputFiles({ name: 'site.json', mimeType: 'application/json', buffer })
  const editor = page.getByRole('region', { name: '编辑网站草稿' })
  await expect(editor.getByText('HTTPS 192.0.2.55:443')).toBeVisible()
  await expect(editor.getByRole('checkbox', { name: /默认站点/ })).not.toBeChecked()
  await editor.getByText('127.0.0.1:8088', { exact: true }).click()
  await expect(editor.getByRole('button', { name: '保存草稿' })).toBeDisabled()
  await editor.getByRole('button', { name: '关闭编辑' }).click()
  await page.getByRole('button', { name: '创建静态网站' }).click()
  await expect(editor.getByLabel('网站名称', { exact: true })).toHaveValue('')
  await expect(editor.getByText('HTTPS 192.0.2.55:443')).toHaveCount(0)
  expect(submitted).toEqual([])
})

test('website migration opens the site parent before creating public', async ({ page }) => {
  const writes = await fixture(page, { content: true })
  const rootId = 'whaledeck.files.sites'
  const path = siteId.replace(/-/g, '')
  await page.route('**/api/v1/websites/' + siteId, (route) =>
    route.fulfill({
      json: {
        draft: { ...draft, contentRootId: rootId },
        publishedDraft: null,
        publishedVersion: 0,
        hostVersion: 1,
        hostBusy: false,
        activePublication: null,
        latestPublication: null,
      },
    }),
  )
  await page.route('**/api/v1/files/roots', (route) =>
    route.fulfill({
      json: [
        {
          id: rootId,
          name: '网站文件',
          actions: [
            'files-list',
            'files-stat',
            'files-mutate',
            'files-upload',
            'files-archive',
            'files-download',
            'files-tree-unpack',
          ],
        },
      ],
    }),
  )
  await page.route('**/api/v1/files/entry?**', (route) => {
    if (new URL(route.request().url()).searchParams.get('path') !== path) return route.fallback()
    return route.fulfill({
      json: {
        kind: 'Directory',
        name: path,
        mode: '0755',
        version: 'D'.repeat(64),
        isProtected: false,
      },
    })
  })
  await page.route('**/api/v1/files/entries?**', (route) =>
    route.fulfill({ json: { entries: [], nextCursor: '', version: 'E'.repeat(64) } }),
  )
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).click()
  await page.getByRole('button', { name: '核对内容准备' }).click()
  await expect(page.getByRole('button', { name: '预览新建目录' })).toBeVisible()
  const listing = page.waitForRequest(
    (req) => new URL(req.url()).pathname === '/api/v1/files/entries',
  )
  await page.getByRole('button', { name: '迁移网站文件' }).click()
  const query = new URL((await listing).url()).searchParams
  expect(query.get('rootId')).toBe(rootId)
  expect(query.get('path')).toBe(path)
  await expect(page.getByRole('region', { name: '迁移网站文件' })).toBeVisible()
  expect(writes).toEqual([])
})

test('migration manifest binds only the saved new site to its archive', async ({ page }) => {
  const submitted = await fixture(page, { limits: 'supported' })
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).click()
  const [file] = await Promise.all([
    page.waitForEvent('download'),
    page.getByRole('button', { name: '导出草稿路由' }).click(),
  ])
  const routing = JSON.parse(await readFile(await file.path(), 'utf8'))
  await file.delete()
  const archive = { bytes: 2048, sha256: 'A'.repeat(64), draftVersion: 3 }
  const manifest = { format: 'whaledeck.static-migration.v1', routing, archive }
  const [chooser] = await Promise.all([
    page.waitForEvent('filechooser'),
    page.getByRole('button', { name: '导入路由草稿' }).click(),
  ])
  await chooser.setFiles({
    name: 'migration.json',
    mimeType: 'application/json',
    buffer: Buffer.from(JSON.stringify(manifest, null, 2)),
  })
  const editor = page.getByRole('region', { name: '编辑网站草稿' })
  await expect(editor).toContainText(archive.sha256)
  const saved = () =>
    page.evaluate(() =>
      JSON.parse(sessionStorage.getItem('whaledeck-site-archive-bindings-v1') || 'null'),
    )
  expect(await saved()).toBeNull()
  await editor.getByText('127.0.0.1:8088', { exact: true }).click()
  await editor.getByRole('button', { name: '保存草稿' }).click()
  await expect.poll(() => submitted.length).toBe(1)
  const id = submitted[0]!.path.split('/')[1]!.replace(/-/g, '')
  await expect.poll(saved).toEqual({ subject: 'preview-user', items: { [id]: archive } })
})
