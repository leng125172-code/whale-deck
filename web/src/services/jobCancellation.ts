import { apiRequest } from './apiClient'

export function requestJobCancellation(id: string) {
  // JobsController returns HTTP 202 with no JSON body. Read the final state from the job.
  return apiRequest<void>(`jobs/${id}/cancel`, { method: 'POST', body: '{}' }, (response) => {
    if (response.status !== 202) throw new Error('Unexpected cancellation response')
    return Promise.resolve()
  })
}
