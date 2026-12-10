import { expect, test, type Page } from '@playwright/test'
import { mkdir, readFile } from 'node:fs/promises'
import { bindingFixture, chooseBinding, saveBinding } from './fixtures/worldbookBindings'
import type {
  TavernWorldBook,
  TavernWorldBookDraft,
  TavernWorldEntry,
} from '../src/services/tavernWorldBooks'

test.use({ baseURL: process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174' })

test('world filters preserve stable deleted tag IDs, explicit imported mapping and conflict drafts at 390px', async ({
  page,
}) => {
  const control = await fixture(page)
  const id = '11111111-3333-4333-8333-111111111111',
    role = '22222222-3333-4333-8333-222222222222',
    tag = '33333333-3333-4333-8333-333333333333'
  const initial = {
    vendor: { keep: '<img src=x onerror=alert(1)>' },
    triggers: ['future-mode'],
    characterFilter: { names: ['avatar-stem'], tags: ['upstream-id'] },
    whaledeckCharacterFilter: {
      version: 1,
      isExclude: false,
      characterIds: [],
      tagIds: [tag],
      mappedUpstream: false,
      future: 42,
    },
  }
  control.books.set(id, {
    id,
    version: 1,
    updatedAtUtc: new Date().toISOString(),
    draft: {
      name: '角色过滤书',
      description: '',
      entries: [{ ...emptyEntry(0), source: structuredClone(initial) }],
    },
  })
  await page.route('**/api/v1/tavern/characters?*', (route) =>
    route.fulfill({
      json: {
        items: [{ id: role, version: 1, name: '筛选旅人', updatedAtUtc: new Date().toISOString() }],
        nextOffset: null,
      },
    }),
  )
  await page.route('**/api/v1/tavern/characters/tags?*', (route) =>
    route.fulfill({ json: ['同名重新创建的标签'] }),
  )
  let deny = false,
    writes = 0
  await page.route('**/api/v1/tavern/worldbooks/tag-references/resolve', (route) => {
    expect(route.request().postDataJSON()).toEqual([tag])
    return route.fulfill({ json: [{ id: tag, name: null, active: false }] })
  })
  await page.route('**/api/v1/tavern/worldbooks/' + id, (route) => {
    if (route.request().method() === 'GET') return route.fallback()
    writes++
    const command = route.request().postDataJSON()
    expect(command.draft.entries[0]).not.toHaveProperty('filterSelection')
    expect(command.draft.entries[0].source).toEqual(initial)
    expect(command.filterBindings).toEqual([
      {
        uid: 0,
        isExclude: false,
        characterIds: [role],
        tagIds: [tag],
        tagNames: [],
        mapImported: true,
      },
    ])
    if (deny) return route.fulfill({ status: 403, json: { code: 'TAVERN_USE_NOT_GRANTED' } })
    if (writes === 1)
      return route.fulfill({ status: 409, json: { code: 'TAVERN_WORLDBOOK_CHANGED' } })
    if (writes === 2)
      return route.fulfill({ status: 400, json: { code: 'TAVERN_WORLD_FILTER_INVALID' } })
    if (writes === 3)
      return route.fulfill({ status: 413, json: { code: 'TAVERN_WORLD_FILTER_LIMIT' } })
    const saved = { ...control.books.get(id)!, version: 2, draft: command.draft }
    saved.draft.entries[0].source.whaledeckCharacterFilter = {
      ...initial.whaledeckCharacterFilter,
      characterIds: [role],
      mappedUpstream: true,
    }
    control.books.set(id, saved)
    return route.fulfill({ json: saved })
  })
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto('/ai/worlds')
  await page.getByRole('button', { name: '角色过滤书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByRole('button', { name: '角色、标签与生成场景过滤 1', exact: true }).click()
  await expect(editor.getByText(/导入的角色名是头像文件标识/)).toBeVisible()
  await expect(editor.getByText('已删除或未映射标签 ' + tag, { exact: true })).toBeVisible()
  await expect(editor.getByText('导入值：future-mode', { exact: true })).toBeVisible()
  const { configureInstalledWorldFilterEntry } =
    await import('../../deploy/validation/installed_tavern_world_filters.mjs')
  await configureInstalledWorldFilterEntry({
    page,
    expect,
    index: 1,
    characters: ['筛选旅人'],
    mapImported: true,
  })
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(
    page.getByText('世界书已变化。草稿和文件保留，请核对已保存结果后重试。', { exact: true }),
  ).toBeVisible()
  await expect(
    editor.getByRole('checkbox', { name: '我已核对，使用以上本地条件映射导入过滤 1', exact: true }),
  ).toBeChecked()
  await expect(editor.getByText('筛选旅人', { exact: true })).toBeVisible()
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
    .toBeLessThanOrEqual(390)
  await test.info().attach('world-filter-390', {
    body: await editor
      .locator('.el-collapse')
      .filter({
        has: page.getByRole('button', { name: '角色、标签与生成场景过滤 1', exact: true }),
      })
      .screenshot({ path: test.info().outputPath('world-filter-390.png') }),
    contentType: 'image/png',
  })
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(
    page.getByText('角色或标签引用无效或已变化。草稿保留，请重新读取候选并核对选择。', {
      exact: true,
    }),
  ).toBeVisible()
  await expect(editor.getByText('筛选旅人', { exact: true })).toBeVisible()
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(
    page.getByText('过滤引用达到上限，请使用已有标签或减少本次选择。草稿保留。', { exact: true }),
  ).toBeVisible()
  await expect(
    editor.getByRole('checkbox', { name: '我已核对，使用以上本地条件映射导入过滤 1', exact: true }),
  ).toBeChecked()
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
  expect(writes).toBe(4)
  expect(control.books.get(id)?.draft.entries[0]?.source?.characterFilter).toEqual(
    initial.characterFilter,
  )
  expect(control.books.get(id)?.draft.entries[0]?.source?.triggers).toEqual(['future-mode'])
  expect(control.books.get(id)?.draft.entries[0]?.source?.vendor).toEqual(initial.vendor)
  // Explicit changes create a transient command again; a current refusal must clear every private draft.
  await expect(editor.getByText('排除所选角色和标签 1', { exact: true })).toBeVisible()
  await editor.getByText('排除所选角色和标签 1', { exact: true }).click()
  deny = true
  await page.unroute('**/api/v1/tavern/worldbooks/' + id)
  await page.route('**/api/v1/tavern/worldbooks/' + id, (route) =>
    route.fulfill({ status: 403, json: { code: 'TAVERN_USE_NOT_GRANTED' } }),
  )
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  await expect(page.getByText('角色过滤书', { exact: true })).toHaveCount(0)
  await expect(page.getByText('筛选旅人', { exact: true })).toHaveCount(0)
})

test('invalid world filters need explicit rebuild and new catalog tags become saved stable references', async ({
  page,
}) => {
  const control = await fixture(page)
  const id = '55555555-5555-4555-8555-555555555555',
    tag = '66666666-6666-4666-8666-666666666666'
  const source = {
    whaledeckCharacterFilter: 3,
    triggers: 'bad-import',
    vendor: { preserved: true },
  }
  control.books.set(id, {
    id,
    version: 1,
    updatedAtUtc: new Date().toISOString(),
    draft: { name: '修复过滤书', description: '', entries: [{ ...emptyEntry(0), source }] },
  })
  await page.route('**/api/v1/tavern/characters?*', (route) =>
    route.fulfill({ json: { items: [], nextOffset: null } }),
  )
  await page.route('**/api/v1/tavern/characters/tags?*', (route) =>
    route.fulfill({ json: ['新过滤标签'] }),
  )
  await page.route('**/api/v1/tavern/worldbooks/tag-references/resolve', (route) =>
    route.fulfill({ json: [{ id: tag, name: '新过滤标签', active: true }] }),
  )
  let writes = 0
  await page.route('**/api/v1/tavern/worldbooks/' + id, (route) => {
    if (route.request().method() !== 'PUT') return route.fallback()
    const command = route.request().postDataJSON()
    expect(command.draft.entries[0].source).toEqual({ ...source, triggers: ['quiet'] })
    expect(command.draft.entries[0]).not.toHaveProperty('filterSelection')
    expect(command.filterBindings).toEqual([
      {
        uid: 0,
        isExclude: false,
        characterIds: [],
        tagIds: [],
        tagNames: ['新过滤标签'],
        mapImported: false,
      },
    ])
    const saved = { ...control.books.get(id)!, version: 2, draft: command.draft }
    saved.draft.entries[0].source.whaledeckCharacterFilter = {
      version: 1,
      isExclude: false,
      characterIds: [],
      tagIds: [tag],
      mappedUpstream: false,
    }
    control.books.set(id, saved)
    writes++
    return route.fulfill({ json: saved })
  })
  await page.goto('/ai/worlds')
  await page.getByRole('button', { name: '修复过滤书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByRole('button', { name: '角色、标签与生成场景过滤 1', exact: true }).click()
  await expect(
    editor.getByText('导入的本地过滤字段无效，原字段仍保留。', { exact: true }),
  ).toBeVisible()
  await expect(
    editor.getByText('导入的生成场景字段无效，原值仍保留。', { exact: true }),
  ).toBeVisible()
  expect(writes).toBe(0)
  await editor.getByRole('button', { name: '重建本地过滤 1', exact: true }).click()
  await editor.getByRole('button', { name: '重置生成场景过滤 1', exact: true }).click()
  const { configureInstalledWorldFilterEntry } =
    await import('../../deploy/validation/installed_tavern_world_filters.mjs')
  await configureInstalledWorldFilterEntry({ page, expect, index: 1, tags: ['新过滤标签'] })
  const modes = editor.getByRole('combobox', { name: '生成场景过滤 1', exact: true })
  await modes.focus()
  await modes.press('ArrowDown')
  await page.getByRole('option', { name: '静默生成', exact: true }).click()
  await modes.press('Escape')
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
  expect(writes).toBe(1)
  await page.reload()
  await page.getByRole('button', { name: '修复过滤书', exact: true }).click()
  await editor.getByRole('button', { name: '角色、标签与生成场景过滤 1', exact: true }).click()
  await expect(editor.getByText('新过滤标签', { exact: true })).toBeVisible()
  await expect(editor.getByText('静默生成', { exact: true })).toBeVisible()
  await expect(
    editor.getByText('导入的本地过滤字段无效，原字段仍保留。', { exact: true }),
  ).toHaveCount(0)
  expect(writes).toBe(1)
})

for (const width of [1440, 390])
  test(`installed filter mapping click retains fresh character and tag choices in nine-entry editor at ${width}px`, async ({
    page,
  }) => {
    const control = await fixture(page)
    const id = 'a1111111-3333-4333-8333-111111111111',
      role = 'b2222222-3333-4333-8333-222222222222'
    const imported = {
      names: ['upstream-avatar-stem'],
      tags: ['upstream-local-tag-id'],
      isExclude: false,
    }
    control.books.set(id, {
      id,
      version: 1,
      updatedAtUtc: new Date().toISOString(),
      draft: {
        name: '九条实装映射回归',
        description: '',
        entries: Array.from({ length: 9 }, (_, uid) => ({
          ...emptyEntry(uid, 'private body'),
          title: '过滤条目 ' + uid,
          source: uid === 0 ? { characterFilter: imported } : {},
        })),
      },
    })
    await page.route('**/api/v1/tavern/characters?*', (route) =>
      route.fulfill({
        json: {
          items: [
            { id: role, version: 1, name: '实装过滤主角', updatedAtUtc: new Date().toISOString() },
          ],
          nextOffset: null,
        },
      }),
    )
    await page.route('**/api/v1/tavern/characters/tags?*', (route) =>
      route.fulfill({ json: ['QA-world-filter-A'] }),
    )
    await page.setViewportSize({ width, height: 900 })
    await page.goto('/ai/worlds')
    await page.getByRole('button', { name: '九条实装映射回归', exact: true }).click()
    const { configureInstalledWorldFilterEntry } =
      await import('../../deploy/validation/installed_tavern_world_filters.mjs')
    await configureInstalledWorldFilterEntry({
      page,
      expect,
      index: 1,
      characters: ['实装过滤主角'],
      tags: ['QA-world-filter-A'],
      mapImported: true,
    })
    const entry = page.getByRole('region', { name: '世界书条目 1', exact: true })
    await expect(entry.getByText('实装过滤主角', { exact: true })).toBeVisible()
    await expect(entry.getByText('QA-world-filter-A', { exact: true })).toBeVisible()
    const saving = page.waitForResponse(
      (response) =>
        response.request().method() === 'PUT' &&
        new URL(response.url()).pathname === '/api/v1/tavern/worldbooks/' + id,
    )
    await page
      .getByRole('region', { name: '世界书编辑器', exact: true })
      .getByRole('button', { name: '保存世界书', exact: true })
      .click()
    await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
    const saved = await saving
    expect(saved.status()).toBe(200)
    const command = saved.request().postDataJSON() as { filterBindings: unknown[] }
    expect(command.filterBindings).toEqual([
      {
        uid: 0,
        isExclude: false,
        characterIds: [role],
        tagIds: [],
        tagNames: ['QA-world-filter-A'],
        mapImported: true,
      },
    ])
  })

const emptyEntry = (uid: number, content = ''): TavernWorldEntry => ({
  uid,
  title: '',
  content,
  keys: [],
  secondaryKeys: [],
  enabled: true,
  constant: false,
  selective: true,
  selectiveLogic: 0,
  order: 100,
  position: 0,
  depth: 4,
  role: 0,
})
async function fixture(
  page: Page,
  allowed = true,
  routing: Pick<Page, 'route' | 'addInitScript'> = page,
) {
  await routing.addInitScript(() => {
    if (location.protocol === 'http:' || location.protocol === 'https:')
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true')
  })
  const books = new Map<string, TavernWorldBook>()
  const writes: { method: string; id: string; body?: unknown }[] = []
  let reads = 0
  await routing.route('**/api/v1/**', async (route) => {
    const request = route.request(),
      url = new URL(request.url()),
      path = url.pathname.replace('/api/v1/', ''),
      method = request.method()
    const respond = (json: unknown, status = 200) => route.fulfill({ json, status })
    if (path === 'auth/me')
      return respond({
        subject: 'worldbook-browser',
        name: '世界书用户',
        isAdministrator: false,
        groups: [],
        canUseTavern: allowed,
        permissionExpiresAtUtc: new Date(Date.now() + 3600000).toISOString(),
      })
    if (path === 'auth/csrf')
      return respond({ token: 'worldbook-browser', headerName: 'X-XSRF-TOKEN' })
    if (path === 'tavern/characters/access') return respond({ allowed, canTransfer: false })
    if (!path.startsWith('tavern/worldbooks')) return respond({ items: [] })
    if (!allowed) return respond({}, 403)
    if (method === 'GET') reads++
    if (path === 'tavern/worldbooks') {
      const query = url.searchParams.get('search')?.toLowerCase() ?? '',
        offset = Number(url.searchParams.get('offset') ?? 0)
      const rows = [...books.values()]
        .filter((book) => book.draft.name.toLowerCase().includes(query))
        .sort((a, b) => a.draft.name.localeCompare(b.draft.name))
      return respond({
        items: rows.slice(offset, offset + 30).map((book) => ({
          id: book.id,
          name: book.draft.name,
          version: book.version,
          entries: book.draft.entries.length,
          updatedAtUtc: book.updatedAtUtc,
        })),
        nextOffset: rows.length > offset + 30 ? offset + 30 : null,
      })
    }
    const [, , id, action] = path.split('/')
    const book = books.get(id!)
    if (method === 'GET' && action === 'export' && book) {
      return route.fulfill({
        contentType: 'application/json',
        body: JSON.stringify({
          ...book.draft.source,
          name: book.draft.name,
          description: book.draft.description,
          entries: Object.fromEntries(
            book.draft.entries.map((entry, index) => [
              entry.uid,
              {
                ...entry.source,
                uid: entry.uid,
                key: entry.keys,
                keysecondary: entry.secondaryKeys,
                comment: entry.title,
                content: entry.content,
                disable: !entry.enabled,
                constant: entry.constant,
                order: entry.order,
                position: entry.position,
                depth: entry.depth,
                role: entry.role,
                displayIndex: index,
              },
            ]),
          ),
        }),
      })
    }
    if (method === 'GET') return book ? respond(book) : respond({}, 404)
    if (method === 'DELETE') {
      if (!book || Number(url.searchParams.get('expectedVersion')) !== book.version)
        return respond({}, 409)
      books.delete(id!)
      writes.push({ method, id: id! })
      return route.fulfill({ status: 204 })
    }
    if (method === 'PUT') {
      let version: number, draft: TavernWorldBookDraft
      if (action === 'import') {
        version = Number(url.searchParams.get('expectedVersion'))
        const source = request.postDataJSON() as {
          name?: string
          description?: string
          entries: Record<
            string,
            {
              uid: number
              key?: string[]
              comment?: string
              content?: string
              displayIndex?: number
              keysecondary?: string[]
              disable?: boolean
              constant?: boolean
              selective?: boolean
              selectiveLogic?: number
              order?: number
              position?: number
              depth?: number
              role?: number
              [key: string]: unknown
            }
          >
          [key: string]: unknown
        }
        draft = {
          name: url.searchParams.get('name')!,
          description: source.description ?? '',
          entries: Object.values(source.entries)
            .sort((a, b) => (a.displayIndex ?? 0) - (b.displayIndex ?? 0))
            .map((entry) => ({
              ...emptyEntry(entry.uid, entry.content),
              title: entry.comment ?? '',
              keys: entry.key ?? [],
              secondaryKeys: entry.keysecondary ?? [],
              enabled: entry.disable !== true,
              constant: entry.constant ?? false,
              selective: entry.selective ?? true,
              selectiveLogic: entry.selectiveLogic ?? 0,
              order: entry.order ?? 100,
              position: entry.position ?? 0,
              depth: entry.depth ?? 4,
              role: entry.role ?? 0,
              source: Object.fromEntries(
                Object.entries(entry).filter(
                  ([key]) =>
                    ![
                      'uid',
                      'key',
                      'keysecondary',
                      'comment',
                      'content',
                      'disable',
                      'constant',
                      'selective',
                      'selectiveLogic',
                      'order',
                      'position',
                      'depth',
                      'role',
                      'displayIndex',
                    ].includes(key),
                ),
              ),
            })),
          source: Object.fromEntries(
            Object.entries(source).filter(
              ([key]) => !['name', 'description', 'entries'].includes(key),
            ),
          ),
        }
      } else {
        const command = request.postDataJSON() as {
          expectedVersion: number
          draft: TavernWorldBookDraft
        }
        version = command.expectedVersion
        draft = command.draft
      }
      if ((book?.version ?? 0) !== version)
        return respond({ code: 'TAVERN_WORLDBOOK_CHANGED' }, 409)
      const result = {
        id: id!,
        version: version + 1,
        draft,
        updatedAtUtc: new Date().toISOString(),
      }
      books.set(id!, result)
      writes.push({ method, id: id!, body: draft })
      return respond(result)
    }
    return respond({}, 404)
  })
  return { books, writes, reads: () => reads }
}

test('world book deep link denies data reads without Tavern access', async ({ page }) => {
  const control = await fixture(page, false)
  await page.goto('/ai/worldbooks')
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  expect(control.reads()).toBe(0)
  expect(control.writes).toHaveLength(0)
})

test('global world book bindings keep ordered choices, cancelled drafts and conflict state until revocation', async ({
  page,
}) => {
  await fixture(page)
  const bindings = await bindingFixture(page)
  await page.goto('/ai/worlds')
  await page.setViewportSize({ width: 390, height: 844 })
  await page.getByRole('button', { name: '全局世界书', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '全局世界书', exact: true })
  await chooseBinding(page, '潮汐资料')
  await chooseBinding(page, '灯塔资料')
  await dialog.getByRole('button', { name: '上移世界书连接 2', exact: true }).click()
  await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  expect(bindings.writes).toHaveLength(0)
  await page.getByRole('button', { name: '全局世界书', exact: true }).click()
  await expect(
    dialog.getByRole('list', { name: '世界书连接顺序', exact: true }).getByRole('listitem').first(),
  ).toContainText('灯塔资料')
  await saveBinding(page, '全局世界书')
  expect(bindings.writes[0]?.bookIds).toEqual(bindings.books.map((book) => book.id).reverse())
  await dialog.getByRole('button', { name: '下移世界书连接 1', exact: true }).click()
  const path = '**/api/v1/tavern/worldbooks/bindings/global/**'
  await page.route(
    path,
    (route) => route.fulfill({ status: 409, json: { code: 'TAVERN_WORLDBOOK_BINDING_CHANGED' } }),
    { times: 1 },
  )
  await dialog.getByRole('button', { name: '保存世界书绑定', exact: true }).click()
  await expect(
    dialog.getByText('绑定或目标已变化。选择草稿已保留，请重新读取后核对。', { exact: true }),
  ).toBeVisible()
  await expect(
    dialog.getByRole('list', { name: '世界书连接顺序', exact: true }).getByRole('listitem').first(),
  ).toContainText('潮汐资料')
  await page.route(path, (route) =>
    route.fulfill({ status: 403, json: { code: 'TAVERN_USE_NOT_GRANTED' } }),
  )
  await dialog.getByRole('button', { name: '保存世界书绑定', exact: true }).click()
  await expect(dialog).toBeHidden()
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  await expect(page.getByText('潮汐资料', { exact: true })).toHaveCount(0)
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
})

test('private world book editor persists ordering, keeps conflict drafts and exports saved entries', async ({
  page,
}) => {
  test.setTimeout(90_000)
  await page.setViewportSize({ width: 320, height: 900 })
  await page.emulateMedia({ colorScheme: 'dark' })
  const control = await fixture(page)
  await page.goto('/ai/worldbooks')
  await page.getByRole('button', { name: '新建世界书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByLabel('世界书名称', { exact: true }).fill('湾岸世界书')
  await editor.getByLabel('世界书说明', { exact: true }).fill('私有说明')
  for (const [index, text] of ['潮汐的说明', '灯塔的说明'].entries()) {
    await editor.getByRole('button', { name: '添加世界书条目', exact: true }).click()
    await editor.getByLabel('条目标题 ' + (index + 1), { exact: true }).fill('标题 ' + (index + 1))
    await editor.getByLabel('条目内容 ' + (index + 1), { exact: true }).fill(text)
    const key = editor.getByLabel('条目关键词 ' + (index + 1), { exact: true })
    await key.fill('触发词 ' + index)
    await key.press('Enter')
  }
  await editor.getByRole('button', { name: '上移条目 2', exact: true }).click()
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
  const id = control.writes[0]!.id
  expect(control.books.get(id)?.draft.entries.map((entry) => entry.uid)).toEqual([1, 0])
  await page.reload()
  await page.getByRole('button', { name: '湾岸世界书', exact: true }).click()
  await expect(editor.getByLabel('条目内容 1', { exact: true })).toHaveValue('灯塔的说明')
  await editor.getByLabel('条目内容 1', { exact: true }).fill('尚未保存的私有内容')
  await expect(editor.getByRole('button', { name: '下载世界书 JSON', exact: true })).toBeDisabled()
  await page.route(
    '**/api/v1/tavern/worldbooks/' + id,
    (route) =>
      route.request().method() === 'PUT'
        ? route.fulfill({ status: 409, json: { code: 'TAVERN_WORLDBOOK_CHANGED' } })
        : route.fallback(),
    { times: 1 },
  )
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(
    page.getByText('世界书已变化。草稿和文件保留，请核对已保存结果后重试。', { exact: true }),
  ).toBeVisible()
  await expect(editor.getByLabel('条目内容 1', { exact: true })).toHaveValue('尚未保存的私有内容')
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
  const downloading = page.waitForEvent('download')
  await editor.getByRole('button', { name: '下载世界书 JSON', exact: true }).click()
  const downloaded = JSON.parse((await readFile((await (await downloading).path())!)).toString())
  expect(downloaded.entries['1'].content).toBe('尚未保存的私有内容')
  expect(downloaded.entries['1'].displayIndex).toBe(0)
  await editor.getByRole('button', { name: '删除世界书', exact: true }).click()
  await page
    .getByRole('dialog', { name: '删除世界书', exact: true })
    .getByRole('button', { name: '取消', exact: true })
    .click()
  expect(control.writes.filter((write) => write.method === 'DELETE')).toHaveLength(0)
  await editor.getByRole('button', { name: '删除世界书', exact: true }).click()
  await page
    .getByRole('dialog', { name: '删除世界书', exact: true })
    .getByRole('button', { name: '删除', exact: true })
    .click()
  await expect(editor).toHaveCount(0)
  expect(control.books.size).toBe(0)
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
})

test('world book imports require confirmation and survive failed replacement until permission loss', async ({
  page,
}) => {
  test.setTimeout(90_000)
  const control = await fixture(page)
  await page.goto('/ai/worldbooks')
  await page.getByRole('button', { name: '导入世界书', exact: true }).waitFor()
  const file = {
    name: 'world.json',
    mimeType: 'application/json',
    buffer: Buffer.from(
      JSON.stringify({
        name: '导入世界',
        vendor: { keep: true },
        entries: { 2: { uid: 2, key: ['海'], content: '保留的导入内容', probability: 37 } },
      }),
    ),
  }
  const input = page.getByLabel('世界书 JSON 文件', { exact: true })
  await input.setInputFiles(file)
  const panel = page.getByRole('dialog', { name: '导入世界书', exact: true })
  await expect(panel.getByRole('button', { name: '确认导入世界书', exact: true })).toBeDisabled()
  await panel.getByRole('button', { name: '取消导入', exact: true }).click()
  expect(control.writes).toHaveLength(0)
  await input.setInputFiles(file)
  await panel.getByText('我已核对，确认导入', { exact: true }).click()
  await panel.getByRole('button', { name: '确认导入世界书', exact: true }).click()
  await expect(panel).toBeHidden()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await expect(editor.getByLabel('条目内容 1', { exact: true })).toHaveValue('保留的导入内容')
  const id = control.writes[0]!.id
  await editor.getByLabel('条目内容 1', { exact: true }).fill('编辑后仍保留导入字段')
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
  const downloading = page.waitForEvent('download')
  await editor.getByRole('button', { name: '下载世界书 JSON', exact: true }).click()
  const exported = JSON.parse((await readFile((await (await downloading).path())!)).toString())
  expect(exported.vendor.keep).toBe(true)
  expect(exported.entries['2'].probability).toBe(37)
  expect(exported.entries['2'].content).toBe('编辑后仍保留导入字段')
  await editor.getByRole('button', { name: '用文件替换世界书', exact: true }).click()
  await input.setInputFiles(file)
  await page.route('**/api/v1/tavern/worldbooks/' + id + '/import?**', (route) =>
    route.fulfill({ status: 409, json: { code: 'TAVERN_WORLDBOOK_CHANGED' } }),
  )
  await panel.getByText('我已核对，确认导入并替换当前世界书', { exact: true }).click()
  await panel.getByRole('button', { name: '确认导入世界书', exact: true }).click()
  await expect(
    panel.getByText('世界书已变化。草稿和文件保留，请核对已保存结果后重试。', { exact: true }),
  ).toBeVisible()
  await expect(panel.getByText(/world.json/)).toBeVisible()
  await page.route('**/api/v1/tavern/worldbooks/' + id + '/import?**', (route) =>
    route.fulfill({ status: 403, json: { code: 'TAVERN_USE_NOT_GRANTED' } }),
  )
  await panel.getByRole('button', { name: '确认导入世界书', exact: true }).click()
  await expect(panel).toBeHidden()
  await expect(editor).toHaveCount(0)
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  await expect(page.getByText('保留的导入内容', { exact: true })).toHaveCount(0)
})

test('world book pagination and search do not discard the open draft', async ({ page }) => {
  const control = await fixture(page)
  for (let index = 0; index < 35; index++) {
    const id = crypto.randomUUID()
    control.books.set(id, {
      id,
      version: 1,
      updatedAtUtc: new Date().toISOString(),
      draft: { name: 'Book ' + String(index).padStart(2, '0'), description: '', entries: [] },
    })
  }
  await page.goto('/ai/worldbooks')
  const list = page.getByRole('region', { name: '世界书列表', exact: true })
  await list.getByRole('button', { name: 'Book 00', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByLabel('世界书说明', { exact: true }).fill('分页时保留的草稿')
  await list.getByRole('button', { name: '更多世界书', exact: true }).click()
  await expect(list.getByRole('button', { name: 'Book 34', exact: true })).toBeVisible()
  await list.getByLabel('搜索世界书', { exact: true }).fill('Book 34')
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  await expect(list.getByRole('button', { name: 'Book 00', exact: true })).toHaveCount(0)
  await expect(editor.getByLabel('世界书说明', { exact: true })).toHaveValue('分页时保留的草稿')
  await list.getByRole('button', { name: 'Book 34', exact: true }).click()
  const confirm = page.getByRole('dialog', { name: '放弃世界书草稿', exact: true })
  await confirm.getByRole('button', { name: '保留草稿', exact: true }).click()
  await expect(editor.getByLabel('世界书说明', { exact: true })).toHaveValue('分页时保留的草稿')
  await page.getByRole('button', { name: '新建世界书', exact: true }).click()
  await confirm.getByRole('button', { name: '保留草稿', exact: true }).click()
  await expect(editor.getByLabel('世界书说明', { exact: true })).toHaveValue('分页时保留的草稿')
  await list.getByRole('button', { name: 'Book 34', exact: true }).click()
  await confirm.getByRole('button', { name: '放弃修改', exact: true }).click()
  await expect(editor.getByLabel('世界书名称', { exact: true })).toHaveValue('Book 34')
  expect(control.writes).toHaveLength(0)
})

test('installed world book helper exercises the complete editor and returns to its chat', async ({
  page,
}, testInfo) => {
  test.setTimeout(90_000)
  page.setDefaultTimeout(7000)
  const control = await fixture(page)
  let delayImportedList = false
  page.on('request', (request) => {
    if (request.method() === 'PUT' && new URL(request.url()).pathname.endsWith('/import'))
      delayImportedList = true
  })
  await page.route('**/api/v1/tavern/worldbooks?**', async (route) => {
    if (delayImportedList && route.request().method() === 'GET') {
      delayImportedList = false
      await new Promise((resolve) => setTimeout(resolve, 1500))
    }
    await route.fallback()
  })
  const conversation = {
    id: '9a11af5a-2454-4adb-acd3-54ee53fba518',
    characterId: '898f170f-cf88-4f81-a1ef-e07051aa0008',
    characterName: '安装脚本角色',
    title: '安装脚本返回的聊天',
    version: 1,
    createdAtUtc: new Date().toISOString(),
    updatedAtUtc: new Date().toISOString(),
  }
  const personas = { version: 0, draft: { personas: [], activeId: null, defaultId: null } }
  await page.route('**/api/v1/ai/conversations**', (route) =>
    route.fulfill({
      json:
        new URL(route.request().url()).pathname === '/api/v1/ai/conversations'
          ? { items: [conversation], nextOffset: null }
          : { conversation, messages: [], before: null },
    }),
  )
  await page.route('**/api/v1/tavern/personas', (route) => route.fulfill({ json: personas }))
  await page.route('**/api/v1/tavern/personas/conversations/*/enter', (route) =>
    route.fulfill({
      json: { settings: personas, conversation, selectedId: null, reason: 'none', choices: [] },
    }),
  )
  const origin = 'http://192.0.2.1:5175'
  const preview = process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174'
  await page.route(origin + '/**', async (route) => {
    const url = new URL(route.request().url())
    if (url.pathname.startsWith('/api/v1/')) return route.fallback()
    const response = await route.fetch({
      url: new URL(url.pathname + url.search, preview).toString(),
    })
    return route.fulfill({ response })
  })
  await page.goto(origin + '/ai/chat/' + conversation.id)
  expect(await page.evaluate(() => window.isSecureContext)).toBe(false)
  await expect(page.getByRole('region', { name: '聊天记录', exact: true })).toBeVisible()
  const { verifyInstalledWorldBooks } =
    await import('../../deploy/validation/installed_tavern_worldbooks.mjs')
  const lab = testInfo.outputPath('installed-helper')
  await mkdir(lab, { recursive: true })
  const read = (target: Page, path: string) =>
    target.evaluate(async (path) => {
      const response = await fetch(path, { credentials: 'same-origin' })
      return { status: response.status, data: await response.json() }
    }, path)
  const proof = await verifyInstalledWorldBooks({ page, read, lab })
  expect(control.books.size).toBe(1)
  expect(proof.opaqueFieldsPreservedAfterEdit).toBe(true)
  expect(proof.explicitReplacement).toBe(true)
  expect(proof.scannerVerified).toBe(false)
  expect(new URL(page.url()).pathname).toBe('/ai/chat/' + conversation.id)
})

test('private world book scan settings preserve conflict drafts and clear on revocation', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page)
  let settings = {
    version: 7,
    draft: { depth: 2, includeNames: true, caseSensitive: false, wholeWords: false },
  }
  let reads = 0,
    writes = 0,
    forbidden = false
  await page.route('**/api/v1/tavern/worldbook-scan-settings', (route) => {
    if (forbidden) return route.fulfill({ status: 403, json: { code: 'TAVERN_USE_NOT_GRANTED' } })
    if (route.request().method() === 'GET') {
      reads++
      return route.fulfill({ json: settings })
    }
    writes++
    const command = route.request().postDataJSON()
    if (command.expectedVersion !== settings.version)
      return route.fulfill({ status: 409, json: { code: 'TAVERN_WORLD_SCAN_CHANGED' } })
    settings = { version: settings.version + 1, draft: command.draft }
    return route.fulfill({ json: settings })
  })
  await page.goto('/ai/worlds')
  await expect(page.getByRole('button', { name: '世界书扫描设置', exact: true })).toBeVisible()
  expect(reads).toBe(0)
  await page.getByRole('button', { name: '世界书扫描设置', exact: true }).click()
  const panel = page.getByRole('dialog', { name: '世界书扫描设置', exact: true })
  const depth = panel.getByRole('spinbutton', { name: '消息扫描深度', exact: true })
  await expect(depth).toHaveValue('2')
  await expect(panel.getByText('角色优先', { exact: true })).toBeVisible()
  await depth.fill('3')
  await depth.press('Tab')
  await panel.getByText('匹配完整词', { exact: true }).click()
  const strategy = panel.getByRole('combobox', { name: '角色与全局世界书优先策略', exact: true })
  for (const label of ['全局优先', '角色优先', '统一按插入顺序']) {
    await strategy.focus()
    await strategy.press('ArrowDown')
    await page.getByRole('option', { name: label, exact: true }).click()
    await strategy.press('Escape')
  }
  await panel.getByRole('button', { name: '保存扫描设置', exact: true }).click()
  await expect(panel.getByText('世界书扫描设置已保存。', { exact: true })).toBeVisible()
  expect(settings).toEqual({
    version: 8,
    draft: {
      depth: 3,
      includeNames: true,
      caseSensitive: false,
      wholeWords: true,
      insertionStrategy: 'evenly',
    },
  })
  await depth.fill('4')
  await depth.press('Tab')
  await panel.getByRole('button', { name: '关闭', exact: true }).click()
  await page.getByRole('button', { name: '世界书扫描设置', exact: true }).click()
  await expect(depth).toHaveValue('4')
  settings = { ...settings, version: 9 }
  await panel.getByRole('button', { name: '保存扫描设置', exact: true }).click()
  await expect(
    panel.getByText('扫描设置已变化。草稿保留，请重新读取后核对。', { exact: true }),
  ).toBeVisible()
  await expect(depth).toHaveValue('4')
  await expect(panel.getByText('统一按插入顺序', { exact: true })).toBeVisible()
  expect(writes).toBe(2)
  await panel.getByRole('button', { name: '重新读取并放弃扫描草稿', exact: true }).click()
  await expect(depth).toHaveValue('3')
  await expect(panel.getByText('统一按插入顺序', { exact: true })).toBeVisible()
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
    .toBeLessThanOrEqual(390)
  await test.info().attach('world-source-strategy-390', {
    body: await panel.screenshot({ path: test.info().outputPath('world-source-strategy-390.png') }),
    contentType: 'image/png',
  })
  forbidden = true
  await panel.getByRole('button', { name: '重新读取并放弃扫描草稿', exact: true }).click()
  await expect(panel).toBeHidden()
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
})

test('world book entry scan overrides preserve vendor fields and persist only explicit edits', async ({
  page,
}) => {
  const control = await fixture(page)
  const id = '4142b520-5cf0-4f22-aeb3-d7789153f2dc'
  control.books.set(id, {
    id,
    version: 1,
    updatedAtUtc: new Date().toISOString(),
    draft: {
      name: '扫描规则书',
      description: '',
      entries: [
        { ...emptyEntry(0, '正文'), source: { vendor: { preserved: true }, caseSensitive: 'bad' } },
      ],
    },
  })
  await page.goto('/ai/worlds')
  await page.getByRole('button', { name: '扫描规则书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByRole('button', { name: '条目扫描选项 1', exact: true }).click()
  await expect(
    editor.getByText('导入的扫描选项含无效值，原字段仍保留；请明确修改后保存。', { exact: true }),
  ).toBeVisible()
  const select = editor.getByRole('combobox', { name: '大小写规则 1', exact: true })
  await select.focus()
  await select.press('ArrowDown')
  await page.getByRole('option', { name: '开启', exact: true }).click()
  await editor.getByText('自定义消息扫描深度 1', { exact: true }).click()
  const depth = editor.getByRole('spinbutton', { name: '消息扫描深度 1', exact: true })
  await depth.fill('3')
  await depth.press('Tab')
  await editor.getByText('Persona 描述 1', { exact: true }).click()
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
  expect(control.books.get(id)?.draft.entries[0]?.source).toEqual({
    vendor: { preserved: true },
    caseSensitive: true,
    scanDepth: 3,
    matchPersonaDescription: true,
  })
  await page.reload()
  await page.getByRole('button', { name: '扫描规则书', exact: true }).click()
  await editor.getByRole('button', { name: '条目扫描选项 1', exact: true }).click()
  await expect(editor.getByRole('spinbutton', { name: '消息扫描深度 1', exact: true })).toHaveValue(
    '3',
  )
  await expect(editor.getByRole('checkbox', { name: 'Persona 描述 1', exact: true })).toBeChecked()
})

for (const width of [1440, 390]) {
  test(`world activation settings persist recursive budgets and keep conflict drafts at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 900 })
    await fixture(page)
    const initial = {
      version: 7,
      draft: { depth: 2, includeNames: true, caseSensitive: false, wholeWords: false },
    }
    let settings = structuredClone(initial)
    let writes = 0,
      forbidden = false
    await page.route('**/api/v1/tavern/worldbook-scan-settings', (route) => {
      if (forbidden) return route.fulfill({ status: 403, json: { code: 'TAVERN_USE_NOT_GRANTED' } })
      if (route.request().method() === 'GET') return route.fulfill({ json: settings })
      writes++
      const command = route.request().postDataJSON()
      if (command.expectedVersion !== settings.version)
        return route.fulfill({ status: 409, json: { code: 'TAVERN_WORLD_SCAN_CHANGED' } })
      settings = { version: settings.version + 1, draft: command.draft }
      return route.fulfill({ json: settings })
    })
    await page.goto('/ai/worlds')
    const open = page.getByRole('button', { name: '世界书扫描设置', exact: true })
    await open.click()
    const panel = page.getByRole('dialog', { name: '世界书扫描设置', exact: true })
    const number = (name: string) => panel.getByRole('spinbutton', { name, exact: true })
    const fill = async (name: string, value: string) => {
      const input = number(name)
      await expect(input).toBeEnabled()
      await input.fill(value)
      await input.press('Tab')
    }
    await expect(number('世界书预算比例（%）')).toHaveValue('25.00')
    await expect(number('世界书 token 预算上限')).toHaveValue('0')
    await expect(
      panel.getByRole('checkbox', { name: '启用世界书递归激活', exact: true }),
    ).not.toBeChecked()
    await panel.getByText('启用世界书递归激活', { exact: true }).click()
    await fill('最大激活扫描步数', '4')
    await fill('最少激活条目数', '2')
    const save = panel.getByRole('button', { name: '保存扫描设置', exact: true })
    await expect(
      panel.getByText('最大步数与最少激活数不能同时大于 0。请将其中一项设为 0 后保存。', {
        exact: true,
      }),
    ).toBeVisible()
    await expect(save).toBeDisabled()
    expect(writes).toBe(0)
    await fill('最大激活扫描步数', '0')
    await fill('最少激活的最大扫描深度', '7')
    await fill('世界书预算比例（%）', '12.5')
    await fill('世界书 token 预算上限', '31')
    await panel.getByText('默认启用包含组评分', { exact: true }).click()
    await panel.getByText('世界书预算溢出时提示', { exact: true }).click()
    expect(
      await number('世界书预算比例（%）').evaluate(
        (input: HTMLInputElement) => input.validity.valid,
      ),
    ).toBe(true)
    await save.click()
    await expect(panel.getByText('世界书扫描设置已保存。', { exact: true })).toBeVisible()
    expect(settings).toEqual({
      version: 8,
      draft: {
        ...initial.draft,
        recursive: true,
        maximumSteps: 0,
        minimumActivations: 2,
        minimumDepthMaximum: 7,
        budgetPercent: 12.5,
        budgetCap: 31,
        useGroupScoring: true,
        notifyOnOverflow: true,
      },
    })
    await page.reload()
    await open.click()
    await expect(number('世界书预算比例（%）')).toHaveValue('12.50')
    await expect(number('最少激活条目数')).toHaveValue('2')
    await expect(
      panel.getByRole('checkbox', { name: '默认启用包含组评分', exact: true }),
    ).toBeChecked()
    await fill('世界书 token 预算上限', '47')
    await panel.getByRole('button', { name: '关闭', exact: true }).click()
    await open.click()
    await expect(number('世界书 token 预算上限')).toHaveValue('47')
    settings = { ...settings, version: 9 }
    await save.click()
    await expect(
      panel.getByText('扫描设置已变化。草稿保留，请重新读取后核对。', { exact: true }),
    ).toBeVisible()
    await expect(number('世界书 token 预算上限')).toHaveValue('47')
    await panel.getByRole('button', { name: '重新读取并放弃扫描草稿', exact: true }).click()
    await expect(number('世界书 token 预算上限')).toHaveValue('31')
    await expect
      .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
      .toBeLessThanOrEqual(width)
    await testInfo.attach('world-activation-settings-' + width, {
      body: await panel.screenshot({
        path: testInfo.outputPath('world-activation-settings-' + width + '.png'),
      }),
      contentType: 'image/png',
    })
    forbidden = true
    await panel.getByRole('button', { name: '重新读取并放弃扫描草稿', exact: true }).click()
    await expect(panel).toBeHidden()
    await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  })
}

for (const width of [1440, 390]) {
  for (const legacy of [false, true]) {
    test(`installed activation settings helper restores ${legacy ? 'legacy defaults' : 'existing activation rules'} at ${width}px`, async ({
      page,
    }, testInfo) => {
      await page.setViewportSize({ width, height: 900 })
      await fixture(page)
      const original = {
        depth: 3,
        includeNames: false,
        caseSensitive: true,
        wholeWords: true,
        insertionStrategy: 'global-first',
        ...(legacy
          ? {}
          : {
              recursive: false,
              maximumSteps: 3,
              minimumActivations: 0,
              minimumDepthMaximum: 5,
              budgetPercent: 9.75,
              budgetCap: 99,
              useGroupScoring: true,
              notifyOnOverflow: false,
            }),
      }
      let settings = { version: 7, draft: structuredClone(original) },
        writes = 0
      await page.route('**/api/v1/tavern/worldbook-scan-settings', (route) => {
        if (route.request().method() === 'GET')
          return route.fulfill({ headers: { 'cache-control': 'no-store' }, json: settings })
        const command = route.request().postDataJSON()
        expect(command.expectedVersion).toBe(settings.version)
        expect(command.draft.maximumSteps > 0 && command.draft.minimumActivations > 0).toBe(false)
        settings = { version: settings.version + 1, draft: command.draft }
        writes++
        return route.fulfill({ headers: { 'cache-control': 'no-store' }, json: settings })
      })
      await page.goto('/ai/worlds')
      const lab = testInfo.outputPath('installed-helper')
      await mkdir(lab, { recursive: true })
      const read = (target: Page, path: string) =>
        target.evaluate(async (path) => {
          const response = await fetch(path, { credentials: 'same-origin' })
          return { status: response.status, data: await response.json() }
        }, path)
      const { verifyInstalledWorldActivationSettings } =
        await import('../../deploy/validation/installed_tavern_world_activation_settings.mjs')
      const proof = await verifyInstalledWorldActivationSettings({ page, read, expect, lab })
      expect(proof.originalDraftRestored).toBe(true)
      expect(proof.configurationPersisted).toBe(true)
      expect(proof.runtimeActivationVerified).toBe(false)
      expect(proof.finalModelPromptVerified).toBe(false)
      expect(writes).toBe(2)
      expect(settings.version).toBe(9)
      expect(settings.draft).toEqual({
        recursive: false,
        maximumSteps: 0,
        minimumActivations: 0,
        minimumDepthMaximum: 0,
        budgetPercent: 25,
        budgetCap: 0,
        useGroupScoring: false,
        notifyOnOverflow: false,
        ...original,
      })
    })
  }
}

test('installed source order helper exercises all three strategies and restores four nonempty bindings', async ({
  page,
}, testInfo) => {
  test.setTimeout(180_000)
  const pageErrors: string[] = []
  page.on('pageerror', (error) => pageErrors.push(error.message))
  await page.setViewportSize({ width: 1440, height: 900 })
  const books = await fixture(page)
  const { worldSourceOrderFixture } = await import('./fixtures/worldSourceOrder')
  const control = await worldSourceOrderFixture(page, books.books)
  await page.goto('/ai/chat/' + control.targets.chat)
  await expect(page.getByRole('region', { name: '聊天记录', exact: true })).toBeVisible()
  const read = (target: Page, path: string) =>
    target.evaluate(async (path) => {
      const response = await fetch(path, { credentials: 'same-origin' })
      return { status: response.status, data: await response.json() }
    }, path)
  const lab = testInfo.outputPath('installed-helper')
  await mkdir(lab, { recursive: true })
  const { verifyInstalledWorldSourceOrder } =
    await import('../../deploy/validation/installed_tavern_world_source_order.mjs')
  const proof = await verifyInstalledWorldSourceOrder({
    page,
    read,
    expect,
    lab,
    targetIds: control.targets,
  })
  expect(proof.allThreeStrategies).toBe(true)
  expect(proof.stableUidOrder).toBe(true)
  expect(proof.duplicateBookDedup).toBe(true)
  expect(proof.sameSnapshotPagination).toBe(true)
  expect(proof.staleSnapshotRejected).toBe(true)
  expect(proof.originalBindingsRestored).toBe(true)
  expect(proof.originalSettingsRestored).toBe(true)
  expect(proof.temporaryBooksDeleted).toBe(true)
  expect(proof.activationEvaluated).toBe(false)
  expect(proof.finalModelPromptVerified).toBe(false)
  expect(books.books.size).toBe(1)
  expect(books.books.has(control.originalBook)).toBe(true)
  expect(control.settingWrites).toHaveLength(4)
  expect(pageErrors).toEqual([])
  expect(control.settings().draft).toEqual(control.originalDraft)
  for (const row of control.bindings.values()) expect(row.bookIds).toEqual([control.originalBook])
})

for (const width of [1440, 390]) {
  test(`world entry activation fields persist fractions outlet metadata and conflict drafts at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 900 })
    const control = await fixture(page)
    const id = 'e094f58e-5843-47f7-8e59-6e964dc604f2'
    const original = { vendor: { preserved: '<img src=x onerror=alert(1)>' }, caseSensitive: null }
    control.books.set(id, {
      id,
      version: 1,
      updatedAtUtc: new Date().toISOString(),
      draft: {
        name: '条目配置书',
        description: '',
        entries: [{ ...emptyEntry(42, '原始内容'), source: original }],
      },
    })
    await page.goto('/ai/worlds')
    await page.getByRole('button', { name: '条目配置书', exact: true }).click()
    const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
    await editor.getByRole('button', { name: '条目激活与预算 1', exact: true }).click()
    for (const label of [
      '按概率触发',
      '忽略世界书预算限制',
      '阻止内容触发递归',
      '不参与递归扫描',
      '组内优先项',
    ])
      await editor.getByText(label + ' 1', { exact: true }).click()
    const fill = async (name: string, value: string) => {
      const input = editor.getByRole('spinbutton', { name: name + ' 1', exact: true })
      await expect(input).toBeEnabled()
      await input.fill(value)
      await input.press('Tab')
    }
    for (const [name, value] of [
      ['触发概率（%）', '37.125'],
      ['包含组权重', '0.125'],
      ['递归延迟层级', '2'],
      ['持续消息数', '3'],
      ['冷却消息数', '4'],
      ['延迟消息数', '5'],
    ])
      await fill(name!, value!)
    await editor.getByRole('textbox', { name: '包含组 1', exact: true }).fill('alpha, beta')
    const scoring = editor.getByRole('combobox', { name: '包含组评分 1', exact: true })
    await scoring.focus()
    await scoring.press('ArrowDown')
    await page.getByRole('option', { name: '开启', exact: true }).click()
    if ((await scoring.getAttribute('aria-expanded')) === 'true') await scoring.press('Escape')
    const position = editor.getByRole('combobox', { name: '插入位置 1', exact: true })
    await position.focus()
    await position.press('ArrowDown')
    await page.getByRole('option', { name: '命名插槽', exact: true }).click()
    if ((await position.getAttribute('aria-expanded')) === 'true') await position.press('Escape')
    await editor.getByRole('textbox', { name: '命名插槽名称 1', exact: true }).fill('CaseSlot')
    expect(
      await editor
        .getByRole('spinbutton', { name: '触发概率（%） 1', exact: true })
        .evaluate((input: HTMLInputElement) => input.validity.valid),
    ).toBe(true)
    const save = editor.getByRole('button', { name: '保存世界书', exact: true })
    await save.click()
    await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
    const expected = {
      ...original,
      useProbability: true,
      probability: 37.125,
      ignoreBudget: true,
      preventRecursion: true,
      excludeRecursion: true,
      groupOverride: true,
      group: 'alpha, beta',
      groupWeight: 0.125,
      useGroupScoring: true,
      delayUntilRecursion: 2,
      sticky: 3,
      cooldown: 4,
      delay: 5,
      outletName: 'CaseSlot',
    }
    expect(control.books.get(id)!.draft.entries[0]!.source).toEqual(expected)
    expect(control.books.get(id)!.draft.entries[0]!.position).toBe(7)
    await page.reload()
    await page.getByRole('button', { name: '条目配置书', exact: true }).click()
    await editor.getByRole('button', { name: '条目激活与预算 1', exact: true }).click()
    await expect(
      editor.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true }),
    ).toHaveValue('37.125')
    await expect(editor.getByRole('textbox', { name: '命名插槽名称 1', exact: true })).toHaveValue(
      'CaseSlot',
    )
    await expect(editor.locator('img')).toHaveCount(0)
    const stored = control.books.get(id)!
    control.books.set(id, { ...stored, version: stored.version + 1 })
    await fill('触发概率（%）', '12.75')
    await save.click()
    await expect(
      page.getByText('世界书已变化。草稿和文件保留，请核对已保存结果后重试。', { exact: true }),
    ).toBeVisible()
    await expect(
      editor.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true }),
    ).toHaveValue('12.75')
    await editor.getByRole('button', { name: '重新读取（放弃草稿）', exact: true }).click()
    const discard = page.getByRole('dialog', { name: '放弃世界书草稿', exact: true })
    await discard.getByRole('button', { name: '保留草稿', exact: true }).click()
    await expect(
      editor.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true }),
    ).toHaveValue('12.75')
    await editor.getByRole('button', { name: '重新读取（放弃草稿）', exact: true }).click()
    await discard.getByRole('button', { name: '放弃修改', exact: true }).click()
    await expect(
      editor.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true }),
    ).toHaveValue('37.125')
    await expect
      .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
      .toBeLessThanOrEqual(width)
    await page.screenshot({ path: testInfo.outputPath('world-entry-options-' + width + '.png') })
    await page.route('**/api/v1/tavern/worldbooks/' + id, (route) =>
      route.request().method() === 'GET'
        ? route.fulfill({ status: 403, json: { code: 'AUTH_FORBIDDEN' } })
        : route.fallback(),
    )
    await editor.getByRole('button', { name: '重新读取（放弃草稿）', exact: true }).click()
    await expect(editor).toBeHidden()
    await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
    await expect(
      page.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true }),
    ).toHaveCount(0)
  })
}

test('opening entry options preserves legacy booleans null inheritance and fine fractions during unrelated edits', async ({
  page,
}) => {
  const control = await fixture(page),
    id = '109c5501-8000-48fd-8030-6a8fe5cff4d9'
  const original = {
    vendor: { preserved: true },
    useProbability: false,
    probability: 'ignored-opaque-value',
    ignoreBudget: false,
    preventRecursion: false,
    excludeRecursion: false,
    delayUntilRecursion: true,
    group: 'alpha, beta',
    groupWeight: 1e-7,
    useGroupScoring: null,
    sticky: false,
    cooldown: 0,
    delay: null,
    outletName: 'LegacySlot',
  }
  control.books.set(id, {
    id,
    version: 1,
    updatedAtUtc: new Date().toISOString(),
    draft: {
      name: '旧参数书',
      description: '',
      entries: [{ ...emptyEntry(0, '原始内容'), position: 7, source: original }],
    },
  })
  await page.goto('/ai/worlds')
  await page.getByRole('button', { name: '旧参数书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByRole('button', { name: '条目激活与预算 1', exact: true }).click()
  await expect(editor.getByRole('spinbutton', { name: '递归延迟层级 1', exact: true })).toHaveValue(
    '1',
  )
  await expect(editor.getByRole('spinbutton', { name: '持续消息数 1', exact: true })).toHaveValue(
    '0',
  )
  expect(
    await editor
      .getByRole('spinbutton', { name: '包含组权重 1', exact: true })
      .evaluate((input: HTMLInputElement) => input.validity.valid),
  ).toBe(true)
  await expect(
    editor.getByText('激活选项含无效值，原字段仍保留；请明确修改后保存。', { exact: true }),
  ).toHaveCount(0)
  await editor.getByRole('textbox', { name: '条目内容 1', exact: true }).fill('只改正文')
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
  expect(control.books.get(id)!.draft.entries[0]!.source).toEqual(original)
})

test('invalid imported activation fields require explicit repairs and retain opaque metadata', async ({
  page,
}) => {
  const control = await fixture(page),
    id = '9fa8bd9c-2707-4484-92e2-ec68dab21d0d'
  const original = {
    vendor: { preserved: true },
    useProbability: true,
    probability: null,
    ignoreBudget: 'invalid',
    groupOverride: 'invalid',
    group: { preserved: 'invalid' },
    groupWeight: 'invalid',
    useGroupScoring: 'invalid',
    delayUntilRecursion: 'invalid',
    sticky: true,
    cooldown: -1,
    delay: 1.5,
    outletName: { preserved: 'invalid' },
  }
  control.books.set(id, {
    id,
    version: 1,
    updatedAtUtc: new Date().toISOString(),
    draft: {
      name: '无效参数书',
      description: '',
      entries: [{ ...emptyEntry(0, '正文'), position: 7, source: original }],
    },
  })
  await page.goto('/ai/worlds')
  await page.getByRole('button', { name: '无效参数书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await expect(
    editor.getByText('激活选项含无效值，原字段仍保留；请明确修改后保存。', { exact: true }),
  ).toBeVisible()
  await editor.getByRole('button', { name: '条目激活与预算 1', exact: true }).click()
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  expect(control.writes).toHaveLength(0)
  for (const label of [
    '触发概率（%）',
    '包含组权重',
    '递归延迟层级',
    '持续消息数',
    '冷却消息数',
    '延迟消息数',
  ])
    await editor.getByRole('button', { name: '重置' + label + ' 1', exact: true }).click()
  for (const label of ['忽略世界书预算限制', '组内优先项'])
    await editor.getByText(label + ' 1', { exact: true }).click()
  await editor.getByRole('button', { name: '重置包含组 1', exact: true }).click()
  await editor.getByRole('textbox', { name: '包含组 1', exact: true }).fill('g')
  await editor.getByRole('button', { name: '重置插槽名称 1', exact: true }).click()
  await editor.getByRole('textbox', { name: '命名插槽名称 1', exact: true }).fill('slot')
  const scoring = editor.getByRole('combobox', { name: '包含组评分 1', exact: true })
  await scoring.focus()
  await scoring.press('ArrowDown')
  await page.getByRole('option', { name: '继承全局', exact: true }).click()
  if ((await scoring.getAttribute('aria-expanded')) === 'true') await scoring.press('Escape')
  await expect(
    editor.getByText('激活选项含无效值，原字段仍保留；请明确修改后保存。', { exact: true }),
  ).toHaveCount(0)
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  await expect(page.getByText('世界书已保存。', { exact: true })).toBeVisible()
  expect(control.books.get(id)!.draft.entries[0]!.source).toEqual({
    vendor: { preserved: true },
    useProbability: true,
    probability: 100,
    ignoreBudget: true,
    groupOverride: true,
    group: 'g',
    groupWeight: 100,
    useGroupScoring: null,
    delayUntilRecursion: 0,
    sticky: 0,
    cooldown: 0,
    delay: 0,
    outletName: 'slot',
  })
})

for (const width of [1440, 390]) {
  test(`installed entry options helper preserves legacy metadata and verifies a real competing tab at ${width}px`, async ({
    page,
  }, testInfo) => {
    test.setTimeout(180_000)
    await page.setViewportSize({ width, height: 900 })
    const control = await fixture(page, true, page.context())
    const originalId = 'dcf0f46e-9fc2-4dd5-98ea-d5cf64bf4df2'
    control.books.set(originalId, {
      id: originalId,
      version: 7,
      updatedAtUtc: new Date().toISOString(),
      draft: {
        name: '原本的私有书',
        description: '必须保留',
        entries: [emptyEntry(0, '原本正文')],
      },
    })
    const original = structuredClone(control.books.get(originalId))
    const errors: string[] = []
    page
      .context()
      .on('page', (target) => target.on('pageerror', (error) => errors.push(error.message)))
    page.on('pageerror', (error) => errors.push(error.message))
    await page.goto('/ai/worldbooks')
    const lab = testInfo.outputPath('installed-helper')
    await mkdir(lab, { recursive: true })
    const { verifyInstalledWorldEntryOptions } =
      await import('../../deploy/validation/installed_tavern_world_entry_options.mjs')
    const read = (target: Page, path: string) =>
      target.evaluate(async (path) => {
        const response = await fetch(path, { credentials: 'same-origin', cache: 'no-store' })
        return { status: response.status, data: await response.json() }
      }, path)
    const proof = await verifyInstalledWorldEntryOptions({ page, read, expect, lab })
    expect(proof.competingTabVersionConflictVerified).toBe(true)
    expect(proof.legacyMetadataPreserved).toBe(true)
    expect(proof.temporaryBookDeleted).toBe(true)
    expect(proof.runtimeTimedStateVerified).toBe(false)
    expect(proof.finalModelPromptVerified).toBe(false)
    expect(control.books.size).toBe(1)
    expect(control.books.get(originalId)).toEqual(original)
    expect(errors).toEqual([])
    expect(page.context().pages()).toHaveLength(1)
  })
}

for (const width of [320, 390, 1440]) {
  test(`maximum length world book names wrap inside their list and remain selectable at ${width}px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 900 })
    const control = await fixture(page)
    const names = [
      'a'.repeat(120),
      '最长世界书'.repeat(24),
      '有效书名 ' + 'e094f58e584347f78e596e964dc604f2'.repeat(4).slice(0, 115),
    ]
    for (const [index, name] of names.entries()) {
      const id = `00000000-0000-4000-8000-${String(index + 1).padStart(12, '0')}`
      control.books.set(id, {
        id,
        version: 1,
        updatedAtUtc: new Date().toISOString(),
        draft: { name, description: '', entries: [] },
      })
    }
    await page.goto('/ai/worldbooks')
    for (const name of names) {
      const button = page.getByRole('button', { name, exact: true })
      await expect(button).toBeVisible()
      const box = await button.boundingBox()
      const panel = await page
        .getByRole('region', { name: '世界书列表', exact: true })
        .boundingBox()
      expect(box).not.toBeNull()
      expect(panel).not.toBeNull()
      expect(box!.x + box!.width).toBeLessThanOrEqual(width)
      expect(box!.x + box!.width).toBeLessThanOrEqual(panel!.x + panel!.width)
      await button.click()
      await expect(page.getByLabel('世界书名称', { exact: true })).toHaveValue(name)
      await expect
        .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
        .toBeLessThanOrEqual(width)
    }
    expect(control.writes).toEqual([])
  })
}
