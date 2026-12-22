import type { Job } from './contracts'
import { apiRequest } from './apiClient'

export function requestJobCancellation(id: string) {
  // JobsController returns HTTP 202 with no JSON body. Read the final state from the job.
  return apiRequest<void>(`jobs/${id}/cancel`, { method: 'POST', body: '{}' }, (response) => {
    if (response.status !== 202) throw new Error('Unexpected cancellation response')
    return Promise.resolve()
  })
}

export const terminalStates: ReadonlySet<string> = new Set([
  'Succeeded',
  'Failed',
  'Canceled',
  'RolledBack',
])
const active = new Set(['Queued', 'Waiting', 'Running', 'CancelRequested'])

export function acknowledgeCancellation(job: Job) {
  if (
    active.has(job.state) &&
    ['applications.rehearse-restore', 'containers.image-build'].includes(job.jobType)
  )
    job.state = 'CancelRequested'
}

// An older in-flight read may finish after the cancellation or the final event.
export function mergeJobRead(previous: Job | undefined, next: Job) {
  if (
    previous?.id === next.id &&
    previous.jobType === next.jobType &&
    active.has(next.state) &&
    (previous.state === 'CancelRequested' || terminalStates.has(previous.state))
  )
    return previous
  return next
}
