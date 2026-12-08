import { expect, test, type Page } from '@playwright/test'
import type { TavernCharacter, TavernCharacterDraft } from '../src/services/tavernCharacters'

test.use({ baseURL: process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174' })
const routePath = '/tavern/characters'

async function fixture(page: Page, allowed = true) {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  const rows = new Map<string, TavernCharacter>()
  const writes: { method: string; body: unknown; id: string }[] = []
  let listReads = 0
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request()
    const url = new URL(request.url())
    const path = url.pathname.replace('/api/v1/', '')
    const method = request.method()
    const respond = (json: unknown, status = 200) => route.fulfill({ json, status })
    if (path === 'auth/me')
      return respond({
        subject: 'tavern-browser',
        name: '角色测试用户',
        isAdministrator: false,
        groups: [],
        canUseTavern: allowed,
        permissionExpiresAtUtc: new Date(Date.now() + 3600000).toISOString(),
      })
    if (path === 'auth/csrf')
      return respond({ token: 'browser-fixture', headerName: 'X-XSRF-TOKEN' })
    if (path === 'tavern/characters/access') return respond({ allowed })
    if (path === 'tavern/characters') {
      listReads++
      const query = url.searchParams.get('search') ?? ''
      return respond({
        items: [...rows.values()]
          .filter((row) => row.draft.name.includes(query))
          .map((row) => ({
            id: row.id,
            name: row.draft.name,
            version: row.version,
            updatedAtUtc: row.updatedAtUtc,
          })),
        nextOffset: null,
      })
    }
    if (path.startsWith('tavern/characters/')) {
      const id = path.split('/')[2]!
      const row = rows.get(id)
      if (method === 'GET') return row ? respond(row) : respond({ status: 404 }, 404)
      if (method === 'DELETE') {
        const version = Number(url.searchParams.get('expectedVersion'))
        writes.push({ method, id, body: version })
        if (!row || row.version !== version) return respond({ status: 409 }, 409)
        rows.delete(id)
        return route.fulfill({ status: 204 })
      }
      const body = request.postDataJSON()
      writes.push({ method, id, body })
      const save = (savedId: string, version: number, draft: TavernCharacterDraft) => {
        const value = { id: savedId, version, draft, updatedAtUtc: new Date().toISOString() }
        rows.set(savedId, value)
        return respond(value, version === 1 ? 201 : 200)
      }
      if (method === 'POST' && path.endsWith('/copies')) {
        if (!row || row.version !== body.sourceVersion || rows.has(body.id))
          return respond({ status: 409 }, 409)
        return save(body.id, 1, { ...row.draft, name: body.name })
      }
      if (method === 'PUT' && (row?.version ?? 0) === body.expectedVersion)
        return save(id, body.expectedVersion + 1, body.draft)
      return respond({ status: 409 }, 409)
    }
    return respond(path.startsWith('notifications') ? { items: [], unreadCount: 0 } : [])
  })
  return { writes, rows, listReads: () => listReads }
}

for (const [width, colorScheme] of [
  [320, 'dark'],
  [1440, 'light'],
] as const) {
  test(`${width}px ${colorScheme}: create, rename, copy and delete an owned character`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 900 })
    await page.emulateMedia({ colorScheme })
    const control = await fixture(page)
    await page.goto(routePath)
    await page.getByRole('button', { name: '新建角色' }).click()
    await page.getByLabel('名称', { exact: true }).fill('山间来客')
    await page.getByLabel('人物描述', { exact: true }).fill('私有角色正文')
    await page.getByRole('button', { name: '添加备选开场白' }).click()
    await page.getByLabel('备选开场白 1', { exact: true }).fill('你好')
    await page.getByRole('button', { name: '保存角色' }).click()
    await expect(page.getByRole('button', { name: '山间来客', exact: true })).toBeVisible()
    const id = control.writes[0]!.id
    await page.getByLabel('名称', { exact: true }).fill('茶馆来客')
    await page.getByRole('button', { name: '保存角色' }).click()
    await expect(page.getByRole('button', { name: '茶馆来客', exact: true })).toBeVisible()
    await page.getByRole('button', { name: '复制角色' }).click()
    await page.getByLabel('名称', { exact: true }).fill('另一个来客')
    await page.getByRole('button', { name: '保存角色' }).click()
    await expect(page.getByRole('button', { name: '另一个来客', exact: true })).toBeVisible()
    await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('私有角色正文')
    await expect(page.getByLabel('备选开场白 1', { exact: true })).toHaveValue('你好')
    await page.screenshot({ path: `test-results/tavern-characters-${width}-${colorScheme}.png` })
    await page.getByRole('button', { name: '删除角色' }).click()
    await page
      .getByRole('dialog', { name: '删除角色' })
      .getByRole('button', { name: '删除', exact: true })
      .click()
    await expect(page.getByRole('button', { name: '另一个来客', exact: true })).toHaveCount(0)
    await expect(page.getByRole('button', { name: '茶馆来客', exact: true })).toBeVisible()
    expect(control.writes.map((row) => row.method)).toEqual(['PUT', 'PUT', 'POST', 'DELETE'])
    expect(control.writes.slice(0, 3).map((row) => row.id)).toEqual([id, id, id])
    expect(control.writes[3]!.id).not.toBe(id)
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  })
}

test('a denied deep link does not read or write any characters', async ({ page }) => {
  const control = await fixture(page, false)
  await page.goto(routePath)
  await expect(page.getByText('当前账号没有酒馆使用权限')).toBeVisible()
  await expect(page.getByRole('button', { name: '新建角色' })).toHaveCount(0)
  expect(control.listReads()).toBe(0)
  expect(control.writes).toEqual([])
})
