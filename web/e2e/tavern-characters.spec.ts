import { expect, test, type Page } from '@playwright/test'
import { readFile } from 'node:fs/promises'
import { bindingFixture, chooseBinding, saveBinding } from './fixtures/worldbookBindings'
import type { TavernPersonaSettings } from '../src/services/tavernPersonas'
import type {
  TavernBatchOrganization,
  TavernCharacterChatStatistics,
  TavernCharacter,
  TavernCharacterDraft,
  TavernCharacterOrganization,
  TavernCharacterReference,
  TavernCharacterTokenStatistics,
  TavernLibraryLayout,
  TavernTokenizer,
} from '../src/services/tavernCharacters'

test.use({ baseURL: process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174' })
const routePath = '/ai/characters'
const portraitPng = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMQsUn5DwAC0AG0vqck9wAAAABJRU5ErkJggg==',
  'base64',
)

async function fixture(page: Page, allowed = true, canTransfer = false) {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  const rows = new Map<string, TavernCharacter>()
  const portable = new Map<string, unknown>()
  const images = new Map<string, Buffer>()
  const archives = new Map<string, Buffer>()
  const tokenStatistics = new Map<string, Record<TavernTokenizer, TavernCharacterTokenStatistics>>()
  const chatStatistics = new Map<string, TavernCharacterChatStatistics>()
  const chatActivity = (row: TavernCharacter) =>
    chatStatistics.get(row.id) ?? { conversations: 0, lastActivityAtUtc: null }
  const previews = new Map<
    string,
    {
      previewId: string
      version: number
      draft: TavernCharacterDraft
      source?: unknown
    }
  >()
  const writes: { method: string; body: unknown; id: string }[] = []
  let personaSettings: TavernPersonaSettings = {
    version: 0,
    draft: { personas: [], activeId: null, defaultId: null },
  }
  const conversions: { personaId: string; replaceExisting: boolean; swapMacros: boolean | null }[] =
    []
  let listReads = 0
  let layout: TavernLibraryLayout = { version: 0, foldersEnabled: false, tags: [] }
  const summary = (row: TavernCharacter) => ({
    id: row.id,
    name: row.draft.name,
    version: row.version,
    updatedAtUtc: row.updatedAtUtc,
    organization: row.organization,
  })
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
    if (path === 'tavern/characters/access') return respond({ allowed, canTransfer })
    const convertMatch = /^tavern\/personas\/characters\/([a-f0-9-]{36})\/conversion$/.exec(path)
    if (convertMatch) {
      if (!allowed) return respond({}, 403)
      const row = rows.get(convertMatch[1]!)
      if (!row) return respond({}, 404)
      if (method === 'GET')
        return respond({
          source: {
            id: row.id,
            version: row.version,
            name: row.draft.name,
            description: row.draft.description,
            hasAvatar: images.has(row.id),
          },
          settingsVersion: personaSettings.version,
          hasMacros: /\{\{(?:char|user)\}\}/i.test(row.draft.description),
          existing: personaSettings.draft.personas
            .filter((item) => item.name === row.draft.name)
            .map((item) => ({ id: item.id, name: item.name })),
        })
      const command = request.postDataJSON() as {
        expectedVersion: number
        characterVersion: number
        personaId: string
        replaceExisting: boolean
        swapMacros: boolean | null
      }
      if (
        command.expectedVersion !== personaSettings.version ||
        command.characterVersion !== row.version
      )
        return respond({ code: 'TAVERN_PERSONA_CHANGED' }, 409)
      conversions.push(command)
      const persona = {
        id: command.personaId,
        name: row.draft.name,
        title: '',
        description: command.swapMacros
          ? row.draft.description.replace(/\{\{(?:char|user)\}\}/gi, (value) =>
              value.toLowerCase() === '{{char}}' ? '{{user}}' : '{{char}}',
            )
          : row.draft.description,
        position: 'prompt' as const,
        depth: 2,
        role: 'system' as const,
      }
      personaSettings = {
        ...personaSettings,
        version: personaSettings.version + 1,
        draft: {
          ...personaSettings.draft,
          personas: command.replaceExisting
            ? personaSettings.draft.personas.map((item) =>
                item.id === persona.id ? persona : item,
              )
            : [...personaSettings.draft.personas, persona],
        },
      }
      return respond(personaSettings)
    }
    if (path === 'tavern/characters/library/layout') {
      if (method === 'PUT') {
        const requested = request.postDataJSON() as TavernLibraryLayout
        layout = { ...requested, version: layout.version + 1 }
      }
      return respond(layout)
    }
    if (path === 'tavern/characters/library/backup') {
      return respond({
        formatVersion: 1,
        foldersEnabled: layout.foldersEnabled,
        tags: layout.tags,
        characters: [...rows.values()].map(({ id, organization }) => ({ id, ...organization })),
      })
    }
    if (path === 'tavern/characters/library/restore') {
      const { backup } = request.postDataJSON() as {
        backup: Omit<TavernLibraryLayout, 'version'> & {
          characters: Array<{ id: string } & TavernCharacterOrganization>
        }
      }
      layout = {
        version: layout.version + 1,
        foldersEnabled: backup.foldersEnabled,
        tags: backup.tags,
      }
      for (const { id, favorite, tags } of backup.characters) {
        const row = rows.get(id)
        if (row) row.organization = { favorite, tags }
      }
      return respond({ layout, updated: 0, skipped: 0, updatedCharacter: null })
    }
    if (path === 'tavern/characters/tags') {
      const query = url.searchParams.get('search')?.toLowerCase() ?? ''
      const tags = [...rows.values()].flatMap((row) => row.organization?.tags ?? [])
      return respond([...new Set(tags)].filter((tag) => tag.toLowerCase().includes(query)))
    }
    if (path === 'tavern/characters/organization') {
      const body = request.postDataJSON() as TavernBatchOrganization & {
        characters: TavernCharacterReference[]
      }
      const selected = body.characters.map(({ id, expectedVersion }) => {
        const row = rows.get(id)
        return row?.version === expectedVersion ? row : undefined
      })
      if (selected.some((row) => !row)) return respond({ status: 409 }, 409)
      const shared = new Set(selected[0]?.organization?.tags.map((tag) => tag.toLowerCase()))
      for (const row of selected.slice(1)) {
        const names = row?.organization?.tags.map((tag) => tag.toLowerCase()) ?? []
        for (const tag of shared) if (!names.includes(tag)) shared.delete(tag)
      }
      const existingTags = [...rows.values()].flatMap((row) => row.organization?.tags ?? [])
      const existing = new Map(existingTags.map((tag) => [tag.toLowerCase(), tag]))
      return respond(
        selected.map((row) => {
          const saved = row!
          const organization = saved.organization!
          organization.favorite = body.favorite ?? organization.favorite
          switch (body.tagOperation) {
            case 'clear-all':
              organization.tags = []
              break
            case 'clear-shared':
              organization.tags = organization.tags.filter((tag) => !shared.has(tag.toLowerCase()))
              break
            case 'adopt-existing':
              organization.tags = [
                ...new Set([
                  ...organization.tags,
                  ...(saved.draft.metadata?.embeddedTags ?? [])
                    .map((name) => existing.get(name.toLowerCase()))
                    .filter((tag) => tag !== undefined),
                ]),
              ]
              break
            case 'adopt-all':
              organization.tags = [
                ...new Set([...organization.tags, ...(saved.draft.metadata?.embeddedTags ?? [])]),
              ]
              break
            default:
              organization.tags = [
                ...new Set([
                  ...organization.tags.filter((tag) => !body.removeTags.includes(tag)),
                  ...body.addTags,
                ]),
              ]
          }
          saved.version++
          return summary(saved)
        }),
      )
    }
    if (path === 'tavern/characters/tags/change') {
      const { tag, replacement, openCharacter } = request.postDataJSON() as {
        tag: string
        replacement: string | null
        openCharacter: TavernCharacterReference | null
      }
      const changed = [...rows.values()].filter((row) => row.organization?.tags.includes(tag))
      return respond({
        affected: changed.length,
        layout,
        updatedCharacter: changed
          .map((row) => {
            row.organization!.tags = [
              ...new Set(
                row.organization!.tags.flatMap((value) =>
                  value !== tag ? [value] : replacement ? [replacement] : [],
                ),
              ),
            ]
            row.version++
            return summary(row)
          })
          .find((row) => row.id === openCharacter?.id),
      })
    }
    if (path === 'tavern/characters' || path === 'tavern/characters/search') {
      listReads++
      const filters =
        method === 'POST'
          ? request.postDataJSON()
          : {
              search: url.searchParams.get('search'),
              favoritesOnly: url.searchParams.get('favoritesOnly') === 'true',
              includeTags: url.searchParams.getAll('includeTags'),
              excludeTags: url.searchParams.getAll('excludeTags'),
              sort: url.searchParams.get('sort'),
              folder: url.searchParams.get('folder'),
              tokenizer: url.searchParams.get('tokenizer'),
              offset: Number(url.searchParams.get('offset') ?? 0),
            }
      const query: string = filters.search?.toLowerCase() ?? ''
      const include: string[] = filters.includeTags
      const exclude: string[] = filters.excludeTags
      const direction = filters.sort === 'name-descending' ? -1 : 1
      const measureTokens = filters.sort === 'most-tokens' || filters.sort === 'least-tokens'
      const measureChats = ['recent-chats', 'most-chats', 'least-chats'].includes(filters.sort)
      const compareChats = (left: TavernCharacter, right: TavernCharacter) => {
        const a = chatActivity(left)
        const b = chatActivity(right)
        if (filters.sort === 'recent-chats')
          return (b.lastActivityAtUtc ?? '').localeCompare(a.lastActivityAtUtc ?? '')
        return (filters.sort === 'least-chats' ? 1 : -1) * (a.conversations - b.conversations)
      }
      const encoding: TavernTokenizer =
        filters.tokenizer === 'o200k_base' ? 'o200k_base' : 'cl100k_base'
      const count = (row: TavernCharacter) => tokenStatistics.get(row.id)?.[encoding].total ?? 0
      const hidden =
        layout.foldersEnabled && !filters.folder
          ? layout.tags
              .filter((tag) => tag.folder === 'closed' && !include.includes(tag.name))
              .map((tag) => tag.name)
          : []
      const offset: number = filters.offset ?? 0
      const matching = [...rows.values()]
        .filter((row) => {
          const tags = row.organization?.tags ?? []
          return (
            (!filters.favoritesOnly || row.organization?.favorite) &&
            (!filters.folder || tags.includes(filters.folder)) &&
            hidden.every((tag) => !tags.includes(tag)) &&
            include.every((tag) => tags.includes(tag)) &&
            exclude.every((tag) => !tags.includes(tag)) &&
            [row.draft.name, ...tags].some((text) => text.toLowerCase().includes(query))
          )
        })
        .sort(
          (left, right) =>
            (measureTokens
              ? (filters.sort === 'least-tokens' ? 1 : -1) * (count(left) - count(right))
              : 0) ||
            (measureChats ? compareChats(left, right) : 0) ||
            direction * left.draft.name.localeCompare(right.draft.name),
        )
      return respond({
        items: matching.slice(offset, offset + 30).map((row) => ({
          ...summary(row),
          tokenCount: measureTokens ? count(row) : undefined,
          chatStatistics: measureChats ? chatActivity(row) : undefined,
        })),
        nextOffset: matching.length > offset + 30 ? offset + 30 : null,
      })
    }
    if (path.startsWith('tavern/characters/')) {
      const id = path.split('/')[2]!
      const row = rows.get(id)
      if (path.endsWith('/chat-statistics'))
        return row ? respond(chatActivity(row)) : respond({ status: 404 }, 404)
      if (path.endsWith('/token-statistics')) {
        const encoding =
          url.searchParams.get('tokenizer') === 'o200k_base' ? 'o200k_base' : 'cl100k_base'
        const counts = tokenStatistics.get(id)?.[encoding]
        return counts ? respond(counts) : respond({ status: 404 }, 404)
      }
      const save = (
        savedId: string,
        version: number,
        draft: TavernCharacterDraft,
        organization: TavernCharacterOrganization = rows.get(savedId)?.organization ?? {
          favorite: false,
          tags: [],
        },
      ) => {
        const value = {
          id: savedId,
          version,
          draft,
          organization,
          updatedAtUtc: new Date().toISOString(),
        }
        rows.set(savedId, value)
        return respond(value, version === 1 ? 201 : 200)
      }
      const importCard = (version: number, draft: TavernCharacterDraft, source?: unknown) => {
        if (url.searchParams.get('preview') !== 'true') {
          if (source) portable.set(id, source)
          return save(id, version + 1, draft)
        }
        const previewId = crypto.randomUUID()
        previews.set(id, { previewId, version, draft, source })
        const known = new Set([...rows.values()].flatMap((item) => item.organization?.tags ?? []))
        return respond(
          {
            previewId,
            name: draft.name,
            replacesExisting: version !== 0,
            expiresAtUtc: new Date(Date.now() + 600000).toISOString(),
            tags: (draft.metadata?.embeddedTags ?? []).map((name) => ({
              name,
              exists: known.has(name),
            })),
          },
          202,
        )
      }
      if (path.includes('/card-preview/')) {
        const review = previews.get(id)
        if (method === 'DELETE') {
          if (review && path.endsWith('/' + review.previewId)) previews.delete(id)
          return route.fulfill({ status: 204 })
        }
        if (!review || !path.endsWith('/' + review.previewId)) return respond({ status: 404 }, 404)
        if ((row?.version ?? 0) !== review.version) return respond({ status: 409 }, 409)
        const { tags } = request.postDataJSON() as { tags: string[] }
        const organization = row?.organization ?? { favorite: false, tags: [] }
        if (review.source) portable.set(id, review.source)
        previews.delete(id)
        return save(id, review.version + 1, review.draft, {
          ...organization,
          tags: [...new Set([...organization.tags, ...tags])],
        })
      }
      if (path.endsWith('/organization')) {
        const command = request.postDataJSON() as TavernCharacterOrganization & {
          expectedVersion: number
        }
        if (!row || row.version !== command.expectedVersion) return respond({ status: 409 }, 409)
        return save(id, row.version + 1, row.draft, {
          favorite: command.favorite,
          tags: command.tags,
        })
      }
      if (path.endsWith('/avatar.png')) {
        if (!row) return respond({ status: 404 }, 404)
        if (method === 'GET') {
          const body = images.get(id)
          return body
            ? route.fulfill({ contentType: 'image/png', body })
            : route.fulfill({ status: 204 })
        }
        const version = Number(url.searchParams.get('expectedVersion'))
        if (version !== row.version) return respond({ status: 409 }, 409)
        const image = request.postDataBuffer()
        if (method === 'PUT' && !image?.subarray(0, 8).equals(portraitPng.subarray(0, 8)))
          return respond({ code: 'TAVERN_CHARACTER_PNG_INVALID' }, 400)
        writes.push({ method, id, body: version })
        if (method === 'DELETE') images.delete(id)
        else images.set(id, image!)
        return save(id, version + 1, row.draft)
      }
      if (path.endsWith('/card-link')) {
        if (!canTransfer) return respond({ status: 403 }, 403)
        const version = Number(url.searchParams.get('expectedVersion'))
        const { url: source } = request.postDataJSON() as { url: string }
        writes.push({ method, id, body: { version, source } })
        if (version !== (row?.version ?? 0)) return respond({ status: 409 }, 409)
        if (source.endsWith('/missing.json'))
          return respond({ code: 'TAVERN_CARD_LINK_UNAVAILABLE' }, 502)
        return importCard(version, {
          name: version ? '链接替换角色' : '链接导入角色',
          description: '',
          personality: '',
          scenario: '',
          greeting: '',
          alternateGreetings: [],
          exampleDialogue: '',
          metadata:
            url.searchParams.get('preview') === 'true' ? { embeddedTags: ['链接标签'] } : undefined,
        })
      }
      if (path.endsWith('/card.charx')) {
        if (!canTransfer) return respond({ status: 403 }, 403)
        if (method === 'GET')
          return route.fulfill({ contentType: 'application/zip', body: archives.get(id) })
        const version = Number(url.searchParams.get('expectedVersion'))
        writes.push({
          method,
          id,
          body: { version, contentType: request.headers()['content-type'] },
        })
        if (version !== (row?.version ?? 0)) return respond({ status: 409 }, 409)
        archives.set(id, request.postDataBuffer()!)
        return save(id, version + 1, {
          name: '附件角色',
          description: '',
          personality: '',
          scenario: '',
          greeting: '',
          alternateGreetings: [],
          exampleDialogue: '',
        })
      }
      if (path.endsWith('/card.png')) {
        if (!canTransfer) return respond({ status: 403 }, 403)
        if (method === 'GET')
          return route.fulfill({ contentType: 'image/png', body: images.get(id) })
        const version = Number(url.searchParams.get('expectedVersion'))
        writes.push({
          method,
          id,
          body: { version, contentType: request.headers()['content-type'] },
        })
        if (version !== (row?.version ?? 0)) return respond({ status: 409 }, 409)
        images.set(id, request.postDataBuffer()!)
        return save(id, version + 1, {
          name: '图像角色',
          description: '',
          personality: '',
          scenario: '',
          greeting: '',
          alternateGreetings: [],
          exampleDialogue: '',
        })
      }
      if (path.endsWith('/card')) {
        if (!canTransfer) return respond({ status: 403 }, 403)
        if (method === 'GET')
          return archives.has(id)
            ? respond({ code: 'TAVERN_CARD_EXPORT_REQUIRES_CHARX' }, 422)
            : respond(portable.get(id))
        const version = Number(url.searchParams.get('expectedVersion'))
        const body = request.postDataJSON()
        writes.push({ method, id, body: version })
        if (version !== (row?.version ?? 0)) return respond({ status: 409 }, 409)
        const data = body.data
        return importCard(
          version,
          {
            name: data.name,
            description: data.description,
            personality: data.personality,
            scenario: data.scenario,
            greeting: data.first_mes,
            alternateGreetings: data.alternate_greetings,
            exampleDialogue: data.mes_example,
            metadata: Array.isArray(data.tags) ? { embeddedTags: data.tags } : undefined,
          },
          body,
        )
      }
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
      if (method === 'POST' && path.endsWith('/copies')) {
        if (!row || row.version !== body.sourceVersion || rows.has(body.id))
          return respond({ status: 409 }, 409)
        return save(body.id, 1, { ...row.draft, name: body.name }, row.organization)
      }
      if (method === 'PUT' && (row?.version ?? 0) === body.expectedVersion)
        return save(id, body.expectedVersion + 1, {
          ...body.draft,
          metadata: { ...row?.draft.metadata, ...body.draft.metadata },
        })
      return respond({ status: 409 }, 409)
    }
    return respond(path.startsWith('notifications') ? { items: [], unreadCount: 0 } : [])
  })
  return {
    writes,
    rows,
    tokenStatistics,
    chatStatistics,
    listReads: () => listReads,
    conversions,
    personas: () => personaSettings,
  }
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

test('installed import helper uses the visible label for the styled native checkbox', async ({
  page,
}) => {
  const control = await fixture(page, true, true)
  await page.goto(routePath)
  const label = page.getByText('导入前选择内嵌标签', { exact: true })
  const input = page.getByRole('checkbox', { name: '导入前选择内嵌标签', exact: true })
  await expect(label).toBeVisible()
  await expect(input).toBeEnabled()
  const geometry = await input.evaluate((element) => {
    const rect = element.getBoundingClientRect()
    return { width: rect.width, height: rect.height }
  })
  console.info('Installed card import native checkbox geometry', geometry)
  await label.click()
  await expect(input).toBeChecked()
  const { prepareInstalledCardImport } =
    await import('../../deploy/validation/installed_tavern_character_worldbook.mjs')
  await prepareInstalledCardImport({ page, expect })
  await expect(input).not.toBeChecked()
  await prepareInstalledCardImport({ page, expect })
  expect(control.writes).toHaveLength(0)
})

test('embedded world book extraction requires confirmation, preserves drafts and reads an uncertain result', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const control = await fixture(page)
  await page.goto(routePath)
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('内嵌卡片')
  await page.getByLabel('人物描述', { exact: true }).fill('已保存描述')
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  await expect(page.getByRole('button', { name: '内嵌卡片', exact: true })).toBeVisible()
  const id = [...control.rows.keys()][0]!
  const oldBook = '23121cbb-b956-4e7f-9b9f-3240f1f888a8'
  const writes: {
    bookId: string
    name: string
    characterVersion: number
    bindingVersion: number
  }[] = []
  await page.route('**/api/v1/tavern/characters/*/embedded-worldbook', async (route) => {
    if (route.request().method() === 'GET')
      return route.fulfill({
        json: {
          characterId: id,
          characterVersion: 1,
          bindingVersion: 2,
          primaryBookId: oldBook,
          hasEmbeddedBook: true,
          name: '<script>原始内嵌书</script>',
          entries: 3,
        },
      })
    const body = route.request().postDataJSON()
    writes.push(body)
    if (writes.length === 1)
      return route.fulfill({ status: 409, json: { code: 'TAVERN_WORLDBOOK_CHANGED' } })
    return route.fulfill({ json: { ...body, bookVersion: 1, bindingVersion: 4, entries: 3 } })
  })
  const show = () => page.getByRole('button', { name: '提取内嵌世界书', exact: true }).click()
  const panel = page.getByRole('dialog', { name: '提取内嵌世界书', exact: true })
  await page.getByLabel('人物描述', { exact: true }).fill('必须保留的未保存描述')
  await show()
  await expect(panel.getByText(/内嵌世界书共 3 条/)).toBeVisible()
  await expect(panel.locator('script')).toHaveCount(0)
  const submit = panel.getByRole('button', { name: '确认提取世界书', exact: true })
  await expect(submit).toBeDisabled()
  await panel.getByLabel('提取后的世界书名称', { exact: true }).fill('保留提取名称')
  await panel.getByRole('button', { name: '关闭', exact: true }).click()
  expect(writes).toHaveLength(0)
  await show()
  await expect(panel.getByLabel('提取后的世界书名称', { exact: true })).toHaveValue('保留提取名称')
  await panel.getByText('确认新建世界书并设为主书', { exact: true }).click()
  await submit.click()
  await expect(panel.getByText(/角色、连接或世界书已变化/)).toBeVisible()
  expect(writes).toHaveLength(1)
  expect(writes[0]).toMatchObject({ characterVersion: 1, bindingVersion: 2, name: '保留提取名称' })
  await expect(submit).toBeDisabled()
  const pending = writes[0]!
  await page.route('**/api/v1/tavern/worldbooks/' + pending.bookId, (route) =>
    route.fulfill({
      json: {
        id: pending.bookId,
        version: 1,
        draft: { name: pending.name, description: '', entries: [] },
        updatedAtUtc: new Date().toISOString(),
      },
    }),
  )
  await page.route('**/api/v1/tavern/worldbooks/bindings/character/*', (route) =>
    route.fulfill({
      json: {
        scope: 'character',
        targetId: id,
        version: 3,
        targetVersion: 1,
        bookIds: [oldBook, pending.bookId],
        primaryBookId: pending.bookId,
        availableBooks: [],
      },
    }),
  )
  await panel.getByRole('button', { name: '读取提取结果', exact: true }).click()
  await expect(panel.getByText(/已读取当前状态/)).toBeVisible()
  expect(writes).toHaveLength(1)
  await panel.getByText('确认新建世界书并设为主书', { exact: true }).click()
  await submit.click()
  await expect(panel.getByText(/世界书已新建并设为角色主书/)).toBeVisible()
  expect(writes).toHaveLength(2)
  expect(writes[1]!.bindingVersion).toBe(3)
  expect(writes[1]!.bookId).not.toBe(pending.bookId)
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  await panel.getByRole('button', { name: '关闭', exact: true }).click()
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('必须保留的未保存描述')
  await show()
  await page.route('**/api/v1/tavern/characters/*/embedded-worldbook', (route) =>
    route.fulfill({ status: 403, json: {} }),
  )
  await panel.getByRole('button', { name: '重新预览', exact: true }).click()
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  await expect(panel).toHaveCount(0)
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveCount(0)
})

test('a saved card without an embedded world book offers no extraction write', async ({ page }) => {
  const control = await fixture(page)
  await page.goto(routePath)
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('无内嵌书')
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  await expect(page.getByRole('button', { name: '无内嵌书', exact: true })).toBeVisible()
  let writes = 0
  await page.route('**/api/v1/tavern/characters/*/embedded-worldbook', (route) => {
    if (route.request().method() !== 'GET') writes++
    return route.fulfill({
      json: {
        characterId: [...control.rows.keys()][0],
        characterVersion: 1,
        bindingVersion: 0,
        primaryBookId: null,
        hasEmbeddedBook: false,
        name: '',
        entries: 0,
      },
    })
  })
  await page.getByRole('button', { name: '提取内嵌世界书', exact: true }).click()
  const panel = page.getByRole('dialog', { name: '提取内嵌世界书', exact: true })
  await expect(panel.getByText('已保存的角色卡没有内嵌世界书。', { exact: true })).toBeVisible()
  await expect(panel.getByRole('button', { name: '确认提取世界书', exact: true })).toHaveCount(0)
  await panel.getByRole('button', { name: '关闭', exact: true }).click()
  expect(writes).toBe(0)
})

test('converts the saved role to a persona with explicit macro and replacement choices', async ({
  page,
}) => {
  test.setTimeout(90_000)
  await page.setViewportSize({ width: 390, height: 844 })
  const control = await fixture(page)
  await page.goto(routePath)
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('转换旅人')
  await page.getByLabel('人物描述', { exact: true }).fill('{{char}} greets {{user}}')
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  await expect(page.getByRole('button', { name: '转换旅人', exact: true })).toBeVisible()
  await page.getByLabel('人物描述', { exact: true }).fill('编辑器保留的草稿')
  const show = () => page.getByRole('button', { name: '转换为 Persona', exact: true }).click()
  const panel = page.getByRole('dialog', { name: '角色转换为 Persona', exact: true })
  await show()
  await expect(panel.locator('pre')).toHaveText('{{char}} greets {{user}}')
  await expect(panel.locator('code')).toHaveText(['{{char}}', '{{user}}'])
  await panel.getByRole('button', { name: '取消转换', exact: true }).click()
  expect(control.conversions).toHaveLength(0)
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('编辑器保留的草稿')
  await show()
  const confirm = panel.getByRole('button', { name: '确认转换为 Persona', exact: true })
  await panel.getByText('我已核对转换内容', { exact: true }).click()
  await expect(confirm).toBeDisabled()
  const swap = panel.getByRole('radio', { name: '交换角色与用户宏', exact: true })
  await swap.focus()
  await swap.press('Space')
  await confirm.click()
  await expect(panel).toBeHidden()
  await expect(
    page.getByText('Persona 已保存，可在聊天的“我的 Persona”中选择。', { exact: true }),
  ).toBeVisible()
  expect(control.conversions).toHaveLength(1)
  expect(control.personas().draft.personas[0]?.description).toBe('{{user}} greets {{char}}')
  expect(control.personas().draft.activeId).toBeNull()
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('编辑器保留的草稿')
  await show()
  await panel.getByRole('combobox', { name: '转换 Persona 的目标', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: '替换已有 转换旅人（1）', exact: true }).click()
  await panel.getByText('我已核对转换内容，替换所选 Persona', { exact: true }).click()
  const keep = panel.getByRole('radio', { name: '保留原宏', exact: true })
  await keep.focus()
  await keep.press('Space')
  await confirm.click()
  await expect(panel).toBeHidden()
  expect(control.conversions).toHaveLength(2)
  expect(control.conversions[0]?.personaId).toBe(control.conversions[1]?.personaId)
  expect(control.conversions[1]?.replaceExisting).toBe(true)
  expect(control.personas().draft.personas).toHaveLength(1)
  expect(control.personas().draft.personas[0]?.description).toBe('{{char}} greets {{user}}')
  await show()
  await panel.getByText('我已核对转换内容', { exact: true }).click()
  await keep.focus()
  await keep.press('Space')
  await page.route('**/api/v1/tavern/personas/characters/*/conversion', (route) =>
    route.request().method() === 'POST'
      ? route.fulfill({ status: 409, json: { code: 'TAVERN_PERSONA_CHANGED' } })
      : route.fallback(),
  )
  await confirm.click()
  await expect(
    panel.getByText(
      '角色或 Persona 配置已变化。请重新读取后核对；若上次已成功，可在聊天的 Persona 中查看。',
      { exact: true },
    ),
  ).toBeVisible()
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('编辑器保留的草稿')
  await page.route('**/api/v1/tavern/personas/characters/*/conversion', (route) =>
    route.request().method() === 'POST'
      ? route.fulfill({ status: 403, json: { code: 'TAVERN_USE_NOT_GRANTED' } })
      : route.fallback(),
  )
  await confirm.click()
  await expect(panel).toBeHidden()
  await expect(page.getByRole('button', { name: '转换旅人', exact: true })).toHaveCount(0)
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
})

test('a denied deep link does not read or write any characters', async ({ page }) => {
  const control = await fixture(page, false)
  await page.goto(routePath)
  await expect(page.getByText('当前账号没有酒馆使用权限')).toBeVisible()
  await expect(page.getByRole('button', { name: '新建角色' })).toHaveCount(0)
  expect(control.listReads()).toBe(0)
  expect(control.writes).toEqual([])
})

test('card metadata is saved, reopened and copied with its embedded tags', async ({ page }) => {
  const control = await fixture(page)
  await page.goto(routePath)
  await page.getByRole('button', { name: '新建角色' }).click()
  await page.getByLabel('名称', { exact: true }).fill('作品角色')
  await page.getByLabel('创作者', { exact: true }).fill('测试作者')
  await page.getByLabel('角色卡版本', { exact: true }).fill('1.1')
  await page.getByLabel('创作者备注', { exact: true }).fill('**保留格式**\n详细说明')
  await page.getByLabel('角色主提示词覆盖', { exact: true }).fill('角色 {{original}}')
  await page.getByLabel('角色历史后指令覆盖', { exact: true }).fill('结尾 {{original}}')
  const tag = page.getByRole('textbox', { name: '角色卡内嵌标签' })
  await tag.fill('合成标签')
  await tag.press('Enter')
  await page.getByRole('button', { name: '保存角色' }).click()
  await expect(page.getByText('角色已保存。')).toBeVisible()
  expect(control.rows.get(control.writes[0]!.id)?.draft.metadata).toEqual({
    creator: '测试作者',
    characterVersion: '1.1',
    creatorNotes: '**保留格式**\n详细说明',
    embeddedTags: ['合成标签'],
    systemPrompt: '角色 {{original}}',
    postHistoryInstructions: '结尾 {{original}}',
  })
  await page.getByRole('button', { name: '关闭编辑' }).click()
  await page.getByRole('button', { name: '作品角色', exact: true }).click()
  await expect(page.getByLabel('创作者', { exact: true })).toHaveValue('测试作者')
  await expect(page.getByLabel('角色主提示词覆盖', { exact: true })).toHaveValue(
    '角色 {{original}}',
  )
  await expect(page.getByLabel('角色历史后指令覆盖', { exact: true })).toHaveValue(
    '结尾 {{original}}',
  )
  await page.getByLabel('创作者备注', { exact: true }).fill('')
  await page.getByLabel('角色主提示词覆盖', { exact: true }).fill('')
  await page.getByRole('button', { name: '保存角色' }).click()
  await expect(page.getByText('角色已保存。')).toBeVisible()
  expect(control.writes[1]?.body).toMatchObject({
    draft: { metadata: { creatorNotes: '', systemPrompt: '' } },
  })
  await page.getByRole('button', { name: '复制角色' }).click()
  await page.getByLabel('名称', { exact: true }).fill('作品副本')
  await page.getByRole('button', { name: '保存角色' }).click()
  await expect(page.getByRole('button', { name: '作品副本', exact: true })).toBeVisible()
  await expect(page.getByLabel('角色卡版本', { exact: true })).toHaveValue('1.1')
  await expect(page.getByLabel('角色主提示词覆盖', { exact: true })).toHaveValue('')
  await expect(page.getByLabel('角色历史后指令覆盖', { exact: true })).toHaveValue(
    '结尾 {{original}}',
  )
  await expect(page.getByText('合成标签', { exact: true })).toBeVisible()
})

test('creator notes render formatted text without loading embedded resources', async ({ page }) => {
  let imageRequests = 0
  await page.route('https://example.invalid/tavern-note.png', (route) => {
    imageRequests++
    return route.abort()
  })
  await fixture(page)
  await page.goto(routePath)
  await page.getByRole('button', { name: '新建角色' }).click()
  const notes = [
    '**Markdown 备注**',
    '<em style="display:none">HTML 说明</em>',
    '<img src="https://example.invalid/tavern-note.png" alt="外部图片">',
    '<a href="data:text/plain,fixture">其他地址类型</a>',
    '[公开来源](https://example.invalid/tavern-card)',
  ].join('\n\n')
  await page.getByLabel('创作者备注', { exact: true }).fill(notes)
  await page.getByRole('button', { name: '预览创作者备注' }).click()
  const preview = page.getByRole('region', { name: '创作者备注预览' })
  await expect(preview.locator('strong')).toHaveText('Markdown 备注')
  await expect(preview.locator('em')).toHaveText('HTML 说明')
  await expect(preview.locator('em')).not.toHaveAttribute('style')
  await expect(preview.locator('img')).toHaveCount(0)
  await expect(preview.locator('a', { hasText: '其他地址类型' })).not.toHaveAttribute('href')
  const published = preview.getByRole('link', { name: '公开来源' })
  await expect(published).toHaveAttribute('href', 'https://example.invalid/tavern-card')
  await expect(published).toHaveAttribute('rel', 'noopener noreferrer')
  expect(imageRequests).toBe(0)
  await expect(page.getByLabel('创作者备注', { exact: true })).toHaveValue(notes)
})

test('role library filters, sorts and preserves an unsaved draft during organization', async ({
  page,
}) => {
  const control = await fixture(page)
  await page.goto(routePath)
  const list = page.getByRole('region', { name: '角色列表' })
  for (const [name, tag] of [
    ['Aria', '剧情'],
    ['Zeta', '练习'],
  ] as const) {
    await page.getByRole('button', { name: '新建角色' }).click()
    await page.getByLabel('名称', { exact: true }).fill(name)
    await page.getByRole('button', { name: '保存角色' }).click()
    await expect(list.getByRole('button', { name, exact: true })).toBeVisible()
    const tags = page.getByRole('textbox', { name: '角色库标签', exact: true })
    await tags.fill(tag)
    await tags.press('Enter')
    await page.getByRole('button', { name: '保存标签', exact: true }).click()
    await expect(page.getByText('角色库标签已保存。')).toBeVisible()
  }
  await list.getByRole('button', { name: 'Aria', exact: true }).click()
  await page.getByLabel('人物描述', { exact: true }).fill('尚未保存的角色正文')
  await page.getByRole('button', { name: '收藏角色', exact: true }).click()
  await expect(page.getByRole('button', { name: '取消收藏', exact: true })).toHaveAttribute(
    'aria-pressed',
    'true',
  )
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('尚未保存的角色正文')
  expect([...control.rows.values()].find((row) => row.draft.name === 'Aria')?.organization).toEqual(
    { favorite: true, tags: ['剧情'] },
  )

  await list.getByRole('combobox', { name: '角色排序' }).press('ArrowDown')
  await page.getByRole('option', { name: '名称降序', exact: true }).click()
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  await expect(list.locator('.tavern-characters__items li button')).toHaveText(['Zeta', 'Aria'])
  await list.getByText('仅收藏', { exact: true }).click()
  await expect(list.getByRole('checkbox', { name: '仅收藏' })).toBeChecked()
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  await expect(list.locator('.tavern-characters__items li button')).toHaveText(['Aria'])
  await list.getByRole('button', { name: '清除筛选' }).click()
  await expect(list.locator('.tavern-characters__items li button')).toHaveText(['Aria', 'Zeta'])
  await list.getByText('排除标签', { exact: true }).click()
  await page.getByRole('option', { name: '剧情', exact: true }).click()
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  await expect(list.locator('.tavern-characters__items li button')).toHaveText(['Zeta'])
})

test('bulk classification and private tag management preserve the open editor', async ({
  page,
}) => {
  const control = await fixture(page)
  await page.goto(routePath)
  const list = page.getByRole('region', { name: '角色列表' })
  for (const name of ['Aria', 'Zeta']) {
    await page.getByRole('button', { name: '新建角色' }).click()
    await page.getByLabel('名称', { exact: true }).fill(name)
    await page.getByRole('button', { name: '保存角色', exact: true }).click()
    await expect(list.getByRole('button', { name, exact: true })).toBeVisible()
  }
  await page.getByLabel('人物描述', { exact: true }).fill('编辑草稿')
  await list.getByRole('button', { name: '批量分类', exact: true }).click()
  await list.getByRole('button', { name: '选中本页', exact: true }).click()
  await expect(list.getByText('已选 2 个角色', { exact: true })).toBeVisible()
  const input = list.getByRole('textbox', { name: '批量添加标签', exact: true })
  await input.fill('旅人')
  await input.press('Enter')
  await list.getByRole('combobox', { name: '批量收藏', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: '收藏选中角色', exact: true }).click()
  await list.getByRole('button', { name: '应用批量分类', exact: true }).click()
  await expect(page.getByText('已处理 2 个角色的分类。', { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '取消收藏', exact: true })).toBeVisible()
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('编辑草稿')
  expect([...control.rows.values()].map((row) => row.organization)).toEqual([
    { favorite: true, tags: ['旅人'] },
    { favorite: true, tags: ['旅人'] },
  ])

  await list.getByText('包含标签', { exact: true }).click()
  await page.getByRole('option', { name: '旅人', exact: true }).click()
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  const roleItems = list.locator('.tavern-characters__items')
  await list.getByRole('button', { name: '管理标签', exact: true }).click()
  await list.getByRole('combobox', { name: '当前标签', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: '旅人', exact: true }).click()
  await list.getByLabel('新标签名称', { exact: true }).fill('对话成员')
  await list.getByRole('button', { name: '重命名标签', exact: true }).click()
  await expect(page.getByText('已更新 2 个角色的库标签。', { exact: true })).toBeVisible()
  await expect(roleItems.getByText('对话成员', { exact: true })).toHaveCount(2)

  await list.getByRole('combobox', { name: '当前标签', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: '对话成员', exact: true }).click()
  await list.getByRole('button', { name: '从角色库移除', exact: true }).click()
  await page.getByRole('button', { name: '取消', exact: true }).click()
  await expect(roleItems.getByText('对话成员', { exact: true })).toHaveCount(2)
  await list.getByRole('button', { name: '从角色库移除', exact: true }).click()
  await page.getByRole('button', { name: '移除标签', exact: true }).click()
  await expect(list.getByText('对话成员', { exact: true })).toHaveCount(0)
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('编辑草稿')
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  await expect(page.getByText('角色已保存。', { exact: true })).toBeVisible()
  expect(
    [...control.rows.values()].find((row) => row.draft.name === 'Zeta')?.draft.description,
  ).toBe('编辑草稿')
})

test('bulk tag operations use a selection across pages and keep portable card tags', async ({
  page,
}) => {
  const control = await fixture(page)
  function seed(name: string, tags: string[] = [], embeddedTags: string[] = []) {
    const id = crypto.randomUUID()
    control.rows.set(id, {
      id,
      version: 1,
      updatedAtUtc: new Date().toISOString(),
      draft: {
        name,
        description: '',
        personality: '',
        scenario: '',
        greeting: '',
        exampleDialogue: '',
        alternateGreetings: [],
        metadata: { embeddedTags },
      },
      organization: { favorite: false, tags },
    })
    return id
  }
  const first = seed('A 同组', ['共同', '只在第一张'], ['现有', '新标签甲'])
  for (let index = 0; index < 28; index++) seed(`M ${index}`)
  seed('X 已分类', ['现有'])
  const last = seed('Z 同组', ['共同', '只在最后一张'], ['新标签乙'])
  await page.goto(routePath)
  const list = page.getByRole('region', { name: '角色列表' })
  await list.getByRole('button', { name: '批量分类', exact: true }).click()
  await list.getByRole('checkbox', { name: '选择 A 同组', exact: true }).press('Space')
  await expect(list.getByText('已选 1 个角色', { exact: true })).toBeVisible()
  await list.getByRole('button', { name: '下一页', exact: true }).click()
  await list.getByRole('checkbox', { name: '选择 Z 同组', exact: true }).press('Space')
  await expect(list.getByText('已选 2 个角色', { exact: true })).toBeVisible()
  async function chooseAction(label: string) {
    await list.getByRole('combobox', { name: '批量标签操作', exact: true }).press('ArrowDown')
    await page.getByRole('option', { name: label, exact: true }).click()
    await list.getByRole('button', { name: '应用批量分类', exact: true }).click()
  }
  await chooseAction('清除选中角色的共有标签')
  await page.getByRole('button', { name: '取消', exact: true }).click()
  expect(control.rows.get(first)?.organization?.tags).toEqual(['共同', '只在第一张'])
  await list.getByRole('button', { name: '应用批量分类', exact: true }).click()
  await page.getByRole('button', { name: '清除标签', exact: true }).click()
  await expect(page.getByText('已处理 2 个角色的分类。', { exact: true })).toBeVisible()
  expect(control.rows.get(first)?.organization?.tags).toEqual(['只在第一张'])
  expect(control.rows.get(last)?.organization?.tags).toEqual(['只在最后一张'])
  await list.getByLabel('角色名称', { exact: true }).fill('同组')
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  await expect(list.locator('.tavern-characters__items li')).toHaveCount(2)

  await list.getByRole('button', { name: '选中本页', exact: true }).click()
  await chooseAction('仅采纳角色库已有的内嵌标签')
  await expect(page.getByText('已处理 2 个角色的分类。', { exact: true })).toBeVisible()
  expect(control.rows.get(first)?.organization?.tags).toEqual(['只在第一张', '现有'])
  expect(control.rows.get(last)?.organization?.tags).toEqual(['只在最后一张'])
  await list.getByRole('button', { name: '选中本页', exact: true }).click()
  await chooseAction('采纳所有内嵌标签')
  await expect(page.getByText('已处理 2 个角色的分类。', { exact: true })).toBeVisible()
  expect(control.rows.get(first)?.organization?.tags).toEqual(['只在第一张', '现有', '新标签甲'])
  expect(control.rows.get(last)?.organization?.tags).toEqual(['只在最后一张', '新标签乙'])
  await list.getByRole('button', { name: '选中本页', exact: true }).click()
  await chooseAction('清除全部库标签')
  await page.getByRole('button', { name: '清除标签', exact: true }).click()
  await expect(page.getByText('已处理 2 个角色的分类。', { exact: true })).toBeVisible()
  expect(control.rows.get(first)?.organization?.tags).toEqual([])
  expect(control.rows.get(last)?.organization?.tags).toEqual([])
  expect(control.rows.get(first)?.draft.metadata?.embeddedTags).toEqual(['现有', '新标签甲'])
})

test('closed folders and tag colors survive backup and restore from the character library', async ({
  page,
}) => {
  await fixture(page, true, true)
  await page.goto(routePath)
  const list = page.getByRole('region', { name: '角色列表' })
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('资料角色')
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  await expect(list.getByRole('button', { name: '资料角色', exact: true })).toBeVisible()
  const tagInput = page.getByRole('textbox', { name: '角色库标签', exact: true })
  await tagInput.fill('旧资料')
  await tagInput.press('Enter')
  await page.getByRole('button', { name: '保存标签', exact: true }).click()
  await list.getByRole('button', { name: '管理标签', exact: true }).click()
  await list.getByRole('combobox', { name: '当前标签', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: '旧资料', exact: true }).click()
  await list.getByLabel('标签背景色', { exact: true }).fill('#123456')
  await list.getByLabel('标签文字色', { exact: true }).fill('#FFFFFF')
  await list.getByRole('combobox', { name: '文件夹类型', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: '封闭文件夹', exact: true }).click()
  await list.getByText('显示标签文件夹', { exact: true }).click()
  await list.getByRole('button', { name: '保存布局', exact: true }).click()
  const folder = list.getByRole('navigation', { name: '角色文件夹', exact: true })
  await expect(folder.getByRole('button', { name: '旧资料', exact: true })).toBeVisible()
  await expect(list.getByRole('button', { name: '资料角色', exact: true })).toHaveCount(0)
  await folder.getByRole('button', { name: '旧资料', exact: true }).click()
  await expect(list.getByRole('button', { name: '资料角色', exact: true })).toBeVisible()
  const tagChip = list.locator('.tavern-characters__items').getByText('旧资料', { exact: true })
  await expect(tagChip).toHaveCSS('color', 'rgb(255, 255, 255)')
  await expect(tagChip.locator('..')).toHaveCSS('background-color', 'rgb(18, 52, 86)')

  const downloading = page.waitForEvent('download')
  await list.getByRole('button', { name: '下载分类备份', exact: true }).click()
  const download = await downloading
  expect(download.suggestedFilename()).toBe('whaledeck-character-library.json')
  const backup = await readFile((await download.path())!)
  expect(JSON.parse(backup.toString()).tags[0]).toEqual({
    name: '旧资料',
    background: '#123456',
    textColor: '#FFFFFF',
    folder: 'closed',
  })
  await list.getByText('显示标签文件夹', { exact: true }).click()
  await list.getByRole('button', { name: '保存布局', exact: true }).click()
  await expect(folder).toHaveCount(0)
  await expect(list.getByRole('button', { name: '从备份恢复', exact: true })).toBeEnabled()
  await list.getByLabel('选择角色库备份', { exact: true }).setInputFiles({
    name: 'whaledeck-character-library.json',
    mimeType: 'application/json',
    buffer: backup,
  })
  await page.getByRole('button', { name: '恢复分类', exact: true }).click()
  await expect(folder.getByRole('button', { name: '旧资料', exact: true })).toBeVisible()
  await expect(list.getByRole('button', { name: '资料角色', exact: true })).toHaveCount(0)
  await folder.getByRole('button', { name: '旧资料', exact: true }).click()
  await expect(list.getByRole('button', { name: '资料角色', exact: true })).toBeVisible()
})

test('card token sorting and saved-text statistics use the selected tokenizer', async ({
  page,
}) => {
  const control = await fixture(page)
  function seed(
    name: string,
    cl100k: Omit<TavernCharacterTokenStatistics, 'encoding'>,
    o200k: Omit<TavernCharacterTokenStatistics, 'encoding'>,
  ) {
    const id = crypto.randomUUID()
    control.rows.set(id, {
      id,
      version: 1,
      updatedAtUtc: new Date().toISOString(),
      draft: {
        name,
        description: '',
        personality: '',
        scenario: '',
        greeting: '',
        exampleDialogue: '',
        alternateGreetings: [],
      },
      organization: { favorite: false, tags: [] },
    })
    control.tokenStatistics.set(id, {
      cl100k_base: { encoding: 'cl100k_base', ...cl100k },
      o200k_base: { encoding: 'o200k_base', ...o200k },
    })
  }
  seed(
    'Token probe A',
    { permanent: 18, opening: 18, alternateGreetings: 8, exampleDialogue: 2, total: 46 },
    { permanent: 14, opening: 11, alternateGreetings: 5, exampleDialogue: 2, total: 32 },
  )
  const other = { permanent: 39, opening: 0, alternateGreetings: 0, exampleDialogue: 0, total: 39 }
  seed('Token probe B', other, other)
  await page.goto(routePath)
  const list = page.getByRole('region', { name: '角色列表' })
  await list.getByRole('combobox', { name: '角色排序', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: '卡片 token 最多', exact: true }).click()
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  const names = list.locator('.tavern-characters__items li button')
  await expect(names).toHaveText(['Token probe A', 'Token probe B'])
  await expect(list.getByText('46 token', { exact: true })).toBeVisible()
  await list.getByRole('combobox', { name: '角色列表分词方式', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: 'o200k_base', exact: true }).click()
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  await expect(names).toHaveText(['Token probe B', 'Token probe A'])

  await list.getByRole('button', { name: 'Token probe A', exact: true }).click()
  const editor = page.getByRole('region', { name: '角色编辑' })
  await editor.getByLabel('人物描述', { exact: true }).fill('仍在编辑中的正文')
  await editor.getByRole('button', { name: '统计已保存文本', exact: true }).click()
  await expect(editor.getByText('46', { exact: true })).toBeVisible()
  await editor.getByRole('combobox', { name: '文本统计分词方式', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: 'o200k_base', exact: true }).click()
  await expect(editor.getByText('46', { exact: true })).toHaveCount(0)
  await editor.getByRole('button', { name: '统计已保存文本', exact: true }).click()
  await expect(editor.getByText('32', { exact: true })).toBeVisible()
  await expect(editor.getByLabel('人物描述', { exact: true })).toHaveValue('仍在编辑中的正文')
})

test('chat archives rank the character library and display saved activity', async ({ page }) => {
  const control = await fixture(page)
  for (const [name, count, latest] of [
    ['岸边旅人 A', 2, '2026-12-01T12:00:00Z'],
    ['岸边旅人 B', 1, '2026-12-02T12:00:00Z'],
    ['岸边旅人 C', 0, null],
  ] as const) {
    const id = crypto.randomUUID()
    control.rows.set(id, {
      id,
      version: 1,
      updatedAtUtc: new Date().toISOString(),
      draft: {
        name,
        description: '',
        personality: '',
        scenario: '',
        greeting: '',
        alternateGreetings: [],
        exampleDialogue: '',
      },
    })
    control.chatStatistics.set(id, { conversations: count, lastActivityAtUtc: latest })
  }
  await page.goto(routePath)
  const list = page.getByRole('region', { name: '角色列表' })
  const names = list.locator('.tavern-characters__items li button')

  async function sort(label: string) {
    await list.getByRole('combobox', { name: '角色排序', exact: true }).press('ArrowDown')
    await page.getByRole('option', { name: label, exact: true }).click()
    await list.getByRole('button', { name: '搜索', exact: true }).click()
  }

  await sort('聊天档案最少')
  await expect(names).toHaveText(['岸边旅人 C', '岸边旅人 B', '岸边旅人 A'])
  await expect(list.getByText('0 份聊天', { exact: true })).toBeVisible()
  await sort('聊天档案最多')
  await expect(names).toHaveText(['岸边旅人 A', '岸边旅人 B', '岸边旅人 C'])
  await sort('最近聊天')
  await expect(names).toHaveText(['岸边旅人 B', '岸边旅人 A', '岸边旅人 C'])

  await list.getByRole('button', { name: '岸边旅人 A', exact: true }).click()
  const editor = page.getByRole('region', { name: '角色编辑' })
  await editor.getByLabel('人物描述', { exact: true }).fill('待保存的卡片描述')
  await editor.getByRole('button', { name: '查看聊天统计', exact: true }).click()
  await expect(editor.getByText('保存的聊天档案', { exact: true })).toBeVisible()
  await expect(editor.getByText('2', { exact: true })).toBeVisible()
  await expect(editor.getByLabel('人物描述', { exact: true })).toHaveValue('待保存的卡片描述')
})

test('a use-only role can manage a private avatar without dropping edits', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' })
  const control = await fixture(page)
  await page.goto(routePath)
  await page.getByRole('button', { name: '新建角色' }).click()
  await page.getByLabel('名称', { exact: true }).fill('头像角色')
  await page.getByRole('button', { name: '保存角色' }).click()
  await page.getByLabel('人物描述', { exact: true }).fill('尚未保存的内容')
  const chooser = page.waitForEvent('filechooser')
  await page.getByRole('button', { name: '上传头像', exact: true }).click()
  const still = page.waitForResponse((response) =>
    response.url().endsWith('/avatar.png?still=true'),
  )
  await (
    await chooser
  ).setFiles({
    name: 'portrait.png',
    mimeType: 'image/png',
    buffer: portraitPng,
  })
  const response = await still
  expect(response.status()).toBe(200)
  const portrait = page.getByRole('img', { name: '角色头像' })
  await expect(portrait).toBeVisible()
  await expect(portrait).toHaveJSProperty('naturalWidth', 1)
  // Verify the exact private bytes the application rendered, independently of
  // Playwright's intercepted network-body transport.
  const rendered = await portrait.evaluate(async (image: HTMLImageElement) => {
    if (!image.src.startsWith('blob:'))
      throw new Error('Private avatar must use its authenticated blob')
    const file = await fetch(image.src)
    return Array.from(new Uint8Array(await file.arrayBuffer()))
  })
  expect(Buffer.from(rendered)).toEqual(portraitPng)
  await page.getByLabel('选择角色头像').setInputFiles({
    name: 'invalid.png',
    mimeType: 'image/png',
    buffer: Buffer.from('invalid fixture'),
  })
  await expect(page.getByText('PNG 或 APNG 图像无效，或其尺寸超过限制。')).toBeVisible()
  await expect(portrait).toHaveJSProperty('naturalWidth', 1)
  await expect(page.getByRole('button', { name: '下载 PNG' })).toHaveCount(0)
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('尚未保存的内容')
  await page.getByRole('button', { name: '移除头像' }).click()
  await expect(page.getByRole('img', { name: '角色头像' })).toHaveCount(0)
  await page.getByRole('button', { name: '保存角色' }).click()
  await expect(page.getByText('角色已保存。')).toBeVisible()
  expect(control.writes.slice(1, 3).map(({ method, body }) => [method, body])).toEqual([
    ['PUT', 1],
    ['DELETE', 2],
  ])
  expect(control.rows.get(control.writes[0]!.id)?.draft.description).toBe('尚未保存的内容')
})

test('JSON import, explicit replacement and export through the canonical character route', async ({
  page,
}) => {
  const control = await fixture(page, true, true)
  const card = (name: string) => ({
    spec: 'chara_card_v2',
    spec_version: '2.0',
    data: {
      name,
      description: '角色卡正文',
      personality: '',
      scenario: '',
      first_mes: '欢迎',
      mes_example: '',
      alternate_greetings: ['请坐'],
      extensions: { marker: '保留信息' },
    },
  })
  await page.goto('/tavern/characters')
  await expect(page).toHaveURL(/\/ai\/characters$/)
  await expect(page.getByRole('button', { name: '导入角色卡', exact: true })).toBeVisible()
  const upload = async (label: string, name: string) => {
    const chooser = page.waitForEvent('filechooser')
    await page.getByRole('button', { name: label, exact: true }).click()
    await (
      await chooser
    ).setFiles({
      name: 'role.json',
      mimeType: 'application/json',
      buffer: Buffer.from(JSON.stringify(card(name))),
    })
  }
  await upload('导入角色卡', '导入角色')
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue('导入角色')
  await upload('替换角色卡', '替换角色')
  const confirmation = page.getByRole('dialog', { name: '替换角色卡', exact: true })
  await confirmation.getByRole('button', { name: '取消', exact: true }).click()
  expect(control.writes).toHaveLength(1)
  await upload('替换角色卡', '替换角色')
  await confirmation.getByRole('button', { name: '确认替换', exact: true }).click()
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue('替换角色')
  expect(control.writes).toEqual([
    { method: 'PUT', id: control.writes[0]!.id, body: 0 },
    { method: 'PUT', id: control.writes[0]!.id, body: 1 },
  ])
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: '下载 JSON', exact: true }).click()
  const saved = await download
  expect(saved.suggestedFilename()).toBe(`tavern-character-${control.writes[0]!.id}.json`)
  expect(JSON.parse(await readFile(await saved.path(), 'utf8'))).toEqual(card('替换角色'))
})

test('import preview keeps the old role until the user selects and confirms card tags', async ({
  page,
}) => {
  const control = await fixture(page, true, true)
  await page.goto(routePath)
  const list = page.getByRole('region', { name: '角色列表' })
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('原有资料')
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  await list.getByRole('button', { name: '原有资料', exact: true }).click()
  const tagInput = page.getByRole('textbox', { name: '角色库标签', exact: true })
  await tagInput.fill('已有分类')
  await tagInput.press('Enter')
  await page.getByRole('button', { name: '保存标签', exact: true }).click()
  await expect(page.getByText('角色库标签已保存。', { exact: true })).toBeVisible()

  await page.getByText('导入前选择内嵌标签', { exact: true }).click()
  const picker = page.waitForEvent('filechooser')
  await page.getByRole('button', { name: '替换角色卡', exact: true }).click()
  await (
    await picker
  ).setFiles({
    name: 'replace.json',
    mimeType: 'application/json',
    buffer: Buffer.from(
      JSON.stringify({
        spec: 'chara_card_v2',
        spec_version: '2.0',
        data: {
          name: '预览替换后的资料',
          description: '',
          personality: '',
          scenario: '',
          first_mes: '',
          mes_example: '',
          alternate_greetings: [],
          tags: ['已有分类', '采纳此项', '保留在原卡'],
        },
      }),
    ),
  })
  const dialog = page.getByRole('dialog', { name: '选择角色卡标签', exact: true })
  await expect(dialog).toBeVisible()
  await expect(dialog.getByText('预览替换后的资料', { exact: true })).toBeVisible()
  await expect(list.getByRole('button', { name: '原有资料', exact: true })).toBeVisible()
  expect([...control.rows.values()][0]?.draft.name).toBe('原有资料')
  await dialog.getByRole('button', { name: '选择已有标签', exact: true }).click()
  await dialog.getByText('已有分类', { exact: true }).first().waitFor()
  const tagPicker = dialog.getByRole('combobox', { name: '导入到角色库的标签', exact: true })
  await tagPicker.press('ArrowDown')
  await page.getByRole('option', { name: '采纳此项', exact: true }).click()
  await tagPicker.press('Escape')
  await dialog.getByRole('button', { name: '确认替换角色卡', exact: true }).click()
  await expect(dialog).toHaveCount(0)
  await expect(list.getByRole('button', { name: '预览替换后的资料', exact: true })).toBeVisible()
  expect([...control.rows.values()][0]?.organization?.tags).toEqual(['已有分类', '采纳此项'])
  expect([...control.rows.values()][0]?.draft.metadata?.embeddedTags).toEqual([
    '已有分类',
    '采纳此项',
    '保留在原卡',
  ])

  await page.getByRole('button', { name: '从链接导入', exact: true }).click()
  const linkPrompt = page.getByRole('dialog', { name: '从链接导入角色卡', exact: true })
  await linkPrompt
    .getByRole('textbox')
    .fill('https://raw.githubusercontent.com/example/cards/role.json')
  await linkPrompt.getByRole('button', { name: '预览标签', exact: true }).click()
  await expect(dialog).toBeVisible()
  const discarded = page.waitForResponse(
    (response) =>
      response.request().method() === 'DELETE' && response.url().includes('/card-preview/'),
  )
  await dialog.getByRole('button', { name: '取消导入', exact: true }).click()
  expect((await discarded).status()).toBe(204)
  expect([...control.rows.values()]).toHaveLength(1)
})

test('PNG role-card upload and download use the private binary endpoints', async ({ page }) => {
  const control = await fixture(page, true, true)
  await page.goto(routePath)
  const chooser = page.waitForEvent('filechooser')
  await page.getByRole('button', { name: '导入角色卡', exact: true }).click()
  await (await chooser).setFiles({ name: 'role.apng', mimeType: 'image/apng', buffer: portraitPng })
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue('图像角色')
  expect(control.writes).toHaveLength(1)
  expect(control.writes[0]?.body).toEqual({ version: 0, contentType: 'image/png' })
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: '下载 PNG', exact: true }).click()
  const saved = await download
  expect(saved.suggestedFilename()).toBe(`tavern-character-${control.writes[0]!.id}.png`)
  expect(await readFile(await saved.path())).toEqual(portraitPng)
})

test('CHARX upload and download use the archive endpoint', async ({ page }) => {
  const control = await fixture(page, true, true)
  const file = Buffer.from([0x50, 0x4b, 0x03, 0x04])
  await page.goto(routePath)
  const chooser = page.waitForEvent('filechooser')
  await page.getByRole('button', { name: '导入角色卡', exact: true }).click()
  await (await chooser).setFiles({ name: 'role.charx', mimeType: 'application/zip', buffer: file })
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue('附件角色')
  expect(control.writes[0]?.body).toEqual({ version: 0, contentType: 'application/zip' })
  await page.getByRole('button', { name: '下载 JSON', exact: true }).click()
  await expect(page.getByText('请下载 CHARX，以保留角色卡中的全部附加文件。')).toBeVisible()
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: '下载 CHARX', exact: true }).click()
  const saved = await download
  expect(saved.suggestedFilename()).toBe('tavern-character-' + control.writes[0]!.id + '.charx')
  expect(await readFile(await saved.path())).toEqual(file)
})

test('link import and explicit replacement keep the saved role after a download failure', async ({
  page,
}) => {
  const control = await fixture(page, true, true)
  const source = 'https://raw.githubusercontent.com/example/card/main/'
  const communityPage = 'https://chub.ai/characters/example/role'
  await page.goto(routePath)
  await page.getByRole('button', { name: '从链接导入', exact: true }).click()
  const create = page.getByRole('dialog', { name: '从链接导入角色卡' })
  await create.getByRole('textbox').fill(communityPage)
  await create.getByRole('button', { name: '导入', exact: true }).click()
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue('链接导入角色')
  await page.getByRole('button', { name: '用链接替换', exact: true }).click()
  const replace = page.getByRole('dialog', { name: '用链接替换角色卡' })
  await replace.getByRole('button', { name: '取消', exact: true }).click()
  expect(control.writes).toHaveLength(1)
  await page.getByRole('button', { name: '用链接替换', exact: true }).click()
  await replace.getByRole('textbox').fill(source + 'missing.json')
  await replace.getByRole('button', { name: '确认替换', exact: true }).click()
  await expect(page.getByText('暂时无法下载角色卡，请确认原链接仍可访问。')).toBeVisible()
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue('链接导入角色')
  await page.getByRole('button', { name: '用链接替换', exact: true }).click()
  await replace.getByRole('textbox').fill(source + 'updated.json')
  await replace.getByRole('button', { name: '确认替换', exact: true }).click()
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue('链接替换角色')
  expect(control.writes.map(({ body }) => body)).toEqual([
    { version: 0, source: communityPage },
    { version: 1, source: source + 'missing.json' },
    { version: 1, source: source + 'updated.json' },
  ])
})

test('character world book links preserve the separate unsaved character draft', async ({
  page,
}) => {
  const control = await fixture(page)
  const bindings = await bindingFixture(page)
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto(routePath)
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('连接世界书的角色')
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  await page.getByRole('button', { name: '角色世界书', exact: true }).waitFor()
  await page.getByLabel('人物描述', { exact: true }).fill('尚未保存的角色描述')
  await page.getByRole('button', { name: '角色世界书', exact: true }).click()
  await chooseBinding(page, '潮汐资料')
  await chooseBinding(page, '灯塔资料')
  const dialog = page.getByRole('dialog', { name: '角色世界书', exact: true })
  const primary = dialog.getByRole('combobox', { name: '主世界书', exact: true })
  await primary.focus()
  await primary.press('ArrowDown')
  await page
    .getByRole('listbox', { name: '主世界书', exact: true })
    .getByRole('option', { name: '灯塔资料', exact: true })
    .click()
  await saveBinding(page, '角色世界书')
  expect(bindings.writes[0]?.scope).toBe('character')
  expect(bindings.writes[0]?.targetId).toBe(control.writes[0]!.id)
  expect(bindings.writes[0]?.primaryBookId).toBe(bindings.books[1]!.id)
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  await page
    .getByRole('dialog', { name: '角色世界书', exact: true })
    .getByRole('button', { name: '关闭', exact: true })
    .click()
  await expect(page.getByLabel('人物描述', { exact: true })).toHaveValue('尚未保存的角色描述')
  expect(control.writes).toHaveLength(1)
})

test('installed card import reads the persisted resource when captured response bodies are unavailable', async ({
  page,
}) => {
  await fixture(page, true, true)
  await page.goto(routePath)
  const { prepareInstalledCardImport, importInstalledWorldBookCard } =
    await import('../../deploy/validation/installed_tavern_character_worldbook.mjs')
  await prepareInstalledCardImport({ page, expect })
  let capturedBodyReads = 0
  const observedPage = new Proxy(page, {
    get(target, key) {
      if (key === 'waitForResponse')
        return async (...args: Parameters<Page['waitForResponse']>) => {
          const response = await target.waitForResponse(...args)
          return {
            status: () => response.status(),
            url: () => response.url(),
            json: async () => {
              capturedBodyReads++
              throw Error('Captured response body unavailable')
            },
          }
        }
      const value = Reflect.get(target, key)
      return typeof value === 'function' ? value.bind(target) : value
    },
  })
  const read = (target: Page, path: string) =>
    target.evaluate(async (path) => {
      const response = await fetch(path, { credentials: 'same-origin' })
      return { status: response.status, data: await response.json() }
    }, path)
  const card = {
    spec: 'chara_card_v2',
    spec_version: '2.0',
    data: {
      name: '持久读取导入角色',
      description: 'persisted body',
      personality: '',
      scenario: '',
      first_mes: '',
      alternate_greetings: [],
      mes_example: '',
    },
  }
  const result = await importInstalledWorldBookCard({
    page: observedPage,
    read,
    expect,
    expectedName: card.data.name,
    file: {
      name: 'persisted-card.json',
      mimeType: 'application/json',
      buffer: Buffer.from(JSON.stringify(card)),
    },
  })
  expect(result.draft.name).toBe(card.data.name)
  expect(result.draft.description).toBe('persisted body')
  expect(capturedBodyReads).toBe(0)
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue(card.data.name)
})
