import { expect, type Page } from '@playwright/test'
import type { TavernWorldBook, TavernWorldBookBinding } from '../../src/services/tavernWorldBooks'
import type { TavernWorldScanSettings } from '../../src/services/tavernWorldScan'

// UI-only HTTP fixture. The ordering outcomes are explicit cases from native tests, not a second scanner.
export async function worldSourceOrderFixture(page: Page, books: Map<string, TavernWorldBook>) {
  const targets = {
    global: '00000000-0000-0000-0000-000000000000',
    character: 'c4485ae0-6828-4e1b-b4ef-cb953917b15a',
    chat: '099be0e1-d017-4489-a817-c769a9a16159',
    persona: 'f05a716f-8745-400a-8c5e-d510cfb693f3',
  }
  const originalBook = '203ca503-a9c9-4941-9200-107292c288a0',
    now = new Date().toISOString()
  books.set(originalBook, {
    id: originalBook,
    version: 1,
    updatedAtUtc: now,
    draft: { name: '原有四范围书', description: '', entries: [] },
  })
  const roleName = '来源排序角色'
  const role = {
    id: targets.character,
    version: 1,
    updatedAtUtc: now,
    organization: { favorite: false, tags: [] },
    draft: {
      name: roleName,
      description: '',
      personality: '',
      scenario: '',
      greeting: '',
      alternateGreetings: [],
      exampleDialogue: '',
    },
  }
  const conversation = {
    id: targets.chat,
    characterId: targets.character,
    characterName: roleName,
    title: '来源排序聊天',
    version: 1,
    createdAtUtc: now,
    updatedAtUtc: now,
    personaId: targets.persona,
  }
  const personas = {
    version: 4,
    draft: {
      personas: [
        {
          id: targets.persona,
          name: '来源排序身份',
          title: '',
          description: '',
          position: 'prompt',
          depth: 0,
          role: 'system',
        },
      ],
      activeId: targets.persona,
      defaultId: targets.persona,
      characterConnections: [],
      allowMultipleCharacterConnections: false,
      autoLock: false,
    },
    avatarIds: [],
  }
  const bindings = new Map<string, TavernWorldBookBinding>()
  for (const [scope, id] of Object.entries(targets))
    bindings.set(scope, {
      scope: scope as TavernWorldBookBinding['scope'],
      targetId: id,
      version: 0,
      targetVersion: scope === 'global' ? 0 : scope === 'persona' ? 4 : 1,
      bookIds: [originalBook],
      primaryBookId: scope === 'character' ? originalBook : null,
      availableBooks: [],
    })
  const originalDraft: TavernWorldScanSettings['draft'] = {
    depth: 3,
    includeNames: false,
    caseSensitive: true,
    wholeWords: false,
    insertionStrategy: 'global-first',
    recursive: true,
    maximumSteps: 2,
    minimumActivations: 0,
    minimumDepthMaximum: 4,
    budgetPercent: 9.75,
    budgetCap: 99,
    useGroupScoring: true,
    notifyOnOverflow: false,
  }
  let settings: TavernWorldScanSettings = { version: 7, draft: structuredClone(originalDraft) }
  const settingWrites: unknown[] = []
  const rows = () =>
    [...books.values()].map((book) => ({
      id: book.id,
      name: book.draft.name,
      version: book.version,
      entries: book.draft.entries.length,
      updatedAtUtc: now,
    }))
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request(),
      url = new URL(request.url()),
      path = url.pathname.replace('/api/v1/', ''),
      method = request.method()
    const respond = (json: unknown, status = 200) =>
      route.fulfill({ json, status, headers: { 'cache-control': 'no-store' } })
    if (path === 'tavern/worldbook-scan-settings') {
      if (method === 'GET') return respond(settings)
      const command = request.postDataJSON()
      expect(command.expectedVersion).toBe(settings.version)
      settings = { version: settings.version + 1, draft: command.draft }
      settingWrites.push(command)
      return respond(settings)
    }
    if (path.startsWith('tavern/worldbooks/bindings/')) {
      const scope = path.split('/').at(-2)!,
        current = bindings.get(scope)!
      expect(path.split('/').at(-1)).toBe(targets[scope as keyof typeof targets])
      if (method === 'GET') return respond({ ...current, availableBooks: rows() })
      const command = request.postDataJSON()
      expect(command.expectedVersion).toBe(current.version)
      expect(command.targetVersion).toBe(current.targetVersion)
      const result = {
        ...current,
        version: current.version + 1,
        bookIds: command.bookIds,
        primaryBookId: command.primaryBookId ?? null,
      }
      bindings.set(scope, result)
      return respond({ ...result, availableBooks: rows() })
    }
    if (path.startsWith('tavern/worldbooks')) return route.fallback()
    if (path === 'tavern/personas/conversations/' + conversation.id + '/enter') {
      expect(request.postDataJSON().expectedVersion).toBe(personas.version)
      return respond({
        settings: {
          ...personas,
          worldBookBindings: [
            {
              personaId: targets.persona,
              version: bindings.get('persona')!.version,
              bookId: bindings.get('persona')!.bookIds[0] ?? null,
            },
          ],
        },
        conversation,
        selectedId: targets.persona,
        choices: [],
      })
    }
    if (path === 'tavern/personas')
      return respond({
        ...personas,
        worldBookBindings: [
          {
            personaId: targets.persona,
            version: bindings.get('persona')!.version,
            bookId: bindings.get('persona')!.bookIds[0] ?? null,
          },
        ],
      })
    if (/^tavern\/personas\/.+\/avatar\.png$/.test(path)) return route.fulfill({ status: 204 })
    if (path === 'tavern/characters/access') return respond({ allowed: true, canTransfer: true })
    if (path === 'tavern/characters/layout')
      return respond({ version: 0, foldersEnabled: false, tags: [] })
    if (path === 'tavern/characters/tags') return respond([])
    if (path === 'tavern/characters')
      return respond({
        items: [
          {
            id: role.id,
            name: roleName,
            version: 1,
            organization: role.organization,
            updatedAtUtc: now,
          },
        ],
        nextOffset: null,
      })
    if (path === 'tavern/characters/' + role.id) return respond(role)
    if (path.includes('/token-statistics'))
      return respond({
        encoding: 'cl100k_base',
        permanent: 0,
        opening: 0,
        alternateGreetings: 0,
        exampleDialogue: 0,
        total: 0,
      })
    if (path.startsWith('tavern/characters/') && path.endsWith('.png'))
      return route.fulfill({ status: 204 })
    if (path === 'ai/conversations') return respond({ items: [conversation], nextOffset: null })
    if (path === 'ai/conversations/' + conversation.id)
      return respond({ conversation, messages: [] })
    if (path === 'ai/conversations/' + conversation.id + '/context') {
      const scopes = [...bindings.values()]
      const ids = [...new Set(scopes.flatMap((item) => item.bookIds))]
      return respond({
        conversationId: conversation.id,
        conversationVersion: 1,
        characterId: role.id,
        characterVersion: 1,
        tokenizer: 'cl100k_base',
        maximumTextTokens: 8192,
        textTokens: 0,
        fitsTextBudget: true,
        excludedMessages: 0,
        snapshotHash: 'UI_CONTEXT_FIXTURE',
        items: [],
        generationMode: 'normal',
        personaSettingsVersion: 4,
        personaId: targets.persona,
        worldBooksApplied: false,
        worldBooks: ids.map((id) => ({
          ...rows().find((book) => book.id === id),
          scopes: scopes.filter((item) => item.bookIds.includes(id)).map((item) => item.scope),
          characterPrimary: bindings.get('character')!.primaryBookId === id,
        })),
        worldBookScopes: scopes.map((item) => ({
          scope: item.scope,
          targetId: item.targetId,
          version: item.version,
          bookIds: item.bookIds,
          primaryBookId: item.primaryBookId,
        })),
      })
    }
    if (path === 'ai/conversations/' + conversation.id + '/worldbook-scan') {
      const hash =
        'UI_ORDER_FIXTURE_' +
        settings.version +
        '_' +
        [...bindings.values()].map((row) => row.version).join('_')
      if (url.searchParams.has('snapshot') && url.searchParams.get('snapshot') !== hash)
        return respond({ code: 'TAVERN_WORLD_SCAN_CHANGED' }, 409)
      const indices =
        settings.draft.insertionStrategy === 'character-first'
          ? [2, 4, 1, 0, 3]
          : settings.draft.insertionStrategy === 'global-first'
            ? [2, 4, 0, 3, 1]
            : [2, 4, 0, 1, 3]
      const items = indices.flatMap((index) => {
        const book = [...books.values()].find(
          (book) => book.draft.name === '实装来源排序 ' + index,
        )!
        expect(book).toBeDefined()
        return [0, 1].map((uid) => ({
          bookId: book.id,
          bookVersion: book.version,
          uid,
          title: book.draft.entries.find((item) => item.uid === uid)!.title,
          status: 'constant',
          depth: settings.draft.depth,
          sourceScope: ['global', 'character', 'chat', 'global', 'persona'][index],
        }))
      })
      const offset = Number(url.searchParams.get('offset') ?? 0),
        take = Number(url.searchParams.get('take') ?? 30)
      return respond({
        settingsVersion: settings.version,
        settings: settings.draft,
        entries: 10,
        matched: 10,
        unresolved: 0,
        workBytes: 1000,
        items: items.slice(offset, offset + take),
        nextOffset: items.length > offset + take ? offset + take : null,
        snapshotHash: hash,
        activationEvaluated: false,
        promptApplied: false,
        generationMode: 'normal',
      })
    }
    return route.fallback()
  })
  return { targets, originalBook, originalDraft, settings: () => settings, bindings, settingWrites }
}
