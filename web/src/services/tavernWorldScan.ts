import { apiRequest } from '@/services/apiClient'
import type { TavernConversation } from '@/services/tavernConversations'
import type { TavernPersonaSelection } from '@/services/tavernPersonas'
import { browserTavernTime, type TavernMacroTime } from '@/services/tavernTime'

export interface TavernWorldScanSettings {
  version: number
  draft: {
    depth: number
    includeNames: boolean
    caseSensitive: boolean
    wholeWords: boolean
    insertionStrategy?: 'character-first' | 'global-first' | 'evenly'
    recursive?: boolean
    maximumSteps?: number
    minimumActivations?: number
    minimumDepthMaximum?: number
    budgetPercent?: number
    budgetCap?: number
    useGroupScoring?: boolean
    notifyOnOverflow?: boolean
  }
}
export interface TavernWorldKeywordScanResult {
  macroTime?: TavernMacroTime | null
  settingsVersion: number
  settings: TavernWorldScanSettings['draft']
  entries: number
  matched: number
  unresolved: number
  workBytes: number
  items: {
    bookId: string
    bookVersion: number
    uid: number
    title: string
    status: string
    depth: number
    sourceScope?: string
  }[]
  nextOffset: number | null
  snapshotHash: string
  activationEvaluated: boolean
  promptApplied: boolean
  generationMode: string
}
const endpoint = '/tavern/worldbook-scan-settings'
export const tavernWorldScan = {
  read(signal: AbortSignal) {
    return apiRequest<TavernWorldScanSettings>(endpoint, { signal, timeoutMs: 30_000 })
  },
  save(settings: TavernWorldScanSettings, signal: AbortSignal) {
    return apiRequest<TavernWorldScanSettings>(endpoint, {
      method: 'PUT',
      signal,
      timeoutMs: 30_000,
      body: JSON.stringify({ expectedVersion: settings.version, draft: settings.draft }),
    })
  },
  inspect(
    chat: TavernConversation,
    persona: TavernPersonaSelection | null,
    offset: number,
    snapshot: string | null,
    signal: AbortSignal,
    generationMode = 'normal',
  ) {
    const query = new URLSearchParams({
      expectedVersion: String(chat.version),
      offset: String(offset),
      take: '30',
      generationMode,
      ...browserTavernTime(),
    })
    if (snapshot) query.set('snapshot', snapshot)
    if (persona) {
      query.set('personaSettingsVersion', String(persona.settingsVersion))
      if (persona.id) query.set('personaId', persona.id)
    }
    return apiRequest<TavernWorldKeywordScanResult>(
      '/ai/conversations/' + chat.id + '/worldbook-scan?' + query,
      { signal, timeoutMs: 30_000 },
    )
  },
}
