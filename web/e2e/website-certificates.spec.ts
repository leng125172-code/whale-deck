import { expect, test, type Page } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'
import type { CertificateEntry, CertificateResult } from '../src/services/websiteCertificates'

async function fixture(page: Page, lost = false, csrfReady?: Promise<void>) {
  const entries: CertificateEntry[] = []
  const writes: { method: string; body: Record<string, unknown>; key: string }[] = []
  const receipts = new Map<string, CertificateResult>()
  let receiptReads = 0
  let denied = false
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname.replace('/api/v1/', '')
    if (path === 'auth/csrf' && csrfReady) await csrfReady
    if (path === 'websites/runtime')
      return route.fulfill({ json: { enabled: false, allocation: [] } })
    if (path === 'websites') return route.fulfill({ json: { items: [], nextAfter: null } })
    if (path === 'websites/certificates/expiry')
      return route.fulfill({ json: { checkedAtUtc: new Date().toISOString(), items: [] } })
    if (path === 'websites/certificates')
      return denied
        ? route.fulfill({ status: 403, json: { code: 'FORBIDDEN' } })
        : route.fulfill({ json: { items: entries, nextAfter: null } })
    if (path.startsWith('websites/certificates/changes/')) {
      const receipt = receipts.get(path.split('/').at(-1)!)
      receiptReads++
      return receipt && receiptReads > 1
        ? route.fulfill({ json: receipt })
        : route.fulfill({ status: 404, json: { code: 'NOT_FOUND' } })
    }
    if (path.startsWith('websites/certificates/') && request.method() !== 'GET') {
      const key = request.headers()['idempotency-key']!
      const body = request.postDataJSON() as Record<string, unknown>
      const id = path.split('/')[2]!
      writes.push({ method: request.method(), body, key })
      if (receipts.has(key)) return route.fulfill({ json: receipts.get(key) })
      const old = entries.findIndex((item) => item.certificate.id === id)
      const now = new Date().toISOString()
      const certificate: CertificateEntry['certificate'] = path.endsWith('/delete')
        ? {
            ...entries[old]!.certificate,
            state: 'Deleted',
            version: Number(body.expectedVersion) + 1,
          }
        : {
            id,
            displayName: String(body.displayName),
            origin: path.endsWith('/import') ? 'Imported' : 'SelfSigned',
            version: Number(body.expectedVersion) + 1,
            state: 'Active',
            createdAtUtc: now,
            updatedAtUtc: now,
            information: {
              sha256: 'a'.repeat(64),
              subject: 'CN=certificate.test',
              issuer: 'CN=private QA issuer',
              notBeforeUtc: now,
              notAfterUtc: '2027-12-14T00:00:00Z',
              keyAlgorithm: 'ECDSA',
              keyBits: 256,
              dnsNames: (body.names as string[] | undefined) ?? ['imported.test'],
              ipAddresses: [],
              trustValidated: false,
            },
          }
      if (old >= 0) entries.splice(old, 1)
      if (certificate.state === 'Active') entries.push({ certificate, keyState: 'stored' })
      receipts.set(key, { certificate, replayed: true })
      return lost
        ? route.fulfill({ status: 503, json: { code: 'UPSTREAM_LOST' } })
        : route.fulfill({ json: { certificate, replayed: false } })
    }
    return route.fulfill({ json: configurationResponse(request.url()) ?? [] })
  })
  return {
    writes,
    deny: () => {
      denied = true
    },
  }
}

for (const width of [320, 1440])
  for (const colorScheme of ['light', 'dark'] as const)
    test(`${width}px ${colorScheme}: certificate create, inspect, replace and explicit delete`, async ({
      page,
    }, info) => {
      await page.setViewportSize({ width, height: 1100 })
      await page.emulateMedia({ colorScheme })
      const errors: string[] = []
      page.on('pageerror', (error) => errors.push(error.message))
      const backend = await fixture(page)
      await page.goto('/websites')
      const panel = page.getByRole('region', { name: '网站证书', exact: true })
      await panel.getByRole('button', { name: '添加证书', exact: true }).click()
      const editor = panel.getByRole('region', { name: '保存网站证书', exact: true })
      await expect(editor.getByRole('button', { name: '保存证书', exact: true })).toBeDisabled()
      await editor.getByLabel('证书名称', { exact: true }).fill('本机证书')
      await editor.getByLabel('证书域名或 IP（每行一个）', { exact: true }).fill('certificate.test')
      await editor.getByRole('button', { name: '保存证书', exact: true }).click()
      const row = panel.getByRole(width < 600 ? 'listitem' : 'row').filter({ hasText: '本机证书' })
      await expect(row).toBeVisible()
      expect(backend.writes).toHaveLength(1)
      expect(backend.writes[0]!.body).toEqual({
        displayName: '本机证书',
        expectedVersion: 0,
        names: ['certificate.test'],
        algorithm: 'EcdsaP256',
        days: 30,
      })
      await row.getByRole('button', { name: '查看证书', exact: true }).click()
      await expect(panel.getByRole('region', { name: '网站证书详情' })).toContainText(
        'a'.repeat(64),
      )
      await expect(panel.getByRole('region', { name: '网站证书详情' })).toContainText(
        '尚未验证客户端信任',
      )
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
        width + 1,
      )
      await panel.screenshot({ path: info.outputPath('certificate-public-details.png') })
      await row.getByRole('button', { name: '替换证书', exact: true }).click()
      await expect(editor.getByRole('button', { name: '保存证书', exact: true })).toBeDisabled()
      await editor.getByLabel('证书名称', { exact: true }).fill('替换后的证书')
      await editor.getByText('我确认替换当前保存的证书。', { exact: true }).click()
      await editor.getByRole('button', { name: '保存证书', exact: true }).click()
      const replaced = panel
        .getByRole(width < 600 ? 'listitem' : 'row')
        .filter({ hasText: '替换后的证书' })
      await expect(replaced).toBeVisible()
      expect(backend.writes[1]!.body.expectedVersion).toBe(1)
      await replaced.getByRole('button', { name: '删除', exact: true }).click()
      const deletion = panel.getByRole('region', { name: '删除网站证书' })
      await expect(deletion.getByRole('button', { name: '确认删除证书' })).toBeDisabled()
      await deletion.getByText('我确认删除这张证书。', { exact: true }).click()
      await deletion.getByRole('button', { name: '确认删除证书' }).click()
      await expect(replaced).toHaveCount(0)
      expect(backend.writes).toHaveLength(3)
      expect(backend.writes[2]!.body).toEqual({ expectedVersion: 2, confirmed: true })
      expect(errors).toEqual([])
    })

test('lost import clears private input and queries the original receipt without another write', async ({
  page,
}) => {
  let releaseCsrf!: () => void
  const csrfReady = new Promise<void>((resolve) => {
    releaseCsrf = resolve
  })
  const backend = await fixture(page, true, csrfReady)
  await page.goto('/websites')
  const panel = page.getByRole('region', { name: '网站证书', exact: true })
  await panel.getByRole('button', { name: '添加证书', exact: true }).click()
  await panel.getByText('导入 PEM', { exact: true }).click()
  await panel.getByLabel('证书名称', { exact: true }).fill('导入证书')
  await panel.getByLabel('PEM 证书链', { exact: true }).fill('synthetic-public-input')
  const secret = 'synthetic-private-key-never-in-storage'
  await panel.getByLabel('PEM 私钥', { exact: true }).fill(secret)
  try {
    await panel.getByRole('button', { name: '保存证书', exact: true }).click()
    await expect(panel.getByLabel('PEM 私钥', { exact: true })).toHaveValue('')
    await expect(panel.getByRole('button', { name: '添加证书', exact: true })).toBeDisabled()
    expect(backend.writes).toHaveLength(0)
  } finally {
    releaseCsrf()
  }
  await expect(panel.getByRole('button', { name: '核对证书操作结果' })).toBeVisible()
  expect(backend.writes).toHaveLength(1)
  await panel.getByRole('button', { name: '核对证书操作结果' }).click()
  await expect(panel).toContainText('暂未查到这次操作')
  await expect(panel.getByRole('button', { name: '保存证书', exact: true })).toBeDisabled()
  await panel.getByRole('button', { name: '核对证书操作结果' }).click()
  await expect(panel.getByRole('row').filter({ hasText: '导入证书' })).toBeVisible()
  await expect(panel.getByRole('region', { name: '保存网站证书' })).toHaveCount(0)
  expect(backend.writes).toHaveLength(1)
  expect(
    await page.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage })),
  ).not.toContain(secret)
})

test('current permission rejection clears certificate data and private input', async ({ page }) => {
  const backend = await fixture(page)
  await page.goto('/websites')
  const panel = page.getByRole('region', { name: '网站证书', exact: true })
  await panel.getByRole('button', { name: '添加证书', exact: true }).click()
  await panel.getByText('导入 PEM', { exact: true }).click()
  await panel.getByLabel('PEM 私钥', { exact: true }).fill('synthetic-input-clear-on-denial')
  backend.deny()
  await panel.getByRole('button', { name: '刷新证书', exact: true }).click()
  await expect(panel).toContainText('登录或管理权限已失效')
  await expect(panel.getByRole('region', { name: '保存网站证书' })).toHaveCount(0)
  await expect(panel.getByRole('button', { name: '添加证书', exact: true })).toBeDisabled()
  expect(backend.writes).toHaveLength(0)
})

test('explicit retry reuses the original operation and requires reentering the private key', async ({
  page,
}) => {
  const backend = await fixture(page, true)
  await page.goto('/websites')
  const panel = page.getByRole('region', { name: '网站证书', exact: true })
  await panel.getByRole('button', { name: '添加证书', exact: true }).click()
  await panel.getByText('导入 PEM', { exact: true }).click()
  await panel.getByLabel('证书名称', { exact: true }).fill('重试证书')
  await panel.getByLabel('PEM 证书链', { exact: true }).fill('synthetic-public-input')
  await panel.getByLabel('PEM 私钥', { exact: true }).fill('synthetic-private-input')
  await panel.getByRole('button', { name: '保存证书', exact: true }).click()
  await expect(panel.getByRole('button', { name: '核对证书操作结果' })).toBeVisible()
  await panel.getByRole('button', { name: '核对证书操作结果' }).click()
  await expect(panel.getByRole('button', { name: '重试同一次证书操作' })).toBeDisabled()
  await panel.getByLabel('PEM 私钥', { exact: true }).fill('synthetic-private-input')
  await panel.getByRole('button', { name: '重试同一次证书操作' }).click()
  await expect(panel.getByRole('row').filter({ hasText: '重试证书' })).toHaveCount(1)
  await expect(panel.getByRole('region', { name: '保存网站证书' })).toHaveCount(0)
  expect(backend.writes).toHaveLength(2)
  expect(backend.writes[0]).toEqual(backend.writes[1])
})

for (const width of [320, 1440])
  test(`${width}px: personal expiry notification opens the published certificate revision`, async ({
    page,
  }, info) => {
    await page.setViewportSize({ width, height: 1050 })
    await page.emulateMedia({ colorScheme: width === 320 ? 'dark' : 'light' })
    await fixture(page)
    const now = new Date().toISOString()
    let stopped = false
    await page.route('**/api/v1/notifications/summary', (route) =>
      route.fulfill({ json: { unreadCount: 1, totalCount: 1, snapshotSequence: 1 } }),
    )
    await page.route('**/api/v1/notifications?*', (route) =>
      route.fulfill({
        json: {
          items: [
            {
              id: 'notice',
              sequence: 1,
              sourceKind: 'Certificate',
              messageCode: 'WEBSITE_EXPIRY_DAY',
              title: '网站证书将在 24 小时内到期',
              severity: 'Critical',
              summary: '请尽快换证。',
              occurredAtUtc: now,
              publishedAtUtc: now,
              readAtUtc: null,
              targetPath: '/websites',
            },
          ],
          nextBefore: null,
          snapshotSequence: 1,
        },
      }),
    )
    await page.route('**/api/v1/websites/certificates/expiry', (route) =>
      route.fulfill({
        json: {
          checkedAtUtc: now,
          items: stopped
            ? []
            : [
                {
                  certificateId: '11111111-1111-4111-8111-111111111111',
                  version: 1,
                  displayName: '旧版网站证书',
                  isCurrent: false,
                  stage: 'Day',
                  notAfterUtc: new Date(Date.now() + 3600000).toISOString(),
                  publishedSites: [
                    { siteId: '22222222-2222-4222-8222-222222222222', displayName: '采购单网站' },
                  ],
                },
              ],
        },
      }),
    )
    await page.goto('/host/logs')
    await page.getByRole('button', { name: '通知', exact: true }).click()
    const drawer = page.getByRole('dialog', { name: '消息中心' })
    await expect(drawer).toContainText('网站证书将在 24 小时内到期')
    await drawer.getByRole('button', { name: '查看详情' }).click()
    const due = page.getByRole('region', { name: '证书到期提醒' })
    await expect(due).toContainText('旧版网站证书 · v1')
    await expect(due).toContainText('仍使用旧版的网站：采购单网站')
    await expect(due).toContainText('24 小时内到期')
    await due.screenshot({ path: info.outputPath('expiry.png') })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width + 1,
    )
    stopped = true
    await page.getByRole('button', { name: '刷新证书' }).click()
    await expect(due).toHaveCount(0)
  })

for (const lost of [false, true])
  test(`Saving an issued order requires confirmation and can be checked after a lost response (${lost})`, async ({
    page,
  }) => {
    await fixture(page)
    if (lost) await page.setViewportSize({ width: 320, height: 920 })
    const order = {
      id: '11111111-1111-4111-8111-111111111111',
      siteId: '22222222-2222-4222-8222-222222222222',
      certificateId: '33333333-3333-4333-8333-333333333333',
      expectedCertificateVersion: 2,
      publishedVersion: 3,
      domains: ['acme.example.test'],
      state: 'Issued',
      updatedAtUtc: '2026-12-15T00:00:00Z',
    }
    const submitted: unknown[] = []
    await page.route('**/api/v1/websites/certificates/acme**', async (route) => {
      const request = route.request()
      if (request.method() === 'GET')
        return route.fulfill({ json: { items: [order], nextAfter: null } })
      submitted.push({
        key: request.headers()['idempotency-key'],
        body: request.postDataJSON(),
        path: new URL(request.url()).pathname,
      })
      order.state = 'Stored'
      if (lost) return route.fulfill({ status: 503, json: { code: 'UPSTREAM_LOST' } })
      return route.fulfill({
        json: {
          certificate: { id: order.certificateId, origin: 'Acme', version: 3, state: 'Active' },
          replayed: false,
        },
      })
    })
    await page.goto('/websites')
    await page.getByRole('button', { name: '查看签发订单' }).click()
    const section = page.getByRole('region', { name: 'ACME 签发订单' })
    await section.getByRole('button', { name: '保存到证书库' }).click()
    await expect(section).toContainText('第 2 版')
    await section.getByLabel('订单证书名称').fill('新证书')
    if (lost) expect(await section.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
    expect(submitted).toHaveLength(0)
    await section.getByRole('button', { name: '确认保存证书' }).click()
    if (lost) {
      await expect(section).toContainText('暂时无法确认')
      await expect(section.getByRole('button', { name: '确认保存证书' })).toBeDisabled()
      await section.getByRole('button', { name: '刷新订单' }).click()
    }
    await expect(section).toContainText('已保存')
    await expect(section.getByRole('button', { name: '保存到证书库' })).toHaveCount(0)
    expect(submitted).toEqual([
      {
        key: order.id,
        path: `/api/v1/websites/certificates/acme/${order.id}/store`,
        body: {
          certificateId: order.certificateId,
          expectedVersion: 2,
          displayName: '新证书',
          confirmed: true,
        },
      },
    ])
  })

test('Unconfirmed orders cannot be saved and the panel forgets them when access expires', async ({
  page,
}) => {
  await fixture(page)
  let denied = false
  await page.route('**/api/v1/websites/certificates/acme**', (route) =>
    denied
      ? route.fulfill({ status: 403, json: { code: 'FORBIDDEN' } })
      : route.fulfill({
          json: {
            items: [
              {
                id: '11111111-1111-4111-8111-111111111111',
                siteId: '22222222-2222-4222-8222-222222222222',
                certificateId: '33333333-3333-4333-8333-333333333333',
                state: 'Submitting',
                expectedCertificateVersion: 0,
                publishedVersion: 1,
                updatedAtUtc: '2026-12-15T00:00:00Z',
                domains: ['private.example.test'],
              },
            ],
            nextAfter: null,
          },
        }),
  )
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看签发订单' }).click()
  await expect(page.getByText('private.example.test')).toBeVisible()
  await expect(page.getByRole('button', { name: '保存到证书库' })).toHaveCount(0)
  denied = true
  await page.getByRole('button', { name: '刷新订单' }).click()
  await expect(page.getByText(/登录或管理权限已失效/)).toBeVisible()
  await expect(page.getByText('private.example.test')).toHaveCount(0)
  await expect(page.getByRole('region', { name: 'ACME 签发订单' })).toHaveCount(0)
})

test('ACME local closure needs confirmation and never submits a replacement after a lost response', async ({
  page,
}) => {
  await fixture(page)
  await page.setViewportSize({ width: 320, height: 850 })
  const order = {
    id: '11111111-1111-4111-8111-111111111111',
    siteId: '22222222-2222-4222-8222-222222222222',
    certificateId: '33333333-3333-4333-8333-333333333333',
    state: 'Submitting',
    expectedCertificateVersion: 0,
    publishedVersion: 1,
    domains: ['one.example.test'],
    updatedAtUtc: '2025-01-01T00:00:00Z',
    closeAfterUtc: '2025-01-01T00:10:00Z',
  }
  let posts = 0
  await page.route('**/api/v1/websites/certificates/acme**', async (route) => {
    const req = route.request()
    if (req.method() === 'GET') return route.fulfill({ json: { items: [order], nextAfter: null } })
    posts++
    expect(new URL(req.url()).pathname).toBe(`/api/v1/websites/certificates/acme/${order.id}/close`)
    expect(req.headers()['idempotency-key']).toBe(order.id)
    expect(req.postDataJSON()).toEqual({
      certificateId: order.certificateId,
      expectedState: 'Submitting',
      confirmed: true,
    })
    order.state = 'Closed'
    return route.fulfill({ status: 503, json: { code: 'UPSTREAM_LOST' } })
  })
  await page.goto('/websites')
  await page.getByRole('button', { name: '查看签发订单' }).click()
  const section = page.getByRole('region', { name: 'ACME 签发订单' })
  await expect(section.getByRole('button', { name: '核对原订单' })).toHaveCount(0)
  const close = section.getByRole('button', { name: '关闭本地申请' })
  await close.click()
  await expect(section).toContainText('签发机构那边的订单不会被取消')
  await section.getByRole('button', { name: '取消' }).click()
  expect(posts).toBe(0)
  await close.click()
  await section.getByRole('button', { name: '确认关闭并删除私钥' }).click()
  await expect(close).toBeDisabled()
  await section.getByRole('button', { name: '刷新订单' }).click()
  await expect(section).toContainText('本地已关闭')
  await expect(close).toHaveCount(0)
  expect(posts).toBe(1)
})

test('ACME renewal requires consent, handles a lost reply and stops on the current revision', async ({
  page,
}) => {
  await fixture(page)
  await page.setViewportSize({ width: 320, height: 900 })
  const order = {
    id: '11111111-1111-4111-8111-111111111111',
    siteId: '22222222-2222-4222-8222-222222222222',
    certificateId: '33333333-3333-4333-8333-333333333333',
    state: 'Stored',
    expectedCertificateVersion: 2,
    publishedVersion: 1,
    updatedAtUtc: '2026-12-15T00:00:00Z',
    domains: ['site.example.test'],
  }
  let renewal: { revision: number; state: string; dueAtUtc: string | null } = {
    revision: 0,
    state: 'Disabled',
    dueAtUtc: null,
  }
  const requests: unknown[] = []
  await page.route('**/api/v1/websites/certificates/acme**', async (route) => {
    const request = route.request()
    if (request.method() === 'GET')
      return route.fulfill({
        json: {
          items: [
            { ...order, renewal },
            { ...order, id: order.siteId, expectedCertificateVersion: 1, renewal: null },
          ],
          nextAfter: null,
        },
      })
    expect(new URL(request.url()).pathname).toBe(
      `/api/v1/websites/certificates/acme/${order.id}/renewal`,
    )
    expect(request.headers()['idempotency-key']).toBe(order.id)
    requests.push(request.postDataJSON())
    if (requests.length === 1) {
      renewal = { revision: 1, state: 'Scheduled', dueAtUtc: '2027-01-15T00:00:00Z' }
      return route.fulfill({ status: 503, json: { code: 'UPSTREAM_LOST' } })
    }
    renewal = { revision: 2, state: 'Disabled', dueAtUtc: null }
    return route.fulfill({ json: renewal })
  })
  await page.goto('/websites')
  const button = (name: string) => page.getByRole('button', { name, exact: true })
  await button('查看签发订单').click()
  await expect(button('开启自动续期')).toHaveCount(1)
  await button('开启自动续期').click()
  const region = page.getByRole('region', { name: 'ACME 签发订单' })
  await expect(region).toContainText('退出登录后')
  await expect(region).toContainText('网站仍使用原版本')
  expect(await region.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true)
  await region.getByRole('button', { name: '取消' }).click()
  expect(requests).toHaveLength(0)
  await button('开启自动续期').click()
  await button('确认开启续期').click()
  await expect(region).toContainText('无法确认续期设置')
  await expect(button('确认开启续期')).toBeDisabled()
  await button('刷新订单').click()
  await expect(region).toContainText('计划续期时间')
  await button('关闭自动续期').click()
  await button('确认关闭续期').click()
  await expect(region).toContainText('已关闭自动续期')
  const base = { certificateId: order.certificateId, certificateVersion: 3, confirmed: true }
  expect(requests).toEqual([
    { ...base, enabled: true, revision: 0 },
    { ...base, enabled: false, revision: 1 },
  ])
})

for (const interruption of ['network', 'gateway', 'timeout'] as const)
  test(`certificate expiry recovers from one ${interruption} failure without writing`, async ({
    page,
  }) => {
    const backend = await fixture(page)
    let reads = 0
    await page.route('**/api/v1/websites/certificates/expiry', (route) => {
      expect(route.request().method()).toBe('GET')
      reads++
      if (reads === 1 && interruption === 'timeout') return
      if (reads === 1)
        return interruption === 'network'
          ? route.abort('connectionreset')
          : route.fulfill({ status: 503 })
      return route.fulfill({
        json: {
          checkedAtUtc: new Date().toISOString(),
          items: [
            {
              certificateId: '33333333-3333-4333-8333-333333333333',
              displayName: '临时网站',
              version: 2,
              stage: 'Week',
              isCurrent: true,
              publishedSites: [],
              notAfterUtc: new Date(Date.now() + 86400000).toISOString(),
            },
          ],
        },
      })
    })
    await page.goto('/websites')
    await expect(page.getByRole('region', { name: '证书到期提醒' })).toContainText(
      '临时网站 · v2',
      { timeout: 25000 },
    )
    expect(reads).toBe(2)
    expect(backend.writes).toHaveLength(0)
  })

for (const status of [403, 502, 503, 504, 200])
  test(`certificate expiry bounds retries for response ${status}`, async ({ page }) => {
    await fixture(page)
    let reads = 0
    await page.route('**/api/v1/websites/certificates/expiry', (route) => {
      reads++
      return route.fulfill({
        status,
        headers:
          status === 503
            ? { 'Retry-After': '60' }
            : status === 502
              ? { 'Retry-After': new Date(Date.now() + 60000).toUTCString() }
              : {},
        json: {},
      })
    })
    await page.goto('/websites')
    if (status === 403) await expect(page.getByText(/登录或管理权限已失效/)).toBeVisible()
    else await expect(page.getByText(/暂时无法查询证书到期时间/)).toBeVisible()
    await expect.poll(() => reads).toBe(status === 504 ? 2 : 1)
  })
