import { apiRequest as baseRequest } from '@/services/apiClient'
import type { TavernPersonaSelection } from '@/services/tavernPersonas'
import type { TavernAuthorNoteInspection } from '@/services/tavernAuthorNotes'
import { browserTavernTime, type TavernMacroTime } from '@/services/tavernTime'

function apiRequest<T>(
  path: string,
  options: RequestInit & { timeoutMs?: number } = {},
  read?: (response: Response) => Promise<T>,
) {
  return baseRequest<T>(path, { ...options, timeoutMs: options.timeoutMs ?? 30_000 }, read)
}

export const tavernChatPath = '/ai/chat'
export const tavernMessageLimit = 16000

export type TavernBranchKind = 'branch' | 'checkpoint'
export type TavernChatImportFormat = 'jsonl' | 'ooba' | 'agnai' | 'risu' | 'kobold' | 'cai'
export interface TavernChatImportOptions {
  sourceFormat: TavernChatImportFormat
  historyIndex?: number
}

export interface TavernConversation {
  id: string
  characterId: string
  characterName: string
  personaId?: string | null
  title: string
  version: number
  createdAtUtc: string
  updatedAtUtc: string
  origin?: { parentId: string; messageId: string; kind: TavernBranchKind }
}

export interface TavernChatMessage {
  id: string
  position: number
  speaker: 'user' | 'character'
  text: string
  excluded: boolean
  createdAtUtc: string
  updatedAtUtc: string
  swipes?: { count: number; selected: number }
  identity?: { id: string | null; name: string; settingsVersion: number }
}

export interface TavernConversationDetail {
  conversation: TavernConversation
  messages: TavernChatMessage[]
  before: number | null
  parentAvailable?: boolean
}

export interface TavernContextInspection {
  authorNote?: TavernAuthorNoteInspection | null
  macroTime?: TavernMacroTime | null
  macroProfile?: string | null
  unresolvedMacroItems?: number
  worldBooks?: {
    id: string
    version: number
    name: string
    entries: number
    scopes: string[]
    characterPrimary: boolean
  }[]
  worldBookScopes?: {
    scope: string
    targetId: string | null
    version: number
    bookIds: string[]
    primaryBookId: string | null
  }[]
  worldBooksApplied?: boolean
  promptVersion?: number
  generationMode?: string
  personaSettingsVersion?: number
  personaId?: string | null
  conversationId: string
  conversationVersion: number
  characterId: string
  characterVersion: number
  tokenizer: string
  maximumTextTokens: number
  textTokens: number
  fitsTextBudget: boolean
  excludedMessages: number
  snapshotHash: string
  items: {
    kind: string
    role: string
    content: string
    textTokens: number
    messageId: string | null
    name?: string | null
  }[]
}

const endpoint = 'ai/conversations'

function write(path: string, method: 'PUT' | 'POST', value: object, signal: AbortSignal) {
  return apiRequest<TavernConversation>(path, { method, body: JSON.stringify(value), signal })
}

export const tavernConversations = {
  context(
    chat: TavernConversation,
    tokenizer: string,
    maximumTextTokens: number,
    signal: AbortSignal,
    generationMode = 'normal',
    persona?: TavernPersonaSelection | null,
  ) {
    return apiRequest<TavernContextInspection>(
      endpoint +
        '/' +
        chat.id +
        '/context?' +
        new URLSearchParams({
          expectedVersion: String(chat.version),
          tokenizer,
          maximumTextTokens: String(maximumTextTokens),
          generationMode,
          ...browserTavernTime(),
          ...(persona
            ? {
                personaSettingsVersion: String(persona.settingsVersion),
                ...(persona.id ? { personaId: persona.id } : {}),
              }
            : {}),
        }),
      { signal },
    )
  },
  exportJsonl(chat: TavernConversation, signal: AbortSignal) {
    return apiRequest<Blob>(
      endpoint +
        '/' +
        chat.id +
        '/archive.jsonl?' +
        new URLSearchParams({ expectedVersion: String(chat.version) }),
      { signal, timeoutMs: 120_000 },
      (response) => response.blob(),
    )
  },
  importJsonl(
    id: string,
    characterId: string,
    file: File,
    signal: AbortSignal,
    options: TavernChatImportOptions = { sourceFormat: 'jsonl' },
  ) {
    const query = new URLSearchParams({ characterId, sourceFormat: options.sourceFormat })
    if (options.historyIndex !== undefined) query.set('historyIndex', String(options.historyIndex))
    return apiRequest<TavernConversation>(endpoint + '/' + id + '/archive.jsonl?' + query, {
      method: 'PUT',
      body: file,
      headers: {
        'Content-Type':
          options.sourceFormat === 'jsonl' ? 'application/x-ndjson' : 'application/json',
      },
      signal,
      timeoutMs: 120_000,
    })
  },
  exportText(chat: TavernConversation, signal: AbortSignal) {
    return apiRequest<Blob>(
      endpoint +
        '/' +
        chat.id +
        '/transcript.txt?' +
        new URLSearchParams({ expectedVersion: String(chat.version) }),
      { signal },
      (response) => response.blob(),
    )
  },
  list(characterId: string | null, offset: number, signal: AbortSignal) {
    const query = new URLSearchParams({ offset: String(offset) })
    if (characterId) query.set('characterId', characterId)
    return apiRequest<{ items: TavernConversation[]; nextOffset: number | null }>(
      endpoint + '?' + query,
      { signal },
    )
  },
  read(id: string, signal: AbortSignal, previous?: { before: number; version: number }) {
    const query = previous
      ? '?' +
        new URLSearchParams({ before: String(previous.before), version: String(previous.version) })
      : ''
    return apiRequest<TavernConversationDetail>(endpoint + '/' + id + query, { signal })
  },
  create(id: string, characterId: string, title: string, signal: AbortSignal) {
    return write(endpoint + '/' + id, 'PUT', { characterId, title }, signal)
  },
  branch(
    parent: string,
    id: string,
    request: {
      expectedVersion: number
      messageId: string
      title: string
      kind: TavernBranchKind
    },
    signal: AbortSignal,
  ) {
    return write(endpoint + '/' + parent + '/branches/' + id, 'PUT', request, signal)
  },
  rename(chat: TavernConversation, title: string, signal: AbortSignal) {
    return write(
      endpoint + '/' + chat.id + '/title',
      'PUT',
      { expectedVersion: chat.version, title },
      signal,
    )
  },
  delete(chat: TavernConversation, signal: AbortSignal) {
    return apiRequest<void>(
      endpoint +
        '/' +
        chat.id +
        '?' +
        new URLSearchParams({
          expectedVersion: String(chat.version),
        }),
      { method: 'DELETE', signal },
    )
  },
  append(
    chat: TavernConversation,
    id: string,
    text: string,
    signal: AbortSignal,
    persona?: TavernPersonaSelection | null,
  ) {
    return write(
      endpoint + '/' + chat.id + '/messages',
      'POST',
      { expectedVersion: chat.version, id, text, persona },
      signal,
    )
  },
  syncPersona(chat: TavernConversation, persona: TavernPersonaSelection, signal: AbortSignal) {
    return write(
      endpoint + '/' + chat.id + '/persona-sync',
      'PUT',
      { expectedVersion: chat.version, persona },
      signal,
    )
  },
  edit(chat: TavernConversation, id: string, text: string, excluded: boolean, signal: AbortSignal) {
    return write(
      endpoint + '/' + chat.id + '/messages/' + id,
      'PUT',
      {
        expectedVersion: chat.version,
        text,
        excluded,
      },
      signal,
    )
  },
  selectSwipe(chat: TavernConversation, message: string, index: number, signal: AbortSignal) {
    return write(
      endpoint + '/' + chat.id + '/messages/' + message + '/swipe',
      'PUT',
      { expectedVersion: chat.version, index },
      signal,
    )
  },
  copy(chat: TavernConversation, message: string, id: string, signal: AbortSignal) {
    return write(
      endpoint + '/' + chat.id + '/messages/' + message + '/copies',
      'POST',
      {
        expectedVersion: chat.version,
        id,
      },
      signal,
    )
  },
  move(chat: TavernConversation, id: string, direction: 'up' | 'down', signal: AbortSignal) {
    return write(
      endpoint + '/' + chat.id + '/messages/' + id + '/move',
      'POST',
      {
        expectedVersion: chat.version,
        direction,
      },
      signal,
    )
  },
  remove(chat: TavernConversation, ids: string[], signal: AbortSignal) {
    return write(
      endpoint + '/' + chat.id + '/messages/remove',
      'POST',
      { expectedVersion: chat.version, ids },
      signal,
    )
  },
}
