import { apiRequest as baseRequest } from '@/services/apiClient'

function apiRequest<T>(
  path: string,
  options: RequestInit & { timeoutMs?: number } = {},
  read?: (response: Response) => Promise<T>,
) {
  return baseRequest<T>(path, { ...options, timeoutMs: options.timeoutMs ?? 30_000 }, read)
}

export interface TavernCardMetadata {
  creator?: string | null
  characterVersion?: string | null
  creatorNotes?: string | null
  systemPrompt?: string | null
  postHistoryInstructions?: string | null
  embeddedTags?: string[] | null
}

export interface TavernCharacterDraft {
  name: string
  description: string
  personality: string
  scenario: string
  greeting: string
  alternateGreetings: string[]
  exampleDialogue: string
  metadata?: TavernCardMetadata | null
}

export interface TavernCharacterSummary {
  id: string
  name: string
  version: number
  updatedAtUtc: string
  organization?: TavernCharacterOrganization
  tokenCount?: number
  chatStatistics?: TavernCharacterChatStatistics
}

export interface TavernCharacterChatStatistics {
  conversations: number
  lastActivityAtUtc: string | null
}

export type TavernTokenizer = 'cl100k_base' | 'o200k_base'

export interface TavernCharacterTokenStatistics {
  encoding: TavernTokenizer
  permanent: number
  opening: number
  alternateGreetings: number
  exampleDialogue: number
  total: number
}

export interface TavernCharacterOrganization {
  favorite: boolean
  tags: string[]
}

export interface TavernCharacterReference {
  id: string
  expectedVersion: number
}

export type TavernBatchTagOperation =
  'edit' | 'clear-all' | 'clear-shared' | 'adopt-all' | 'adopt-existing'

export interface TavernBatchOrganization {
  favorite: boolean | null
  addTags: string[]
  removeTags: string[]
  tagOperation: TavernBatchTagOperation
}

export interface TavernCharacterFilters {
  favoritesOnly: boolean
  sort: string
  includeTags: string[]
  excludeTags: string[]
  folder?: string
  tokenizer?: TavernTokenizer
}

export interface TavernLibraryTagStyle {
  name: string
  background: string | null
  textColor: string | null
  folder: 'none' | 'open' | 'closed'
}

export interface TavernLibraryLayout {
  version: number
  foldersEnabled: boolean
  tags: TavernLibraryTagStyle[]
}

export interface TavernCharacter {
  id: string
  version: number
  draft: TavernCharacterDraft
  updatedAtUtc: string
  organization?: TavernCharacterOrganization
}

export interface TavernCharacterPage {
  items: TavernCharacterSummary[]
  nextOffset: number | null
}

export interface TavernCardImportPreview {
  previewId: string
  name: string
  expiresAtUtc: string
  replacesExisting: boolean
  tags: { name: string; exists: boolean }[]
}

const endpoint = 'tavern/characters'
export const tavernCharacterPath = '/ai/characters'
export const tavernAvatarLimitMiB = 8
export const tavernCreatorNotesLimit = 32000
export const tavernLibraryBackupLimit = 7 * 1024 * 1024
const avatarPath = '/avatar.png'
export type TavernCardFormat = 'json' | 'png' | 'charx'

const formats = {
  json: { path: '/card', contentType: 'application/json', limitMiB: 2 },
  png: { path: '/card.png', contentType: 'image/png', limitMiB: 12 },
  charx: { path: '/card.charx', contentType: 'application/zip', limitMiB: 24 },
} as const

export function tavernCardFileFormat(file: File): TavernCardFormat {
  if (/\.charx$/i.test(file.name)) return 'charx'
  if (/\.a?png$/i.test(file.name) || ['image/png', 'image/apng'].includes(file.type)) return 'png'
  return 'json'
}

export const tavernCharacters = {
  access: (signal: AbortSignal) =>
    apiRequest<{ allowed: boolean; canTransfer?: boolean }>(endpoint + '/access', { signal }),
  list: (search: string, offset: number, filters: TavernCharacterFilters, signal: AbortSignal) => {
    if (filters.includeTags.length || filters.excludeTags.length) {
      return apiRequest<TavernCharacterPage>(endpoint + '/search', {
        method: 'POST',
        body: JSON.stringify({ search, offset, ...filters }),
        signal,
      })
    }
    const query = new URLSearchParams({ search, offset: String(offset), sort: filters.sort })
    if (filters.favoritesOnly) query.set('favoritesOnly', 'true')
    if (filters.folder) query.set('folder', filters.folder)
    if (filters.tokenizer) query.set('tokenizer', filters.tokenizer)
    return apiRequest<TavernCharacterPage>(endpoint + '?' + query, { signal })
  },
  tags: (search: string, signal: AbortSignal) =>
    apiRequest<string[]>(endpoint + '/tags?' + new URLSearchParams({ search }), { signal }),
  get: (id: string, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(endpoint + '/' + id, { signal }),
  tokenStatistics: (id: string, tokenizer: TavernTokenizer, signal: AbortSignal) =>
    apiRequest<TavernCharacterTokenStatistics>(
      endpoint + '/' + id + '/token-statistics?' + new URLSearchParams({ tokenizer }),
      { signal },
    ),
  chatStatistics: (id: string, signal: AbortSignal) =>
    apiRequest<TavernCharacterChatStatistics>(endpoint + '/' + id + '/chat-statistics', { signal }),
  organize: (
    id: string,
    expectedVersion: number,
    organization: TavernCharacterOrganization,
    signal: AbortSignal,
  ) =>
    apiRequest<TavernCharacter>(endpoint + '/' + id + '/organization', {
      method: 'PUT',
      body: JSON.stringify({ expectedVersion, ...organization }),
      signal,
    }),
  organizeBatch: (
    characters: TavernCharacterReference[],
    change: TavernBatchOrganization,
    signal: AbortSignal,
  ) =>
    apiRequest<TavernCharacterSummary[]>(endpoint + '/organization', {
      method: 'POST',
      body: JSON.stringify({ characters, ...change }),
      signal,
    }),
  changeTag: (
    tag: string,
    replacement: string | null,
    openCharacter: TavernCharacterReference | null,
    signal: AbortSignal,
  ) =>
    apiRequest<{
      affected: number
      updatedCharacter: TavernCharacterSummary | null
      layout: TavernLibraryLayout
    }>(endpoint + '/tags/change', {
      method: 'POST',
      body: JSON.stringify({ tag, replacement, openCharacter }),
      signal,
    }),
  layout: (signal: AbortSignal) =>
    apiRequest<TavernLibraryLayout>(endpoint + '/library/layout', { signal }),
  saveLayout: (layout: TavernLibraryLayout, signal: AbortSignal) =>
    apiRequest<TavernLibraryLayout>(endpoint + '/library/layout', {
      method: 'PUT',
      body: JSON.stringify(layout),
      signal,
    }),
  backupLibrary: (signal: AbortSignal) =>
    apiRequest<Blob>(endpoint + '/library/backup', { signal }, (response) => response.blob()),
  restoreLibrary: (
    expectedVersion: number,
    backup: unknown,
    openCharacter: TavernCharacterReference | null,
    signal: AbortSignal,
  ) =>
    apiRequest<{
      updated: number
      skipped: number
      layout: TavernLibraryLayout
      updatedCharacter: TavernCharacterSummary | null
    }>(endpoint + '/library/restore', {
      method: 'POST',
      body: JSON.stringify({ expectedVersion, backup, openCharacter }),
      signal,
    }),
  avatar: (id: string, still: boolean, signal: AbortSignal) =>
    apiRequest<Blob | undefined>(
      endpoint + '/' + id + avatarPath + '?still=' + still,
      { signal },
      (response) => response.blob(),
    ),
  updateAvatar: (id: string, expectedVersion: number, file: Blob | null, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(
      endpoint + '/' + id + avatarPath + '?expectedVersion=' + expectedVersion,
      file
        ? { method: 'PUT', headers: { 'Content-Type': file.type }, body: file, signal }
        : { method: 'DELETE', signal },
    ),
  save: (id: string, expectedVersion: number, draft: TavernCharacterDraft, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(endpoint + '/' + id, {
      method: 'PUT',
      body: JSON.stringify({ expectedVersion, draft }),
      signal,
    }),
  copy: (source: string, id: string, sourceVersion: number, name: string, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(endpoint + '/' + source + '/copies', {
      method: 'POST',
      body: JSON.stringify({ id, sourceVersion, name }),
      signal,
    }),
  remove: (id: string, expectedVersion: number, signal: AbortSignal) =>
    apiRequest<void>(endpoint + '/' + id + '?expectedVersion=' + expectedVersion, {
      method: 'DELETE',
      signal,
    }),
  limitMiB: (format: TavernCardFormat) => formats[format].limitMiB,
  import: (
    id: string,
    expectedVersion: number,
    file: File,
    format: TavernCardFormat,
    preview: boolean,
    signal: AbortSignal,
  ) =>
    apiRequest<TavernCharacter | TavernCardImportPreview>(
      endpoint +
        '/' +
        id +
        formats[format].path +
        '?expectedVersion=' +
        expectedVersion +
        (preview ? '&preview=true' : ''),
      {
        method: 'PUT',
        headers: { 'Content-Type': formats[format].contentType },
        body: file,
        signal,
        timeoutMs: format === 'charx' ? 45_000 : undefined,
      },
    ),
  importLink: (
    id: string,
    expectedVersion: number,
    url: string,
    preview: boolean,
    signal: AbortSignal,
  ) =>
    apiRequest<TavernCharacter | TavernCardImportPreview>(
      endpoint +
        '/' +
        id +
        '/card-link?expectedVersion=' +
        expectedVersion +
        (preview ? '&preview=true' : ''),
      {
        method: 'PUT',
        body: JSON.stringify({ url }),
        signal,
        timeoutMs: 55_000,
      },
    ),
  confirmImport: (id: string, previewId: string, tags: string[], signal: AbortSignal) =>
    apiRequest<TavernCharacter>(endpoint + '/' + id + '/card-preview/' + previewId, {
      method: 'PUT',
      body: JSON.stringify({ tags }),
      signal,
    }),
  discardImport: (id: string, previewId: string, signal: AbortSignal) =>
    apiRequest<void>(endpoint + '/' + id + '/card-preview/' + previewId, {
      method: 'DELETE',
      signal,
    }),
  export: (id: string, format: TavernCardFormat, signal: AbortSignal, expectedVersion?: number) =>
    apiRequest<Blob>(
      endpoint +
        '/' +
        id +
        formats[format].path +
        (expectedVersion === undefined ? '' : '?expectedVersion=' + expectedVersion),
      { signal, timeoutMs: format === 'charx' ? 45_000 : undefined },
      (response) => response.blob(),
    ),
}
