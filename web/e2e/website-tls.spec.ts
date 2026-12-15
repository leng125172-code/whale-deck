import { expect, test, type Page } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

const errorsByPage = new WeakMap<Page, string[]>()
test.afterEach(({ page }) => expect(errorsByPage.get(page) ?? []).toEqual([]))

const siteId = '11111111-1111-4111-8111-111111111111'
const certificateId = '33333333-3333-4333-8333-333333333333'
const http = { address: '127.0.0.1', port: 8088 }
const https = { address: '127.0.0.1', port: 8443 }
const selection = {
  certificateId,
  certificateVersion: 1,
  publicSha256: 'd'.repeat(64),
  listeners: [https],
}
const initial = {
  siteId,
  displayName: '白色小站',
  contentRootId: 'site-content',
  routing: { id: siteId, listeners: [http, https], hostnames: ['site.example'], isDefault: false },
  version: 3,
  catalogRevision: 8,
  state: 'Draft',
  createdAtUtc: '2026-12-13T00:00:00Z',
  updatedAtUtc: '2026-12-13T00:00:00Z',
}
async function fixture(
  page: Page,
  options: {
    existingTls?: boolean
    unsupported?: boolean
    mismatch?: boolean
    redirect?: boolean
    redirectUnsupported?: boolean
    redirectMismatch?: boolean
    certificateDelay?: Promise<void>
  } = {},
) {
  const errors: string[] = []
  errorsByPage.set(page, errors)
  page.on('pageerror', (error) => errors.push(error.message))
  const redirect = { hostname: 'site.example', port: 8443, statusCode: 308 }
  let current = {
    ...initial,
    routing: { ...initial.routing, httpsRedirect: options.redirect ? redirect : undefined },
    tls: options.existingTls ? selection : null,
  }
  let plan: Record<string, unknown> | null = null
  const mutations: { path: string; body: Record<string, unknown> }[] = []
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname.replace('/api/v1/', '')
    if (path === 'websites/runtime')
      return route.fulfill({
        json: {
          enabled: true,
          allocation: [http, https],
          supportsTls: !options.unsupported,
          supportsHttpsRedirect: !options.unsupported && !options.redirectUnsupported,
        },
      })
    if (path === 'websites/certificates') {
      if (options.certificateDelay) await options.certificateDelay
      return route.fulfill({
        json: {
          items: [
            {
              certificate: {
                id: certificateId,
                displayName: '小站证书',
                version: 2,
                state: 'Active',
                origin: 'SelfSigned',
                information: {
                  notBeforeUtc: '2026-01-01T00:00:00Z',
                  notAfterUtc: '2099-01-01T00:00:00Z',
                  dnsNames: ['site.example'],
                  ipAddresses: [],
                  trustValidated: false,
                  sha256: 'd'.repeat(64),
                  keyAlgorithm: 'ECDSA',
                  keyBits: 256,
                  subject: 'site.example',
                  issuer: 'site.example',
                },
              },
              keyState: 'stored',
            },
            {
              certificate: {
                id: '44444444-4444-4444-8444-444444444444',
                displayName: '无密钥证书',
                version: 1,
                state: 'Active',
                information: {
                  dnsNames: [],
                  ipAddresses: [],
                  sha256: 'e'.repeat(64),
                  keyAlgorithm: 'ECDSA',
                  keyBits: 256,
                  subject: 'unavailable',
                  issuer: 'unavailable',
                  trustValidated: false,
                  notBeforeUtc: '2026-01-01T00:00:00Z',
                  notAfterUtc: '2099-01-01T00:00:00Z',
                },
              },
              keyState: 'unavailable',
            },
          ],
          nextAfter: null,
        },
      })
    }
    if (request.method() === 'GET') {
      if (path === 'websites') return route.fulfill({ json: { items: [current], nextAfter: null } })
      if (path === `websites/${siteId}`)
        return route.fulfill({
          json: {
            draft: current,
            publishedDraft: options.existingTls ? { ...initial, tls: selection } : initial,
            publishedVersion: 2,
            hostVersion: 4,
            hostBusy: false,
            activePublication: null,
            latestPublication: null,
          },
        })
      if (path.startsWith('websites/publications/'))
        return route.fulfill({
          json: {
            id: plan!.id,
            siteId,
            action: 'Publish',
            state: 'Applied',
            version: 2,
            expectedPublishedVersion: 2,
            expectedHostVersion: 4,
            resultCode: null,
            replayed: false,
          },
        })
      return route.fulfill({ json: configurationResponse(request.url()) ?? [] })
    }
    const body = request.postDataJSON()
    mutations.push({ path, body })
    if (path.endsWith('/draft')) {
      current = {
        ...current,
        displayName: body.displayName,
        version: current.version + 1,
        routing: {
          id: siteId,
          listeners: body.listeners,
          hostnames: body.hostnames,
          httpsRedirect: body.httpsRedirect,
          isDefault: body.isDefault,
        },
        tls: body.tls ? { ...body.tls, publicSha256: 'd'.repeat(64) } : null,
      }
      return route.fulfill({
        json: { draft: current, revisionId: 'synthetic-revision', replayed: false },
      })
    }
    if (path.endsWith('/publication-plans')) {
      plan = {
        id: '22222222-2222-4222-8222-222222222222',
        siteId,
        ...body,
        state: 'Ready',
        expiresAtUtc: new Date(Date.now() + 60000).toISOString(),
        confirmation: 'synthetic-memory-only-approval',
        notice: '发布后替换本站配置。',
        httpsRedirect: options.redirectMismatch
          ? { ...redirect, port: 9443 }
          : current.routing.httpsRedirect,
        ...(current.tls
          ? {
              tls: {
                ...current.tls,
                certificateVersion: options.mismatch ? 9 : current.tls.certificateVersion,
              },
            }
          : {}),
      }
      return route.fulfill({ json: plan })
    }
    if (path.endsWith('/confirm'))
      return route.fulfill({
        status: 202,
        json: {
          id: plan!.id,
          siteId,
          action: 'Publish',
          state: 'Queued',
          version: 1,
          expectedPublishedVersion: 2,
          expectedHostVersion: 4,
          resultCode: null,
          replayed: false,
        },
      })
    return route.fulfill({ json: {} })
  })
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看', exact: true }).first().click()
  await expect(page.getByRole('region', { name: '网站详情' })).toBeVisible()
  return mutations
}
async function chooseCurrent(page: Page) {
  const editor = page.getByRole('region', { name: 'HTTPS 设置' })
  await expect(editor.getByRole('combobox', { name: 'HTTPS 证书', exact: true })).toBeEnabled()
  await editor.locator('.el-select').click()
  await expect(page.getByRole('option', { name: '无密钥证书', exact: false })).toHaveCount(0)
  await page.getByRole('option', { name: '小站证书 · v2' }).click()
}
for (const sample of [
  { width: 1440, dark: false, suffix: 'light-wide' },
  { width: 1440, dark: true, suffix: 'dark-wide' },
  { width: 390, dark: true, suffix: 'dark-narrow' },
])
  test(`HTTPS editor and server-bound approval ${sample.suffix}`, async ({ page }) => {
    await page.setViewportSize({ width: sample.width, height: 1000 })
    if (sample.dark) await page.addInitScript(() => localStorage.setItem('whaledeck-theme', 'dark'))
    const mutations = await fixture(page)
    await page.getByRole('button', { name: '编辑草稿', exact: true }).click()
    const editor = page.getByRole('region', { name: 'HTTPS 设置' })
    await editor.getByText('启用 HTTPS', { exact: true }).click()
    await expect(editor.getByRole('checkbox', { name: '启用 HTTPS' })).toBeChecked()
    await expect(page.getByRole('button', { name: '保存草稿', exact: true })).toBeDisabled()
    await chooseCurrent(page)
    await editor.getByText('127.0.0.1:8088', { exact: true }).click()
    await expect(
      editor.getByRole('checkbox', { name: '127.0.0.1:8088', exact: true }),
    ).not.toBeChecked()
    await editor.getByText('127.0.0.1:8443', { exact: true }).click()
    await expect(
      editor.getByRole('checkbox', { name: '127.0.0.1:8443', exact: true }),
    ).toBeChecked()
    await page.getByRole('button', { name: '保存草稿', exact: true }).click()
    await expect(page.getByRole('region', { name: '网站详情' })).toBeVisible()
    const save = mutations.find((entry) => entry.path.endsWith('/draft'))!
    expect(save.body.tls).toEqual({ certificateId, certificateVersion: 2, listeners: [https] })
    await page.getByRole('button', { name: '预览发布', exact: true }).click()
    const approval = page.getByRole('region', { name: '发布确认' })
    await expect(approval).toContainText('HTTPS · 证书版本 2')
    await expect(approval).toContainText(certificateId)
    await expect(page.getByRole('button', { name: '确认执行', exact: true })).toBeDisabled()
    await approval.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
    await expect(approval.getByRole('checkbox')).toBeChecked()
    await expect(page.getByRole('button', { name: '确认执行', exact: true })).toBeEnabled()
    if (process.env.WHALEDECK_TLS_SCREENSHOT_DIR)
      await page.screenshot({
        path: `${process.env.WHALEDECK_TLS_SCREENSHOT_DIR}/${sample.suffix}.png`,
        fullPage: true,
      })
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(
      true,
    )
    await page.getByRole('button', { name: '确认执行', exact: true }).click()
    expect(mutations.filter((entry) => entry.path.endsWith('/confirm'))).toHaveLength(1)
  })
test('editing an old revision never silently selects the latest certificate', async ({ page }) => {
  const mutations = await fixture(page, { existingTls: true })
  await page.getByRole('button', { name: '编辑草稿', exact: true }).click()
  await expect(page.getByRole('button', { name: '保存草稿', exact: true })).toBeDisabled()
  await chooseCurrent(page)
  await page.getByRole('button', { name: '保存草稿', exact: true }).click()
  await expect.poll(() => mutations.filter((entry) => entry.path.endsWith('/draft')).length).toBe(1)
  expect((mutations[0]!.body.tls as { certificateVersion: number }).certificateVersion).toBe(2)
})
test('an unsupported Agent preserves existing TLS and blocks editing and publication', async ({
  page,
}) => {
  const mutations = await fixture(page, { existingTls: true, unsupported: true })
  await expect(page.getByRole('button', { name: '编辑草稿', exact: true })).toBeDisabled()
  await expect(page.getByRole('button', { name: '预览发布', exact: true })).toBeDisabled()
  await expect(page.getByRole('button', { name: '预览停用', exact: true })).toBeDisabled()
  await expect(page.getByRole('region', { name: '网站详情' })).toContainText('HTTPS · 证书版本 1')
  expect(mutations).toHaveLength(0)
})
test('a mismatched server revision cannot be confirmed', async ({ page }) => {
  const mutations = await fixture(page, { existingTls: true, mismatch: true })
  await page.getByRole('button', { name: '预览发布', exact: true }).click()
  const approval = page.getByRole('region', { name: '发布确认' })
  await expect(approval).toContainText('无法确认 HTTPS 证书版本')
  await approval.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
  await expect(approval.getByRole('checkbox')).toBeChecked()
  await expect(page.getByRole('button', { name: '确认执行', exact: true })).toBeDisabled()
  expect(mutations.filter((entry) => entry.path.endsWith('/confirm'))).toHaveLength(0)
})

// A wrapper click can finish while ElSelect's inner input is still disabled.
// Wait for the control to be usable before choosing a certificate.
test('certificate loading keeps selection disabled until the list is ready', async ({ page }) => {
  let release: () => void = () => {}
  const delayed = new Promise<void>((resolve) => {
    release = resolve
  })
  try {
    const mutations = await fixture(page, { certificateDelay: delayed })
    await page.getByRole('button', { name: '编辑草稿', exact: true }).click()
    const editor = page.getByRole('region', { name: 'HTTPS 设置' })
    await editor.getByText('启用 HTTPS', { exact: true }).click()
    const input = editor.getByRole('combobox', { name: 'HTTPS 证书', exact: true })
    await expect(input).toBeDisabled()
    await editor.locator('.el-select').click()
    release()
    await expect(input).toBeEnabled()
    await expect(page.getByRole('option', { name: '小站证书 · v2', exact: true })).toHaveCount(0)
    await chooseCurrent(page)
    await expect(editor.locator('.el-select')).toContainText('小站证书 · v2')
    await editor.getByText('127.0.0.1:8088', { exact: true }).click()
    await editor.getByText('127.0.0.1:8443', { exact: true }).click()
    await page.getByRole('button', { name: '保存草稿', exact: true }).click()
    await expect(page.getByRole('region', { name: '网站详情' })).toBeVisible()
    const save = mutations.find((entry) => entry.path.endsWith('/draft'))!
    expect(save.body.tls).toEqual({ certificateId, certificateVersion: 2, listeners: [https] })
  } finally {
    release()
  }
})

for (const width of [320, 1440]) {
  test(`HTTPS redirect: edit and verify public destination at ${width}px`, async ({
    page,
  }, info) => {
    await page.setViewportSize({ width, height: 950 })
    if (width === 320)
      await page.addInitScript(() => localStorage.setItem('whaledeck-theme', 'dark'))
    const mutations = await fixture(page, { existingTls: true })
    await page.getByRole('button', { name: '编辑草稿', exact: true }).click()
    await chooseCurrent(page)
    await page.getByText('将 HTTP 请求跳转到 HTTPS', { exact: true }).click()
    const panel = page.getByRole('group', { name: 'HTTP 跳转', exact: true })
    await expect(panel.getByRole('radio', { name: '临时跳转（307）' })).toBeChecked()
    await panel.getByText('永久跳转（308）', { exact: true }).click()
    const tls = page.getByRole('region', { name: 'HTTPS 设置' })
    await tls.getByText('127.0.0.1:8088', { exact: true }).click()
    await expect(panel.getByRole('alert')).toContainText('请保留一个 HTTP 地址')
    const save = page.getByRole('button', { name: '保存草稿', exact: true })
    await expect(save).toBeDisabled()
    await tls.getByText('127.0.0.1:8088', { exact: true }).click()
    await expect(save).toBeEnabled()
    await panel.screenshot({ path: info.outputPath('redirect.png'), animations: 'disabled' })
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(
      true,
    )
    await save.click()
    await expect(page.getByRole('region', { name: '网站详情' })).toContainText(
      'HTTP 永久跳转到 https://site.example:8443（308）',
    )
    expect(mutations[0]!.body.httpsRedirect).toEqual({
      hostname: 'site.example',
      port: 8443,
      statusCode: 308,
    })
    await page.getByRole('button', { name: '预览发布', exact: true }).click()
    const approval = page.getByRole('region', { name: '发布确认' })
    await expect(approval).toContainText('发布后，HTTP 永久跳转到 https://site.example:8443（308）')
    await approval.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
    await expect(page.getByRole('button', { name: '确认执行', exact: true })).toBeEnabled()
  })
}

test('HTTPS redirect: clearing the rule is explicit even if TLS is removed', async ({ page }) => {
  const mutations = await fixture(page, { existingTls: true, redirect: true })
  await page.getByRole('button', { name: '编辑草稿', exact: true }).click()
  await page.getByText('启用 HTTPS', { exact: true }).click()
  const save = page.getByRole('button', { name: '保存草稿', exact: true })
  await expect(save).toBeDisabled()
  await page.getByText('将 HTTP 请求跳转到 HTTPS', { exact: true }).click()
  await save.click()
  await expect.poll(() => mutations.length).toBe(1)
  expect(mutations[0]!.body.httpsRedirect).toEqual({ hostname: '', port: 0, statusCode: 0 })
})

test('HTTPS redirect: old Agent cannot silently discard the redirect', async ({ page }) => {
  const mutations = await fixture(page, {
    existingTls: true,
    redirect: true,
    redirectUnsupported: true,
  })
  await expect(page.getByText('当前 Agent 不支持 HTTPS 跳转，请先升级。')).toBeVisible()
  for (const name of ['编辑草稿', '预览发布', '预览停用'])
    await expect(page.getByRole('button', { name, exact: true })).toBeDisabled()
  expect(mutations).toEqual([])
})

test('HTTPS redirect: changed destination blocks confirmation', async ({ page }) => {
  await fixture(page, { existingTls: true, redirect: true, redirectMismatch: true })
  await page.getByRole('button', { name: '预览发布', exact: true }).click()
  const approval = page.getByRole('region', { name: '发布确认' })
  await expect(approval).toContainText('跳转设置与预览不符')
  await approval.getByText('我已核对以上配置，确认在本机执行', { exact: true }).click()
  await expect(page.getByRole('button', { name: '确认执行', exact: true })).toBeDisabled()
})
