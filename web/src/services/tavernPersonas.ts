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
export interface TavernPersonaSettings {
  version: number
  draft: { personas: TavernPersona[]; activeId: string | null; defaultId: string | null }
}
export interface TavernPersonaSelection {
  id: string | null
  settingsVersion: number
}
export const personaPositions = [
  ['prompt', '角色设定之后'],
  ['history', '聊天历史指定深度'],
  ['none', '不注入描述'],
  ['top-author-note', '作者注顶部（须存在作者注）'],
  ['bottom-author-note', '作者注底部（须存在作者注）'],
] as const
const endpoint = '/tavern/personas'
export const tavernPersonas = {
  read(signal: AbortSignal) {
    return apiRequest<TavernPersonaSettings>(endpoint, { signal, timeoutMs: 30_000 })
  },
  save(settings: TavernPersonaSettings, signal: AbortSignal) {
    return apiRequest<TavernPersonaSettings>(endpoint, {
      method: 'PUT',
      signal,
      timeoutMs: 30_000,
      body: JSON.stringify({ expectedVersion: settings.version, draft: settings.draft }),
    })
  },
}
