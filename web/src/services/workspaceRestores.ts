import { apiRequest } from './apiClient'
import { validDirectoryId } from './containerDirectories'

export const phases = {
  Submit: '等待提交',
  Run: '正在试恢复',
  Interrupted: '试恢复中断',
  Recover: '正在继续恢复',
  Cancel: '正在取消',
  Succeeded: '试恢复成功，副本仍占用配额',
  Cleanup: '正在清理副本',
  Release: '正在释放配额',
  Released: '已释放配额',
}
export type Action = 'begin' | 'recover' | 'cancel' | 'cleanup' | 'authorize'
export interface Restore {
  taskId: string
  archiveId: string
  phase: keyof typeof phases
  requestSha256: string | null
  authorizationRequired: boolean
  finishedAtUtc: string | null
  version: number
  errorCode: string | null
}

export function validRestore(value: Restore, archiveId: string) {
  return (
    value.archiveId === archiveId &&
    validDirectoryId(value.taskId) &&
    value.taskId !== archiveId &&
    typeof value.phase === 'string' &&
    Object.keys(phases).includes(value.phase) &&
    Number.isSafeInteger(value.version) &&
    value.version >= 0 &&
    typeof value.authorizationRequired === 'boolean' &&
    (value.phase === 'Submit'
      ? value.requestSha256 === null
      : typeof value.requestSha256 === 'string' && /^[a-f0-9]{64}$/.test(value.requestSha256)) &&
    (value.phase === 'Released'
      ? !value.authorizationRequired &&
        typeof value.finishedAtUtc === 'string' &&
        Number.isFinite(Date.parse(value.finishedAtUtc))
      : value.finishedAtUtc === null)
  )
}

export function restoreClient(workspaceId: string, archiveId: string) {
  const url =
    'development/workspaces/' +
    encodeURIComponent(workspaceId) +
    '/archives/' +
    encodeURIComponent(archiveId) +
    '/restores'
  return {
    latest: (signal: AbortSignal) => apiRequest<Restore | null | undefined>(url, { signal }),
    begin: (expectedEpoch: number, receiptSha256: string, key: string, signal: AbortSignal) =>
      apiRequest<Restore>(url, {
        method: 'POST',
        signal,
        headers: { 'Idempotency-Key': key },
        body: JSON.stringify({ expectedEpoch, receiptSha256, confirmed: true }),
      }),
    change: (task: Restore, action: Exclude<Action, 'begin'>, signal: AbortSignal) =>
      apiRequest<Restore>(url + '/' + encodeURIComponent(task.taskId) + '/control', {
        method: 'POST',
        signal,
        body: JSON.stringify({
          action,
          expectedVersion: task.version,
          requestSha256: task.requestSha256,
          confirmed: true,
        }),
      }),
  }
}
