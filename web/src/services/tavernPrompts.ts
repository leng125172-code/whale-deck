import { apiRequest } from '@/services/apiClient'

export const promptModes = [
  ['normal', '普通生成'],
  ['continue', '继续'],
  ['impersonate', '代写'],
  ['swipe', '候选回复'],
  ['regenerate', '重新生成'],
  ['quiet', '静默生成'],
] as const

export interface TavernPromptModule {
  id: string
  name: string
  content: string
  role: 'system' | 'user' | 'assistant'
  depth: number
  enabled: boolean
  triggers: string[]
}
export interface TavernPromptDraft {
  preferCharacterMain?: boolean
  preferCharacterPostHistory?: boolean
  main: string
  auxiliary: string
  postHistory: string
  modules: TavernPromptModule[]
}
export interface TavernPromptSettings {
  version: number
  draft: TavernPromptDraft
}
const path = 'tavern/prompts'
export const tavernPrompts = {
  read(signal: AbortSignal) {
    return apiRequest<TavernPromptSettings>(path, { signal, timeoutMs: 30_000 })
  },
  save(current: TavernPromptSettings, signal: AbortSignal) {
    return apiRequest<TavernPromptSettings>(path, {
      method: 'PUT',
      body: JSON.stringify({ expectedVersion: current.version, draft: current.draft }),
      signal,
      timeoutMs: 30_000,
    })
  },
}
