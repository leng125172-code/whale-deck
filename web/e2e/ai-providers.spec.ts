import { expect, test, type Page, type Request } from '@playwright/test'
import type { AiRegistry, AiRegistryDraft } from '../src/services/aiProviders'

test.use({ baseURL: process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174' })
async function fixture(page: Page) {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  const state = {
    value: { version: 0, providers: [], connections: [], models: [], purposes: [] } as AiRegistry,
    failSave: 0,
    failCredential: 0,
    credentialProblem: 'AI_PROVIDER_CREDENTIAL_UNAVAILABLE',
    commitThenFail: false,
    failRead: 0,
    writes: 0,
    credentials: 0,
  }
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request(),
      path = new URL(request.url()).pathname.replace('/api/v1/', '')
    if (path === 'auth/me')
      return route.fulfill({
        json: {
          subject: 'ai-browser-owner',
          name: '供应商测试用户',
          groups: [],
          isAdministrator: false,
          canUseTavern: true,
          permissionExpiresAtUtc: new Date(Date.now() + 3600000).toISOString(),
        },
      })
    if (path === 'auth/csrf')
      return route.fulfill({ json: { headerName: 'X-XSRF-TOKEN', token: 'synthetic-ai-csrf' } })
    if (path === 'ai/providers' && request.method() === 'GET')
      return route.fulfill({
        status: state.failRead || 200,
        json: state.failRead ? {} : state.value,
      })
    if (path === 'ai/providers' && request.method() === 'PUT') {
      if (state.failSave) return route.fulfill({ status: state.failSave, json: {} })
      const input = request.postDataJSON() as AiRegistryDraft & {
        expectedVersion: number
        confirmedRemovedIds: string[]
        confirmedRemovedPurposes: string[]
      }
      expect(input.expectedVersion).toBe(state.value.version)
      if (!input.providers.length) {
        expect(input.confirmedRemovedIds).toHaveLength(3)
        expect(input.confirmedRemovedPurposes).toEqual(['chat'])
      }
      state.value = {
        version: state.value.version + 1,
        providers: input.providers.map((definition) => ({ definition, version: 1 })),
        connections: input.connections.map((definition) => ({
          definition,
          version: 1,
          credentialState: 'not-configured',
        })),
        models: input.models.map((definition) => ({
          definition,
          version: 1,
          source: 'manual',
          verificationState: 'unknown',
        })),
        purposes: input.purposes.map((definition) => ({ definition, version: 1 })),
      }
      state.writes++
      return route.fulfill({ json: state.value })
    }
    if (path.endsWith('/credential')) {
      const input = request.postDataJSON()
      expect(input.expectedVersion).toBe(state.value.version)
      if (state.failCredential) {
        if (state.commitThenFail) {
          state.credentials++
          state.value.version++
        }
        return route.fulfill({
          status: state.failCredential,
          json: { code: state.credentialProblem },
        })
      }
      state.credentials++
      state.value.version++
      state.value.connections[0]!.credentialState = input.clear ? 'not-configured' : 'configured'
      return route.fulfill({ json: state.value })
    }
    return route.fulfill({ json: [] })
  })
  return state
}

for (const width of [390, 1440])
  test(`private provider configuration and credential isolation at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 900 })
    const state = await fixture(page)
    await page.goto('/settings/ai/providers')
    if (width === 1440) {
      const theme = page.getByRole('switch', { name: '切换明暗主题' })
      await theme.focus()
      await theme.press('Space')
      await expect(page.locator('html')).toHaveClass(/dark/)
    }
    await expect(page.getByRole('heading', { name: 'AI 供应商', exact: true })).toBeVisible()
    await page.getByRole('button', { name: '添加供应商', exact: true }).click()
    await page.getByLabel('供应商名称', { exact: true }).fill('我的 API')
    await page.getByRole('button', { name: '添加连接', exact: true }).click()
    await page.getByLabel('连接名称', { exact: true }).fill('私有连接')
    await page.getByLabel('服务基础地址', { exact: true }).fill('https://models.example.invalid/v1')
    await expect(
      page.getByRole('button', { name: '保存或替换连接凭据', exact: true }),
    ).toBeDisabled()
    await page.getByRole('button', { name: '添加手填模型', exact: true }).click()
    await page.getByLabel('模型显示名称', { exact: true }).fill('我的显示名称')
    await page.getByLabel('实际模型 ID', { exact: true }).fill('actual-wire-42')
    await page.getByRole('button', { name: '添加 chat 绑定', exact: true }).click()
    let releaseSave!: () => void
    const saveGate = new Promise<void>((resolve) => {
      releaseSave = resolve
    })
    const isSave = (request: Request) =>
      request.method() === 'PUT' && new URL(request.url()).pathname === '/api/v1/ai/providers'
    await page.route('**/api/v1/ai/providers', async (route) => {
      if (isSave(route.request())) await saveGate
      await route.fallback()
    })
    const submitted = page.waitForRequest(isSave)
    const saved = page.waitForResponse((response) => isSave(response.request()))
    await page.getByRole('button', { name: '保存供应商配置', exact: true }).click()
    await submitted
    try {
      await expect(page.getByRole('button', { name: '保存供应商配置', exact: true })).toBeDisabled()
      expect(state.value.version).toBe(0)
    } finally {
      releaseSave()
    }
    expect((await saved).status()).toBe(200)
    await expect(
      page.getByRole('button', { name: '保存或替换连接凭据', exact: true }),
    ).toBeEnabled()
    await expect(page.getByRole('button', { name: '保存供应商配置', exact: true })).toBeDisabled()
    expect(state.value.version).toBe(1)
    expect(state.value.models[0]!.verificationState).toBe('unknown')
    expect(state.value.models[0]!.definition.wireModelId).toBe('actual-wire-42')
    await page.getByRole('button', { name: '保存或替换连接凭据', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '替换连接凭据', exact: true })
    const token = dialog.getByLabel('新 Bearer 凭据', { exact: true })
    await expect(token).toHaveAttribute('type', 'password')
    await token.fill('SYNTHETIC_BROWSER_AI_SECRET')
    await dialog.getByRole('button', { name: '安全保存新凭据', exact: true }).click()
    await expect(dialog).toBeHidden()
    await expect(page.getByText('已安全保存；连接及协议尚未实测。', { exact: true })).toBeVisible()
    expect(JSON.stringify(state.value)).not.toContain('SYNTHETIC_BROWSER_AI_SECRET')
    await page.reload()
    await expect(page.getByLabel('供应商名称', { exact: true })).toHaveValue('我的 API')
    await page.getByLabel('实际模型 ID', { exact: true }).scrollIntoViewIfNeeded()
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    )
    await page.screenshot({ path: testInfo.outputPath('private-provider.png') })
    await page.getByLabel('供应商名称', { exact: true }).fill('冲突草稿')
    state.failSave = 409
    await page.getByRole('button', { name: '保存供应商配置', exact: true }).click()
    await expect(page.getByRole('alert')).toContainText('草稿已保留')
    await expect(page.getByLabel('供应商名称', { exact: true })).toHaveValue('冲突草稿')
    state.failSave = 0
    await page.getByRole('button', { name: '重新加载并放弃草稿', exact: true }).click()
    await expect(page.getByLabel('供应商名称', { exact: true })).toHaveValue('我的 API')
    state.failCredential = 503
    await page.getByRole('button', { name: '保存或替换连接凭据', exact: true }).click()
    await token.fill('SYNTHETIC_FAILED_REPLACEMENT')
    await dialog.getByRole('button', { name: '安全保存新凭据', exact: true }).click()
    await expect(dialog).toBeHidden()
    await expect(page.getByRole('alert')).toContainText('原凭据已保留')
    expect(state.value.version).toBe(2)
    expect(state.credentials).toBe(1)
    state.credentialProblem = 'DEPENDENCY_UNAVAILABLE'
    state.commitThenFail = true
    await page.getByRole('button', { name: '保存或替换连接凭据', exact: true }).click()
    await token.fill('SYNTHETIC_UNCONFIRMED_REPLACEMENT')
    await dialog.getByRole('button', { name: '安全保存新凭据', exact: true }).click()
    await expect(dialog).toBeHidden()
    await expect(page.getByRole('alert')).toContainText('提交结果尚未确认')
    await expect(
      page.getByRole('button', { name: '保存或替换连接凭据', exact: true }),
    ).toBeDisabled()
    expect(state.value.version).toBe(3)
    expect(state.credentials).toBe(2)
    await page.getByRole('button', { name: '重新加载并放弃草稿', exact: true }).click()
    await expect(
      page.getByRole('button', { name: '保存或替换连接凭据', exact: true }),
    ).toBeEnabled()
    await page.getByRole('button', { name: '从草稿删除模型', exact: true }).click()
    await expect(page.getByRole('alert')).toContainText('请先移除或更改')
    await page.getByRole('button', { name: '从草稿删除用途绑定', exact: true }).click()
    await page.getByRole('button', { name: '从草稿删除模型', exact: true }).click()
    await page.getByRole('button', { name: '从草稿删除连接', exact: true }).click()
    await page.getByRole('button', { name: '从草稿删除供应商', exact: true }).click()
    await page.getByRole('button', { name: '确认删除并保存配置', exact: true }).click()
    await expect(
      page.getByText('保存将删除 4 个配置或绑定及连接所含凭据，确认继续？', { exact: true }),
    ).toBeVisible()
    await page.getByRole('button', { name: '确认保存', exact: true }).click()
    await expect(page.getByText('尚未配置供应商。', { exact: true })).toBeVisible()
    expect(state.value.version).toBe(4)
    expect(state.writes).toBe(2)
  })

test('provider permission revocation clears accepted metadata and a typed credential draft', async ({
  page,
}) => {
  const state = await fixture(page)
  const provider = 'e6254499-6d95-4764-bf49-9bcd87634b8c',
    connection = 'e9b28ad1-34fe-4c4f-a3bf-5d869911625c'
  state.value = {
    version: 1,
    providers: [
      {
        version: 1,
        definition: { id: provider, name: 'PRIVATE_PROVIDER', enabled: true, order: 0 },
      },
    ],
    connections: [
      {
        version: 1,
        credentialState: 'unknown',
        definition: {
          id: connection,
          providerId: provider,
          name: 'PRIVATE_CONNECTION',
          kind: 'http',
          protocol: 'chat-completions',
          baseUrl: 'https://example.invalid/v1',
          authentication: 'bearer',
          enabled: true,
          timeoutSeconds: 30,
          concurrency: 2,
        },
      },
    ],
    models: [],
    purposes: [],
  }
  await page.goto('/settings/ai/providers')
  await expect(page.getByLabel('供应商名称', { exact: true })).toHaveValue('PRIVATE_PROVIDER')
  await page.getByRole('button', { name: '保存或替换连接凭据', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '替换连接凭据', exact: true })
  await dialog.getByLabel('新 Bearer 凭据', { exact: true }).fill('SYNTHETIC_REVOKED_DRAFT')
  state.failCredential = 403
  await dialog.getByRole('button', { name: '安全保存新凭据', exact: true }).click()
  await expect(dialog).toBeHidden()
  await expect(page.getByRole('alert')).toContainText('独立的供应商管理授权')
  await expect(page.getByLabel('供应商名称', { exact: true })).toHaveCount(0)
  await expect(page.getByText('PRIVATE_PROVIDER', { exact: true })).toHaveCount(0)
  expect(state.value.version).toBe(1)
  expect(state.credentials).toBe(0)
})
