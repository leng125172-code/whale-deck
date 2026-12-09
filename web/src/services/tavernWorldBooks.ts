import { apiRequest } from '@/services/apiClient'

export const tavernWorldBookPath = '/ai/worlds'
export const globalWorldBookTarget = '00000000-0000-0000-0000-000000000000'
export type WorldBookScope = 'global' | 'character' | 'persona' | 'chat'
export interface TavernWorldBookBinding {
  scope: WorldBookScope
  targetId: string
  version: number
  targetVersion: number
  bookIds: string[]
  primaryBookId?: string | null
  availableBooks: TavernWorldBookSummary[]
}
export const worldBookByteLimit = 1024 * 1024
export interface TavernWorldEntry {
  uid: number
  keys: string[]
  secondaryKeys: string[]
  title: string
  content: string
  enabled: boolean
  constant: boolean
  selective: boolean
  selectiveLogic: number
  order: number
  position: number
  depth: number
  role: number
  source?: Record<string, unknown> | null
}
export interface TavernWorldBookDraft {
  name: string
  description: string
  entries: TavernWorldEntry[]
  source?: Record<string, unknown> | null
}
export interface TavernWorldBook {
  id: string
  version: number
  draft: TavernWorldBookDraft
  updatedAtUtc: string
}
export interface TavernWorldBookSummary {
  id: string
  version: number
  name: string
  entries: number
  updatedAtUtc: string
}
export interface TavernWorldBookPage {
  items: TavernWorldBookSummary[]
  nextOffset: number | null
}
const endpoint = '/tavern/worldbooks'
export const tavernWorldBooks = {
  binding(scope: WorldBookScope, target: string, signal: AbortSignal) {
    return apiRequest<TavernWorldBookBinding>(endpoint + '/bindings/' + scope + '/' + target, {
      signal,
    })
  },
  bind(
    previous: TavernWorldBookBinding,
    bookIds: string[],
    primaryBookId: string | null,
    signal: AbortSignal,
  ) {
    return apiRequest<TavernWorldBookBinding>(
      endpoint + '/bindings/' + previous.scope + '/' + previous.targetId,
      {
        method: 'PUT',
        signal,
        body: JSON.stringify({
          expectedVersion: previous.version,
          targetVersion: previous.targetVersion,
          bookIds,
          primaryBookId,
        }),
      },
    )
  },
  list(search: string, offset: number, signal: AbortSignal) {
    return apiRequest<TavernWorldBookPage>(
      endpoint + '?' + new URLSearchParams({ search, offset: String(offset), take: '30' }),
      { signal },
    )
  },
  read(id: string, signal: AbortSignal) {
    return apiRequest<TavernWorldBook>(endpoint + '/' + id, { signal })
  },
  save(id: string, version: number, draft: TavernWorldBookDraft, signal: AbortSignal) {
    return apiRequest<TavernWorldBook>(endpoint + '/' + id, {
      method: 'PUT',
      signal,
      timeoutMs: 30_000,
      body: JSON.stringify({ expectedVersion: version, draft }),
    })
  },
  import(id: string, version: number, name: string, file: File, signal: AbortSignal) {
    return apiRequest<TavernWorldBook>(
      endpoint +
        '/' +
        id +
        '/import?' +
        new URLSearchParams({ expectedVersion: String(version), name }),
      {
        method: 'PUT',
        signal,
        timeoutMs: 30_000,
        headers: { 'Content-Type': 'application/json' },
        body: file,
      },
    )
  },
  export(id: string, version: number, signal: AbortSignal) {
    return apiRequest<Blob>(
      endpoint + '/' + id + '/export?' + new URLSearchParams({ expectedVersion: String(version) }),
      { signal, timeoutMs: 30_000 },
      (response) => response.blob(),
    )
  },
  remove(id: string, version: number, signal: AbortSignal) {
    return apiRequest<void>(
      endpoint + '/' + id + '?' + new URLSearchParams({ expectedVersion: String(version) }),
      { method: 'DELETE', signal },
    )
  },
}
