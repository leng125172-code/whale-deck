import { apiRequest } from './apiClient'

export interface WorkspaceArchive {
  archiveId: string
  workspaceId: string
  state: string
  phase: string
  code: string | null
  awaitingConfirmation: boolean
  authorizationRequired: boolean
  cancelRequested: boolean
  planJson: string | null
  captureJson: string | null
  verifyJson: string | null
  completedAtUtc: string | null
  retainsSource: boolean
  reservesBudget: boolean
}
const scope = (id: string) => 'development/workspaces/' + encodeURIComponent(id) + '/archives'
const post = (signal: AbortSignal, body?: object, key?: string): RequestInit => ({
  method: 'POST',
  signal,
  body: body ? JSON.stringify(body) : undefined,
  headers: key ? { 'Idempotency-Key': key } : undefined,
})
export const workspaceArchives = {
  history: (id: string, before: string | null, signal: AbortSignal) =>
    apiRequest<{ items: WorkspaceArchive[]; nextBefore: string | null }>(
      scope(id) + '/history' + (before ? '?before=' + encodeURIComponent(before) : ''),
      { signal },
    ),
  current: (id: string, signal: AbortSignal) =>
    apiRequest<WorkspaceArchive | null>(scope(id), { signal }),
  get: (id: string, archiveId: string, signal: AbortSignal) =>
    apiRequest<WorkspaceArchive>(scope(id) + '/' + encodeURIComponent(archiveId), { signal }),
  observeRestore: (
    id: string,
    archiveId: string,
    taskId: string,
    requestSha256: string,
    signal: AbortSignal,
  ) =>
    apiRequest<{ archiveId: string; taskId: string; status: string }>(
      scope(id) + '/' + encodeURIComponent(archiveId) + '/restores/observe',
      post(signal, { taskId, requestSha256 }),
    ),
  begin: (id: string, expectedEpoch: number, key: string, signal: AbortSignal) =>
    apiRequest<WorkspaceArchive>(scope(id), post(signal, { expectedEpoch }, key)),
  confirm: (id: string, archiveId: string, planSha256: string, signal: AbortSignal) =>
    apiRequest<WorkspaceArchive>(
      scope(id) + '/' + encodeURIComponent(archiveId) + '/confirm',
      post(signal, { planSha256 }),
    ),
  cancel: (id: string, archiveId: string, signal: AbortSignal) =>
    apiRequest<WorkspaceArchive>(
      scope(id) + '/' + encodeURIComponent(archiveId) + '/cancel',
      post(signal),
    ),
  authorize: (id: string, archiveId: string, signal: AbortSignal) =>
    apiRequest<WorkspaceArchive>(
      scope(id) + '/' + encodeURIComponent(archiveId) + '/authorize',
      post(signal),
    ),
}

export function verifiedReceipt(value: WorkspaceArchive | null) {
  if (value?.state !== 'Succeeded' || !value.captureJson || !value.verifyJson) return null
  try {
    const capture = JSON.parse(value.captureJson) as Record<string, unknown>
    const verify = JSON.parse(value.verifyJson) as Record<string, unknown>
    return ['receiptSha256', 'archiveSha256', 'archiveIndexSha256'].every(
      (name) =>
        typeof capture[name] === 'string' &&
        /^[a-f0-9]{64}$/.test(capture[name]) &&
        capture[name] === verify[name],
    ) &&
      capture.operationId === value.archiveId &&
      verify.operationId === value.archiveId &&
      Number.isSafeInteger(capture.archiveBytes) &&
      (capture.archiveBytes as number) > 0 &&
      capture.archiveBytes === verify.archiveBytes
      ? {
          receiptSha256: String(verify.receiptSha256),
          archiveSha256: String(verify.archiveSha256),
          archiveIndexSha256: String(verify.archiveIndexSha256),
          archiveBytes: Number(verify.archiveBytes),
        }
      : null
  } catch {
    return null
  }
}
