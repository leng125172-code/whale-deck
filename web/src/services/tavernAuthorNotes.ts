import { apiRequest } from '@/services/apiClient'

export interface TavernAuthorNoteDraft {
  content: string
  interval: number
  position: number
  depth: number
  role: number
}
export interface TavernAuthorNoteSettings {
  version: number
  draft: TavernAuthorNoteDraft
  allowWorldScan: boolean
}
export interface TavernChatAuthorNote {
  conversationId: string
  conversationVersion: number
  draft: TavernAuthorNoteDraft
}
export interface TavernAuthorNoteInspection {
  settingsVersion: number
  userMessages: number
  messagesUntilInsertion: number | null
  counterDisabled: boolean
  position: number
  depth: number
  role: number
  allowWorldScan: boolean
  interval: number
}

const defaultsPath = 'tavern/author-note-defaults'
const chatPath = (id: string) => 'ai/conversations/' + encodeURIComponent(id) + '/author-note'
export const tavernAuthorNotes = {
  readDefaults(signal: AbortSignal) {
    return apiRequest<TavernAuthorNoteSettings>(defaultsPath, { signal, timeoutMs: 30_000 })
  },
  saveDefaults(current: TavernAuthorNoteSettings, signal: AbortSignal) {
    return apiRequest<TavernAuthorNoteSettings>(defaultsPath, {
      method: 'PUT',
      body: JSON.stringify({
        expectedVersion: current.version,
        draft: current.draft,
        allowWorldScan: current.allowWorldScan,
      }),
      signal,
      timeoutMs: 30_000,
    })
  },
  readChat(id: string, version: number, signal: AbortSignal) {
    return apiRequest<TavernChatAuthorNote>(
      chatPath(id) + '?' + new URLSearchParams({ expectedVersion: String(version) }),
      { signal, timeoutMs: 30_000 },
    )
  },
  saveChat(current: TavernChatAuthorNote, signal: AbortSignal) {
    return apiRequest<TavernChatAuthorNote>(chatPath(current.conversationId), {
      method: 'PUT',
      body: JSON.stringify({ expectedVersion: current.conversationVersion, draft: current.draft }),
      signal,
      timeoutMs: 30_000,
    })
  },
}
