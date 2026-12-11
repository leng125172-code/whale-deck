import { apiRequest } from '@/services/apiClient'

export const instructTextFields = [
  ['inputSequence', '输入序列'],
  ['inputSuffix', '输入后缀'],
  ['outputSequence', '输出序列'],
  ['outputSuffix', '输出后缀'],
  ['systemSequence', '系统序列'],
  ['systemSuffix', '系统后缀'],
  ['firstInputSequence', '首条输入序列'],
  ['lastInputSequence', '末条输入序列'],
  ['firstOutputSequence', '首条输出序列'],
  ['lastOutputSequence', '末条输出序列'],
  ['lastSystemSequence', '末条系统序列'],
  ['storyStringPrefix', 'Story 前缀'],
  ['storyStringSuffix', 'Story 后缀'],
  ['stopSequence', '停止序列'],
  ['userAlignmentMessage', '用户消息补位文本'],
] as const
export const instructFlags = [
  ['enabled', '启用 Instruct'],
  ['wrap', '序列间补换行'],
  ['macro', '展开序列宏'],
  ['systemSameAsUser', '系统消息使用输入序列'],
  ['skipExamples', '不包装示例对话'],
  ['sequencesAsStopStrings', '序列用作停止字符串'],
] as const
type TextKey = (typeof instructTextFields)[number][0]
type FlagKey = (typeof instructFlags)[number][0]
export type TavernInstructSettings = Record<TextKey, string> &
  Record<FlagKey, boolean> & {
    namesBehavior: 'none' | 'force' | 'always'
  }
export interface TavernContextTemplate {
  storyString: string
  chatStart: string
  exampleSeparator: string
  useStopStrings: boolean
  namesAsStopStrings: boolean
  storyStringPosition: number
  storyStringRole: 'system' | 'user' | 'assistant'
  storyStringDepth: number
}
export interface TemplatePreset<T> {
  id: string
  name: string
  definition: T
  source?: string | null
}
export type TavernTemplateKind = 'context' | 'instruct' | 'sysprompt'
export interface TavernSystemPromptTemplate {
  content: string
  postHistory: string
}
export interface TavernTemplateDraft {
  context: TavernContextTemplate
  instruct: TavernInstructSettings
  systemPrompt: TavernSystemPromptTemplate
  systemPromptEnabled: boolean
  systemPromptPresets: TemplatePreset<TavernSystemPromptTemplate>[]
  systemPromptPresetId: string | null
  contextPresets: TemplatePreset<TavernContextTemplate>[]
  instructPresets: TemplatePreset<TavernInstructSettings>[]
  contextPresetId: string | null
  instructPresetId: string | null
}
export interface TavernTemplateSettings {
  version: number
  draft: TavernTemplateDraft
}
export interface TavernTemplateCatalog {
  revision: string
  entries: {
    id: string
    kind: TavernTemplateKind
    name: string
    path: string
    sha256: string
  }[]
}
export const tavernTemplates = {
  catalog(signal: AbortSignal) {
    return apiRequest<TavernTemplateCatalog>('tavern/templates/catalog', {
      signal,
      timeoutMs: 30_000,
    })
  },
  importBuiltin(id: string, version: number, replace: boolean, signal: AbortSignal) {
    return apiRequest<TavernTemplateSettings>(
      `tavern/templates/catalog/${id}/import?expectedVersion=${version}&replace=${replace}`,
      { method: 'POST', signal, timeoutMs: 30_000 },
    )
  },
  importPreset(
    kind: TavernTemplateKind,
    id: string,
    version: number,
    replace: boolean,
    file: File,
    signal: AbortSignal,
  ) {
    return apiRequest<TavernTemplateSettings>(
      `tavern/templates/presets/${kind}/${id}/import?expectedVersion=${version}&replace=${replace}`,
      {
        method: 'POST',
        body: file,
        signal,
        timeoutMs: 30_000,
      },
    )
  },
  exportPreset(kind: TavernTemplateKind, id: string, version: number, signal: AbortSignal) {
    return apiRequest<Blob>(
      `tavern/templates/presets/${kind}/${id}/export?expectedVersion=${version}`,
      { signal, timeoutMs: 30_000 },
      (response) => response.blob(),
    )
  },
  migrateSystemPrompt(
    sourceId: string,
    id: string,
    name: string,
    version: number,
    signal: AbortSignal,
  ) {
    return apiRequest<TavernTemplateSettings>(
      `tavern/templates/presets/instruct/${sourceId}/migrate-system-prompt`,
      {
        method: 'POST',
        body: JSON.stringify({ expectedVersion: version, id, name }),
        signal,
        timeoutMs: 30_000,
      },
    )
  },
  read(signal: AbortSignal) {
    return apiRequest<TavernTemplateSettings>('tavern/templates', { signal, timeoutMs: 30_000 })
  },
  save(current: TavernTemplateSettings, signal: AbortSignal) {
    return apiRequest<TavernTemplateSettings>('tavern/templates', {
      method: 'PUT',
      body: JSON.stringify({ expectedVersion: current.version, draft: current.draft }),
      signal,
      timeoutMs: 30_000,
    })
  },
}

// File imports replace only an editable draft. Server validation remains authoritative.
export function readTemplateFile(text: string): TavernTemplateDraft {
  const parsed = JSON.parse(text) as { format?: unknown; draft?: unknown }
  const object = (value: unknown): value is Record<string, unknown> =>
    value !== null && typeof value === 'object' && !Array.isArray(value)
  const context = (value: unknown) =>
    object(value) &&
    ['storyString', 'chatStart', 'exampleSeparator', 'storyStringRole'].every(
      (key) => typeof value[key] === 'string',
    ) &&
    ['useStopStrings', 'namesAsStopStrings'].every((key) => typeof value[key] === 'boolean') &&
    ['storyStringPosition', 'storyStringDepth'].every((key) => Number.isInteger(value[key]))
  const instruct = (value: unknown) =>
    object(value) &&
    instructTextFields.every(([key]) => typeof value[key] === 'string') &&
    instructFlags.every(([key]) => typeof value[key] === 'boolean') &&
    ['none', 'force', 'always'].includes(String(value.namesBehavior))
  const presets = (value: unknown, valid: (definition: unknown) => boolean) =>
    Array.isArray(value) &&
    value.length <= 64 &&
    value.every(
      (item) =>
        object(item) &&
        typeof item.id === 'string' &&
        typeof item.name === 'string' &&
        valid(item.definition),
    )
  const draft = parsed?.draft
  // Older WhaleDeck draft files have no Text Completion system-prompt fields.
  if (object(draft)) {
    if (!('systemPrompt' in draft)) draft.systemPrompt = { content: '', postHistory: '' }
    if (!('systemPromptEnabled' in draft)) draft.systemPromptEnabled = false
    if (!('systemPromptPresets' in draft)) draft.systemPromptPresets = []
    if (!('systemPromptPresetId' in draft)) draft.systemPromptPresetId = null
  }
  const systemPrompt = (value: unknown) =>
    object(value) && typeof value.content === 'string' && typeof value.postHistory === 'string'
  if (
    parsed?.format !== 'whaledeck.templates.v1' ||
    !object(draft) ||
    !context(draft.context) ||
    !instruct(draft.instruct) ||
    !systemPrompt(draft.systemPrompt) ||
    typeof draft.systemPromptEnabled !== 'boolean' ||
    !presets(draft.systemPromptPresets, systemPrompt) ||
    !presets(draft.contextPresets, context) ||
    !presets(draft.instructPresets, instruct) ||
    ![draft.contextPresetId, draft.instructPresetId, draft.systemPromptPresetId].every(
      (id) => id === null || typeof id === 'string',
    )
  )
    throw new Error('TEMPLATE_FILE_INVALID')
  return draft as unknown as TavernTemplateDraft
}
