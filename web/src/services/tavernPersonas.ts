import type { TavernConversation } from '@/services/tavernConversations'
import { apiRequest } from '@/services/apiClient'

export interface TavernPersona {
  id: string
  name: string
  title: string
  description: string
  position: 'none' | 'prompt' | 'history' | 'top-author-note' | 'bottom-author-note'
  depth: number
  role: 'system' | 'user' | 'assistant'
}
export interface TavernPersonaWorldBookBinding {
  personaId: string
  version: number
  bookId: string | null
}
export interface TavernPersonaSettings {
  version: number
  draft: {
    personas: TavernPersona[]
    activeId: string | null
    defaultId: string | null
    characterConnections?: { characterId: string; personaId: string }[] | null
    allowMultipleCharacterConnections?: boolean | null
    autoLock?: boolean | null
  }
  characterNames?: { id: string; name: string }[] | null
  worldBookBindings?: TavernPersonaWorldBookBinding[] | null
  avatarIds?: string[] | null
}
export interface TavernPersonaEntry {
  settings: TavernPersonaSettings
  conversation: TavernConversation
  selectedId: string | null
  reason: string
  choices: string[]
}
export interface TavernPersonaSelection {
  id: string | null
  settingsVersion: number
}
export interface TavernPersonaConversionPreview {
  source: { id: string; version: number; name: string; description: string; hasAvatar: boolean }
  settingsVersion: number
  hasMacros: boolean
  existing: { id: string; name: string }[]
}
export const personaPositions = [
  ['prompt', '角色设定之后'],
  ['history', '聊天历史指定深度'],
  ['none', '不注入描述'],
  ['top-author-note', '作者注顶部（须存在作者注）'],
  ['bottom-author-note', '作者注底部（须存在作者注）'],
] as const
const endpoint = '/tavern/personas'
export const personaAvatarLimit = 8 * 1024 * 1024
export const personaBackupLimit = 256 * 1024 + 16 * 1024
export const tavernPersonas = {
  conversion(id: string, signal: AbortSignal) {
    return apiRequest<TavernPersonaConversionPreview>(
      endpoint + '/characters/' + id + '/conversion',
      { signal, timeoutMs: 30_000 },
    )
  },
  convert(
    preview: TavernPersonaConversionPreview,
    personaId: string,
    replaceExisting: boolean,
    swapMacros: boolean | null,
    signal: AbortSignal,
  ) {
    return apiRequest<TavernPersonaSettings>(
      endpoint + '/characters/' + preview.source.id + '/conversion',
      {
        method: 'POST',
        signal,
        timeoutMs: 30_000,
        body: JSON.stringify({
          expectedVersion: preview.settingsVersion,
          characterVersion: preview.source.version,
          personaId,
          replaceExisting,
          swapMacros,
        }),
      },
    )
  },
  backup(signal: AbortSignal) {
    return apiRequest<Blob>(endpoint + '/backup', { signal, timeoutMs: 30_000 }, (response) =>
      response.blob(),
    )
  },
  restore(
    version: number,
    backup: unknown,
    expectedWorldBookBindings: TavernPersonaWorldBookBinding[],
    signal: AbortSignal,
  ) {
    return apiRequest<{
      settings: TavernPersonaSettings
      skippedCharacterConnections: number
      skippedWorldBookConnections: number
    }>(endpoint + '/restore', {
      method: 'POST',
      signal,
      timeoutMs: 30_000,
      body: JSON.stringify({ expectedVersion: version, backup, expectedWorldBookBindings }),
    })
  },
  read(signal: AbortSignal) {
    return apiRequest<TavernPersonaSettings>(endpoint, { signal, timeoutMs: 30_000 })
  },
  save(
    settings: TavernPersonaSettings,
    signal: AbortSignal,
    conversation?: TavernConversation | null,
  ) {
    return apiRequest<TavernPersonaSettings>(endpoint, {
      method: 'PUT',
      signal,
      timeoutMs: 30_000,
      body: JSON.stringify({
        expectedVersion: settings.version,
        draft: settings.draft,
        ...(conversation
          ? { conversationId: conversation.id, conversationVersion: conversation.version }
          : {}),
      }),
    })
  },
  enter(id: string, version: number, choice: string | null, signal: AbortSignal) {
    return apiRequest<TavernPersonaEntry>(endpoint + '/conversations/' + id + '/enter', {
      method: 'POST',
      signal,
      timeoutMs: 30_000,
      body: JSON.stringify({ expectedVersion: version, choice }),
    })
  },
  bind(
    conversation: TavernConversation,
    version: number,
    personaId: string | null,
    signal: AbortSignal,
  ) {
    return apiRequest<TavernPersonaEntry>(
      endpoint + '/conversations/' + conversation.id + '/binding',
      {
        method: 'PUT',
        signal,
        timeoutMs: 30_000,
        body: JSON.stringify({
          expectedVersion: version,
          conversationVersion: conversation.version,
          personaId,
        }),
      },
    )
  },
  updateAvatar(id: string, version: number, image: Blob | null, signal: AbortSignal) {
    return apiRequest<TavernPersonaSettings>(
      endpoint +
        '/' +
        id +
        '/avatar.png?' +
        new URLSearchParams({ expectedVersion: String(version) }),
      {
        method: image ? 'PUT' : 'DELETE',
        signal,
        timeoutMs: 30_000,
        ...(image ? { body: image, headers: { 'Content-Type': image.type || 'image/png' } } : {}),
      },
    )
  },
}
