import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import type { TavernConversation } from '@/services/tavernConversations'

beforeEach(() => vi.resetModules())
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

it('sends browser presentation preferences to all three inspections without a client clock', async () => {
  const formatter = new Intl.DateTimeFormat('en', { timeZone: 'Asia/Shanghai' })
  vi.spyOn(Intl, 'DateTimeFormat').mockReturnValue(formatter)
  vi.spyOn(navigator, 'language', 'get').mockReturnValue('zh-CN')
  const requests: { url: URL; body: unknown }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn<typeof fetch>(async (url, options) => {
      const parsed = new URL(String(url), 'http://localhost')
      if (parsed.pathname.endsWith('/auth/csrf'))
        return new Response(JSON.stringify({ headerName: 'X-CSRF-TOKEN', token: 'test-token' }))
      requests.push({ url: parsed, body: options?.body ? JSON.parse(String(options.body)) : null })
      return new Response('{}')
    }),
  )
  const { tavernConversations } = await import('@/services/tavernConversations')
  const { tavernWorldScan } = await import('@/services/tavernWorldScan')
  const { tavernRegex } = await import('@/services/tavernRegex')
  const chat = { id: '11111111-1111-4111-8111-111111111111', version: 1 } as TavernConversation
  const signal = new AbortController().signal
  await tavernConversations.context(chat, 'cl100k_base', 8192, signal)
  await tavernWorldScan.inspect(chat, null, 0, null, signal)
  await tavernRegex.inspect(
    chat,
    { targetId: '', version: 0, enabled: true, scripts: [] },
    { targetId: '', version: 0, enabled: true, scripts: [] },
    'private test text',
    { placement: 5, isMarkdown: false, isPrompt: true, isEdit: false, depth: null },
    null,
    signal,
  )
  expect(requests).toHaveLength(3)
  for (const request of requests.slice(0, 2)) {
    expect(request.url.searchParams.get('timeZoneId')).toBe('Asia/Shanghai')
    expect(request.url.searchParams.get('locale')).toBe('zh-CN')
    expect(request.url.searchParams.has('now')).toBe(false)
  }
  expect(requests[2]!.body).toMatchObject({
    time: { timeZoneId: 'Asia/Shanghai', locale: 'zh-CN' },
  })
  expect(Object.keys((requests[2]!.body as { time: object }).time)).toEqual([
    'timeZoneId',
    'locale',
  ])
})

it('uses UTC when timezone discovery is unavailable and keeps the language preference', async () => {
  vi.spyOn(Intl, 'DateTimeFormat').mockImplementation(() => {
    throw new Error('timezone unavailable')
  })
  vi.spyOn(navigator, 'language', 'get').mockReturnValue('en-US')
  const { browserTavernTime } = await import('@/services/tavernTime')
  expect(browserTavernTime()).toEqual({ timeZoneId: 'UTC', locale: 'en-US' })
})
