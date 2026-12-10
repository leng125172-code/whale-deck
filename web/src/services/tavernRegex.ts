import { apiRequest } from '@/services/apiClient'
import type { TavernConversation } from '@/services/tavernConversations'
import type { TavernPersonaSelection } from '@/services/tavernPersonas'
import { browserTavernTime, type TavernMacroTime } from '@/services/tavernTime'

export const globalRegexTarget = '00000000-0000-0000-0000-000000000000'
export interface TavernRegexScript {
  id: string
  scriptName: string
  findRegex: string
  replaceString: string
  trimStrings: string[]
  placement: number[]
  disabled: boolean
  markdownOnly: boolean
  promptOnly: boolean
  runOnEdit: boolean
  substituteRegex: number
  minDepth: number | null
  maxDepth: number | null
  source?: Record<string, unknown> | null
}
export interface TavernRegexSettings {
  targetId: string
  version: number
  enabled: boolean
  scripts: TavernRegexScript[]
}
export interface TavernRegexInspection {
  macroTime?: TavernMacroTime | null
  globalVersion: number
  characterVersion: number
  conversationVersion: number
  result: {
    text: string
    decisions: { scope: string; id: string; status: string; matches: number }[]
  }
  persisted: boolean
}
export interface RegexTestContext {
  placement: number
  isMarkdown: boolean
  isPrompt: boolean
  isEdit: boolean
  depth: number | null
}
const path = '/tavern/regex'
export const tavernRegex = {
  read(target: string, signal: AbortSignal) {
    return apiRequest<TavernRegexSettings>(`${path}/${target}`, { signal, timeoutMs: 30_000 })
  },
  save(settings: TavernRegexSettings, signal: AbortSignal) {
    return apiRequest<TavernRegexSettings>(`${path}/${settings.targetId}`, {
      method: 'PUT',
      signal,
      timeoutMs: 30_000,
      body: JSON.stringify({
        expectedVersion: settings.version,
        enabled: settings.enabled,
        scripts: settings.scripts,
      }),
    })
  },
  move(
    source: TavernRegexSettings,
    target: TavernRegexSettings,
    scriptId: string,
    signal: AbortSignal,
  ) {
    return apiRequest<{ source: TavernRegexSettings; target: TavernRegexSettings }>(
      `${path}/${source.targetId}/move`,
      {
        method: 'POST',
        signal,
        timeoutMs: 30_000,
        body: JSON.stringify({
          targetId: target.targetId,
          expectedVersion: source.version,
          targetExpectedVersion: target.version,
          scriptId,
        }),
      },
    )
  },
  importFile(settings: TavernRegexSettings, file: File, signal: AbortSignal) {
    return apiRequest<TavernRegexSettings>(
      `${path}/${settings.targetId}/import?expectedVersion=${settings.version}`,
      {
        method: 'PUT',
        body: file,
        signal,
        timeoutMs: 30_000,
      },
    )
  },
  exportFile(settings: TavernRegexSettings, signal: AbortSignal) {
    return apiRequest<Blob>(
      `${path}/${settings.targetId}/export?expectedVersion=${settings.version}`,
      { signal, timeoutMs: 30_000 },
      (response) => response.blob(),
    )
  },
  inspect(
    chat: TavernConversation,
    global: TavernRegexSettings,
    character: TavernRegexSettings,
    text: string,
    context: RegexTestContext,
    persona: TavernPersonaSelection | null,
    signal: AbortSignal,
  ) {
    return apiRequest<TavernRegexInspection>(`${path}/test`, {
      method: 'POST',
      signal,
      timeoutMs: 30_000,
      body: JSON.stringify({
        conversationId: chat.id,
        conversationVersion: chat.version,
        globalVersion: global.version,
        characterVersion: character.version,
        text,
        context,
        persona,
        time: browserTavernTime(),
      }),
    })
  },
}
