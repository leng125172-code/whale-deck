import { expect, it } from 'vitest'
import { registryDraft, registryRemovals, type AiRegistry } from '@/services/aiProviders'

const fixture = (): AiRegistry => ({
  version: 3,
  providers: [
    { definition: { id: 'provider', name: 'Private', enabled: true, order: 0 }, version: 1 },
  ],
  connections: [
    {
      definition: {
        id: 'connection',
        providerId: 'provider',
        name: 'Connection',
        kind: 'http',
        protocol: 'chat-completions',
        baseUrl: 'https://example.invalid/v1',
        authentication: 'bearer',
        enabled: true,
        timeoutSeconds: 30,
        concurrency: 2,
      },
      version: 2,
      credentialState: 'configured',
    },
  ],
  models: [
    {
      definition: {
        id: 'model',
        connectionId: 'connection',
        name: 'Display',
        wireModelId: 'wire-id',
        enabled: true,
        declaredCapabilities: ['chat'],
      },
      version: 1,
      source: 'manual',
      verificationState: 'unknown',
    },
  ],
  purposes: [
    {
      definition: { purpose: 'chat', modelId: 'model', contextTokens: 8192, outputTokens: 1024 },
      version: 1,
    },
  ],
})
it('keeps the accepted registry and nested capability claims intact while editing metadata drafts', () => {
  const base = fixture(),
    draft = registryDraft(base)
  draft.models[0]!.declaredCapabilities.push('tools')
  draft.providers[0]!.name = 'Changed'
  expect(base.models[0]!.definition.declaredCapabilities).toEqual(['chat'])
  expect(base.providers[0]!.definition.name).toBe('Private')
  expect(draft).not.toHaveProperty('credentialState')
  expect(draft.models[0]).not.toHaveProperty('verificationState')
})
it('requires explicit identities for every removed object and purpose without treating a rename as a deletion', () => {
  const base = fixture(),
    draft = registryDraft(base)
  draft.models[0]!.name = 'Renamed'
  expect(registryRemovals(base, draft)).toEqual({
    confirmedRemovedIds: [],
    confirmedRemovedPurposes: [],
  })
  draft.providers = []
  draft.connections = []
  draft.models = []
  draft.purposes = []
  expect(registryRemovals(base, draft)).toEqual({
    confirmedRemovedIds: ['provider', 'connection', 'model'],
    confirmedRemovedPurposes: ['chat'],
  })
})
