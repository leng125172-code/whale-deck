import { afterEach, expect, it, vi } from 'vitest'
import { websites } from '@/services/websites'

afterEach(() => {
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

it('allows traffic reads to finish the agent budget but still honors cancellation and timeout', async () => {
  vi.useFakeTimers()
  vi.stubGlobal(
    'fetch',
    (_url: string, init: RequestInit) =>
      new Promise<Response>((_, reject) => {
        init.signal!.addEventListener('abort', () => reject(new Error('aborted')), { once: true })
      }),
  )
  const read = (signal: AbortSignal) =>
    websites.traffic(
      'test',
      24,
      404,
      { minDurationMs: 0, minBodyBytes: 0, order: 'slowest' },
      signal,
    )
  const controller = new AbortController()
  const request = read(controller.signal)
  controller.abort()
  await expect(request).rejects.toThrow('aborted')
  expect(vi.getTimerCount()).toBe(0)

  const finished = vi.fn<() => void>()
  const delayed = read(new AbortController().signal).finally(finished)
  await vi.advanceTimersByTimeAsync(24_999)
  expect(finished).not.toHaveBeenCalled()
  vi.advanceTimersByTime(1)
  await expect(delayed).rejects.toThrow('aborted')
  expect(finished).toHaveBeenCalledOnce()
})
