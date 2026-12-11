import { apiRequest } from '@/services/apiClient'

export const aiProvidersPath = '/settings/ai/providers'
export interface AiProvider {
  id: string
  name: string
  enabled: boolean
  order: number
}
export interface AiConnection {
  id: string
  providerId: string
  name: string
  kind: string
  protocol: string
  baseUrl: string | null
  authentication: string
  enabled: boolean
  timeoutSeconds: number
  concurrency: number
}
export interface AiModel {
  id: string
  connectionId: string
  name: string
  wireModelId: string
  enabled: boolean
  declaredCapabilities: string[]
}
export interface AiPurpose {
  purpose: string
  modelId: string
  contextTokens: number
  outputTokens: number
}
export interface AiRegistry {
  version: number
  providers: { definition: AiProvider; version: number }[]
  connections: { definition: AiConnection; version: number; credentialState: string }[]
  models: { definition: AiModel; version: number; source: string; verificationState: string }[]
  purposes: { definition: AiPurpose; version: number }[]
}
export interface AiRegistryDraft {
  providers: AiProvider[]
  connections: AiConnection[]
  models: AiModel[]
  purposes: AiPurpose[]
}
export const aiPurposes = [
  'chat',
  'whisper',
  'sleepTalk',
  'summary',
  'translation',
  'vision',
  'embedding',
  'image',
  'tts',
  'stt',
  'motion',
] as const
export const aiCapabilities = [
  'chat',
  'text',
  'responses',
  'streaming',
  'cancel',
  'structured-output',
  'tools',
  'vision',
  'embedding',
  'tts',
  'stt',
  'image',
  'tokenizer',
  'sampling',
  'reasoning',
] as const
export function registryDraft(value: AiRegistry): AiRegistryDraft {
  return JSON.parse(
    JSON.stringify({
      providers: value.providers.map((item) => item.definition),
      connections: value.connections.map((item) => item.definition),
      models: value.models.map((item) => item.definition),
      purposes: value.purposes.map((item) => item.definition),
    }),
  ) as AiRegistryDraft
}
export function registryRemovals(base: AiRegistry, draft: AiRegistryDraft) {
  const retained = new Set(
    [...draft.providers, ...draft.connections, ...draft.models].map((item) => item.id),
  )
  return {
    confirmedRemovedIds: [...base.providers, ...base.connections, ...base.models]
      .map((item) => item.definition.id)
      .filter((id) => !retained.has(id)),
    confirmedRemovedPurposes: base.purposes
      .map((item) => item.definition.purpose)
      .filter((purpose) => !draft.purposes.some((item) => item.purpose === purpose)),
  }
}
export const aiProviders = {
  read(signal: AbortSignal) {
    return apiRequest<AiRegistry>('ai/providers', { signal })
  },
  save(base: AiRegistry, draft: AiRegistryDraft, signal: AbortSignal) {
    return apiRequest<AiRegistry>('ai/providers', {
      method: 'PUT',
      body: JSON.stringify({
        expectedVersion: base.version,
        ...draft,
        ...registryRemovals(base, draft),
      }),
      signal,
    })
  },
  credential(
    version: number,
    id: string,
    credential: { token: string | null; headers: { name: string; value: string }[] } | null,
    signal: AbortSignal,
  ) {
    return apiRequest<AiRegistry>(`ai/providers/connections/${id}/credential`, {
      method: 'PUT',
      body: JSON.stringify({ expectedVersion: version, clear: credential === null, credential }),
      signal,
    })
  },
}
