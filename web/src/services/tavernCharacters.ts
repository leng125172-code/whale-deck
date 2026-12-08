import { apiRequest } from '@/services/apiClient'

export interface TavernCharacterDraft {
  name: string
  description: string
  personality: string
  scenario: string
  greeting: string
  alternateGreetings: string[]
  exampleDialogue: string
}

interface TavernCharacterSummary {
  id: string
  name: string
  version: number
  updatedAtUtc: string
}

export interface TavernCharacter {
  id: string
  version: number
  draft: TavernCharacterDraft
  updatedAtUtc: string
}

export interface TavernCharacterPage {
  items: TavernCharacterSummary[]
  nextOffset: number | null
}

const endpoint = 'tavern/characters'
export const tavernCharacterPath = '/ai/characters'

export const tavernCharacters = {
  access: (signal: AbortSignal) =>
    apiRequest<{ allowed: boolean; canTransfer?: boolean }>(endpoint + '/access', { signal }),
  list: (search: string, offset: number, signal: AbortSignal) =>
    apiRequest<TavernCharacterPage>(
      endpoint + '?' + new URLSearchParams({ search, offset: String(offset) }),
      { signal },
    ),
  get: (id: string, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(endpoint + '/' + id, { signal }),
  save: (id: string, expectedVersion: number, draft: TavernCharacterDraft, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(endpoint + '/' + id, {
      method: 'PUT',
      body: JSON.stringify({ expectedVersion, draft }),
      signal,
    }),
  copy: (source: string, id: string, sourceVersion: number, name: string, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(endpoint + '/' + source + '/copies', {
      method: 'POST',
      body: JSON.stringify({ id, sourceVersion, name }),
      signal,
    }),
  remove: (id: string, expectedVersion: number, signal: AbortSignal) =>
    apiRequest<void>(endpoint + '/' + id + '?expectedVersion=' + expectedVersion, {
      method: 'DELETE',
      signal,
    }),
  import: (id: string, expectedVersion: number, file: File, png: boolean, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(
      endpoint + '/' + id + (png ? '/card.png' : '/card') + '?expectedVersion=' + expectedVersion,
      {
        method: 'PUT',
        headers: { 'Content-Type': png ? 'image/png' : 'application/json' },
        body: file,
        signal,
      },
    ),
  importLink: (id: string, expectedVersion: number, url: string, signal: AbortSignal) =>
    apiRequest<TavernCharacter>(
      endpoint + '/' + id + '/card-link?expectedVersion=' + expectedVersion,
      {
        method: 'PUT',
        body: JSON.stringify({ url }),
        signal,
        timeoutMs: 55_000,
      },
    ),
  export: (id: string, format: 'json' | 'png', signal: AbortSignal) =>
    apiRequest<Blob>(
      endpoint + '/' + id + (format === 'png' ? '/card.png' : '/card'),
      { signal },
      (response) => response.blob(),
    ),
}
