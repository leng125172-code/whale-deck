import { apiRequest } from '@/services/apiClient'

export interface EmbeddedWorldBookPreview {
  characterId: string
  characterVersion: number
  bindingVersion: number
  primaryBookId: string | null
  hasEmbeddedBook: boolean
  name: string
  entries: number
}
export interface ExtractCharacterWorldBook {
  characterVersion: number
  bindingVersion: number
  bookId: string
  name: string
}
export interface ExtractedWorldBook {
  bookId: string
  bookVersion: number
  characterVersion: number
  bindingVersion: number
  name: string
  entries: number
}
const path = (id: string) => '/tavern/characters/' + id + '/embedded-worldbook'
export const tavernCharacterWorldBooks = {
  preview(id: string, signal: AbortSignal) {
    return apiRequest<EmbeddedWorldBookPreview>(path(id), { signal })
  },
  extract(id: string, command: ExtractCharacterWorldBook, signal: AbortSignal) {
    return apiRequest<ExtractedWorldBook>(path(id), {
      method: 'POST',
      signal,
      body: JSON.stringify(command),
    })
  },
}
