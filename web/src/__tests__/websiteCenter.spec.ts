import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, ref } from 'vue'
import { flushPromises, mount } from '@vue/test-utils'
import { ApiError } from '@/services/apiClient'
import { createWebsiteCenter } from '@/services/websiteCenter'
import {
  websites,
  type WebsiteDraft,
  type WebsitePublication,
  type WebsiteStatus,
} from '@/services/websites'

const identity = vi.hoisted(() => ({ user: null as unknown, authenticated: null as unknown }))
vi.mock('@/services/authSession', () => ({ authSession: identity }))
vi.mock('@/services/websites', async (original) => ({
  ...(await original<typeof import('@/services/websites')>()),
  websites: Object.fromEntries(
    [
      'runtime',
      'list',
      'get',
      'save',
      'saveReceipt',
      'deleteDraft',
      'prepare',
      'confirm',
      'resolve',
      'publication',
      'cancel',
    ].map((key) => [key, vi.fn<(...args: unknown[]) => Promise<unknown>>()]),
  ),
}))
const user = ref<{ subject: string; isAdministrator: boolean } | null>(null)
const authenticated = ref(false)
identity.user = user
identity.authenticated = authenticated
const siteId = '11111111-1111-4111-8111-111111111111'
const planId = '22222222-2222-4222-8222-222222222222'
const listener = { address: '127.0.0.1', port: 8080 }
const draft: WebsiteDraft = {
  siteId,
  displayName: '测试网站',
  contentRootId: 'site-content',
  routing: { id: siteId, listeners: [listener], hostnames: ['例子.测试'], isDefault: false },
  version: 3,
  catalogRevision: 8,
  state: 'Draft',
  createdAtUtc: '2026-12-13T00:00:00Z',
  updatedAtUtc: '2026-12-13T00:00:00Z',
}
const operation: WebsitePublication = {
  id: planId,
  siteId,
  action: 'Publish',
  state: 'Queued',
  version: 1,
  expectedPublishedVersion: 2,
  expectedHostVersion: 4,
  resultCode: null,
  replayed: false,
}
const status: WebsiteStatus = {
  draft,
  publishedDraft: { ...draft, version: 1 },
  publishedVersion: 2,
  hostVersion: 4,
  hostBusy: false,
  activePublication: null,
  latestPublication: null,
}
const preview = {
  id: planId,
  siteId,
  action: 'Publish' as const,
  draftVersion: 3,
  publishedVersion: 2,
  hostVersion: 4,
  state: 'Ready',
  expiresAtUtc: '2099-01-01T00:00:00Z',
  confirmation: 'secret-approval-in-memory',
  notice: '明确确认后发布',
}
let center: ReturnType<typeof createWebsiteCenter>
const wrappers: ReturnType<typeof mount>[] = []
function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((yes) => {
    resolve = yes
  })
  return { promise, resolve }
}
async function start() {
  const wrapper = mount(
    defineComponent({
      setup() {
        center = createWebsiteCenter()
        return () => null
      },
    }),
  )
  wrappers.push(wrapper)
  await flushPromises()
  return wrapper
}
async function prepare() {
  await center.open(siteId)
  await center.prepare('Publish')
}
beforeEach(() => {
  vi.useFakeTimers()
  vi.clearAllMocks()
  vi.mocked(websites.runtime).mockResolvedValue({ enabled: true, allocation: [listener] })
  vi.mocked(websites.list).mockResolvedValue({ items: [draft], nextAfter: null })
  vi.mocked(websites.get).mockResolvedValue(structuredClone(status))
  vi.mocked(websites.prepare).mockResolvedValue({ ...preview })
  vi.mocked(websites.confirm).mockResolvedValue({ ...operation })
  vi.mocked(websites.resolve).mockResolvedValue({
    state: 'Registered',
    publication: { ...operation },
  })
  vi.mocked(websites.publication).mockResolvedValue({ ...operation, state: 'Applied', version: 2 })
  vi.mocked(websites.cancel).mockResolvedValue({ ...operation, state: 'Cancelled', version: 2 })
  vi.mocked(websites.save).mockResolvedValue({ draft, revisionId: planId, replayed: false })
  vi.mocked(websites.deleteDraft).mockResolvedValue({ draft: { ...draft, state: 'DeletedDraft' } })
  user.value = { subject: 'owner', isAdministrator: true }
  authenticated.value = true
})
afterEach(() => {
  wrappers.splice(0).forEach((wrapper) => wrapper.unmount())
  vi.useRealTimers()
})

describe('website confirmation and identity lifecycle', () => {
  it('only retries a temporarily unavailable runtime once, never the draft or list', async () => {
    await start()
    vi.mocked(websites.runtime).mockRejectedValueOnce(new ApiError('offline', 503, {}))
    const reload = center.load()
    await flushPromises()
    expect(center.runtime.value).toBeNull()
    expect(center.canWrite.value).toBe(false)
    await vi.advanceTimersByTimeAsync(999)
    expect(websites.runtime).toHaveBeenCalledTimes(2)
    await vi.advanceTimersByTimeAsync(1)
    await reload
    expect(websites.runtime).toHaveBeenCalledTimes(3)
    expect(websites.list).toHaveBeenCalledTimes(2)
    expect(websites.save).not.toHaveBeenCalled()
    expect(center.canWrite.value).toBe(true)
    expect(center.runtimeError.value).toBe('')
  })
  it('keeps writes disabled after two failures and allows a manual refresh', async () => {
    vi.mocked(websites.runtime).mockRejectedValue(
      new ApiError('offline', 503, { traceId: 'runtime:02' }),
    )
    await start()
    await vi.advanceTimersByTimeAsync(5000)
    expect(websites.runtime).toHaveBeenCalledTimes(2)
    expect(center.canWrite.value).toBe(false)
    expect(center.runtimeError.value).toContain('刷新列表')
    expect(center.runtimeTraceId.value).toBe('runtime:02')
    await center.open(siteId)
    expect(center.runtimeTraceId.value).toBe('runtime:02')
    expect(center.items.value).toHaveLength(1)
    vi.mocked(websites.runtime).mockResolvedValue({ enabled: true, allocation: [listener] })
    await center.load()
    expect(center.canWrite.value).toBe(true)
    expect(center.runtimeTraceId.value).toBe('')
  })
  it.each([401, 403, 429, 500, 503])(
    'does not retry denied, unrelated, or deferred responses (%i)',
    async (code) => {
      vi.mocked(websites.runtime).mockRejectedValue(
        new ApiError('offline', code, {}, code === 503 ? 60 : null),
      )
      await start()
      await vi.advanceTimersByTimeAsync(5000)
      expect(websites.runtime).toHaveBeenCalledTimes(1)
      expect(center.canWrite.value).toBe(false)
    },
  )
  it('does not retry after the administrator logs out during the delay', async () => {
    vi.mocked(websites.runtime).mockRejectedValueOnce(new ApiError('offline', 503, {}))
    await start()
    authenticated.value = false
    await flushPromises()
    await vi.advanceTimersByTimeAsync(1000)
    expect(websites.runtime).toHaveBeenCalledTimes(1)
    expect(center.items.value).toHaveLength(0)
    expect(center.canWrite.value).toBe(false)
  })

  it('a late detail read cannot replace a newly selected site', async () => {
    const late = deferred<WebsiteStatus>()
    vi.mocked(websites.get)
      .mockReturnValueOnce(late.promise)
      .mockResolvedValueOnce({
        ...structuredClone(status),
        draft: { ...draft, siteId: planId, displayName: '第二个网站' },
      })
    await start()
    const first = center.open(siteId)
    await center.open(planId)
    late.resolve(structuredClone(status))
    await first
    expect(center.selected.value?.draft.displayName).toBe('第二个网站')
  })
  it('unpublish shows the published routing while approving the current three versions', async () => {
    await start()
    await center.open(siteId)
    center.selected.value!.publishedDraft!.routing = {
      ...draft.routing,
      hostnames: ['old.example.test'],
    }
    await center.prepare('Unpublish')
    expect(center.approvalDraft.value?.routing.hostnames).toEqual(['old.example.test'])
    expect(websites.prepare).toHaveBeenCalledWith(siteId, expect.any(String), {
      action: 'Unpublish',
      draftVersion: 3,
      publishedVersion: 2,
      hostVersion: 4,
    })
  })
  it('a failed task read stops automatic polling and preserves the original task for manual query', async () => {
    vi.mocked(websites.publication).mockRejectedValue(new Error('read unavailable'))
    await start()
    await prepare()
    center.checked.value = true
    await center.confirm()
    await vi.advanceTimersByTimeAsync(3000)
    await flushPromises()
    await vi.advanceTimersByTimeAsync(15000)
    expect(websites.publication).toHaveBeenCalledTimes(1)
    expect(center.publication.value?.id).toBe(planId)
    await center.refreshPublication()
    expect(websites.publication).toHaveBeenCalledTimes(2)
    expect(websites.confirm).toHaveBeenCalledTimes(1)
  })
  it.each([null, { subject: 'reader', isAdministrator: false }])(
    'does not query or mutate for %j',
    async (value) => {
      user.value = value
      await start()
      await center.load()
      await center.open(siteId)
      await center.prepare('Publish')
      await center.confirm()
      expect(websites.runtime).not.toHaveBeenCalled()
      expect(websites.get).not.toHaveBeenCalled()
      expect(websites.confirm).not.toHaveBeenCalled()
    },
  )
  it('keeps durable metadata readable when the Agent is unavailable', async () => {
    vi.mocked(websites.runtime).mockRejectedValue(new Error('offline'))
    await start()
    await center.open(siteId)
    expect(center.items.value).toHaveLength(1)
    expect(center.selected.value?.publishedDraft?.version).toBe(1)
    expect(center.runtimeError.value).toContain('仍可查询')
    expect(center.canWrite.value).toBe(false)
  })
  it('disables new writes when the shared feature flag is off', async () => {
    vi.mocked(websites.runtime).mockResolvedValue({ enabled: false, allocation: [] })
    await start()
    await center.open(siteId)
    await center.prepare('Publish')
    expect(center.selected.value?.draft.version).toBe(3)
    expect(websites.prepare).not.toHaveBeenCalled()
  })
  it('continues owned cursor pages and deduplicates overlap', async () => {
    vi.mocked(websites.list)
      .mockResolvedValueOnce({ items: [draft], nextAfter: siteId })
      .mockResolvedValueOnce({ items: [draft, { ...draft, siteId: planId }], nextAfter: null })
    await start()
    await center.load(true)
    expect(websites.list).toHaveBeenLastCalledWith(siteId)
    expect(center.items.value.map((item) => item.siteId)).toEqual([siteId, planId])
    expect(center.nextAfter.value).toBeNull()
  })
  it('freezes all three versions and requires the explicit checkbox', async () => {
    await start()
    await prepare()
    expect(websites.prepare).toHaveBeenCalledWith(siteId, expect.any(String), {
      action: 'Publish',
      draftVersion: 3,
      publishedVersion: 2,
      hostVersion: 4,
    })
    await center.confirm()
    expect(websites.confirm).not.toHaveBeenCalled()
    center.checked.value = true
    await Promise.all([center.confirm(), center.confirm()])
    expect(websites.confirm).toHaveBeenCalledTimes(1)
    expect(center.registration.value).toBe('Registered')
    expect(center.publication.value?.state).toBe('Queued')
    expect(localStorage.getItem('secret-approval-in-memory')).toBeNull()
    expect(
      [...Object.values(localStorage), ...Object.values(sessionStorage)].join(''),
    ).not.toContain(preview.confirmation)
  })
  it('refuses a plan that expires immediately before the click', async () => {
    vi.mocked(websites.prepare).mockResolvedValue({
      ...preview,
      expiresAtUtc: new Date(Date.now() + 500).toISOString(),
    })
    await start()
    await prepare()
    center.checked.value = true
    vi.setSystemTime(Date.now() + 600)
    await center.confirm()
    expect(websites.confirm).not.toHaveBeenCalled()
    expect(center.expired.value).toBe(true)
  })
  it('recovers only the same preview key and frozen request after a lost preview response', async () => {
    vi.mocked(websites.prepare)
      .mockRejectedValueOnce(new Error('timeout'))
      .mockResolvedValueOnce({ ...preview })
    await start()
    await prepare()
    expect(center.previewUncertain.value).toBe(true)
    const first = vi.mocked(websites.prepare).mock.calls[0]!
    center.selected.value!.draft.version = 100
    await center.prepare('Unpublish')
    await center.recoverPreview()
    expect(websites.prepare).toHaveBeenCalledTimes(2)
    expect(vi.mocked(websites.prepare).mock.calls[1]).toEqual(first)
    expect(center.approvalDraft.value?.version).toBe(3)
    expect(websites.confirm).not.toHaveBeenCalled()
  })
  it('never resubmits a timed out confirmation, including a Ready registration result', async () => {
    vi.mocked(websites.confirm).mockRejectedValue(new Error('lost response'))
    vi.mocked(websites.resolve)
      .mockResolvedValueOnce({ state: 'Ready', publication: null })
      .mockResolvedValueOnce({ state: 'Registered', publication: { ...operation } })
    await start()
    await prepare()
    center.checked.value = true
    await center.confirm()
    expect(center.registration.value).toBe('Uncertain')
    center.dismissPreview()
    expect(center.approval.value?.confirmation).toBe(preview.confirmation)
    await center.resolve()
    center.checked.value = true
    await center.confirm()
    expect(center.registration.value).toBe('Ready')
    expect(websites.confirm).toHaveBeenCalledTimes(1)
    await center.resolve()
    expect(websites.resolve).toHaveBeenLastCalledWith(
      expect.objectContaining({ id: planId, confirmation: preview.confirmation }),
    )
    expect(center.publication.value?.id).toBe(planId)
  })
  it('allows closing an exact plan only after durable expiry resolves the uncertainty', async () => {
    vi.mocked(websites.confirm).mockRejectedValue(new Error('timeout'))
    vi.mocked(websites.resolve).mockResolvedValue({ state: 'Expired', publication: null })
    await start()
    await prepare()
    center.checked.value = true
    await center.confirm()
    await center.resolve()
    expect(center.registration.value).toBe('Expired')
    center.dismissPreview()
    expect(center.approval.value).toBeNull()
    expect(center.canWrite.value).toBe(true)
  })
  it.each(['logout', 'other-owner', 'role-loss'])(
    'clears approval and fences a late response after %s',
    async (change) => {
      const late = deferred<WebsitePublication>()
      vi.mocked(websites.confirm).mockReturnValue(late.promise)
      await start()
      await prepare()
      center.checked.value = true
      const sending = center.confirm()
      if (change === 'logout') authenticated.value = false
      else
        user.value = {
          subject: change === 'other-owner' ? 'another' : 'owner',
          isAdministrator: change !== 'role-loss',
        }
      late.resolve({ ...operation })
      await sending
      await flushPromises()
      expect(center.approval.value).toBeNull()
      expect(center.publication.value).toBeNull()
      expect(center.checked.value).toBe(false)
    },
  )
  it('authoritative 403 clears all sensitive state even before auth/me refresh', async () => {
    vi.mocked(websites.confirm).mockRejectedValue(new ApiError('撤权', 403, { code: 'FORBIDDEN' }))
    await start()
    await prepare()
    center.checked.value = true
    await center.confirm()
    expect(center.approval.value).toBeNull()
    expect(center.items.value).toEqual([])
    expect(center.administrator.value).toBe(false)
    await center.load()
    expect(websites.list).toHaveBeenCalledTimes(1)
  })
  it('component disposal discards tokens and never accepts a late response', async () => {
    const late = deferred<WebsitePublication>()
    vi.mocked(websites.confirm).mockReturnValue(late.promise)
    const wrapper = await start()
    await prepare()
    center.checked.value = true
    const sending = center.confirm()
    wrapper.unmount()
    late.resolve({ ...operation })
    await sending
    expect(center.approval.value).toBeNull()
    expect(center.publication.value).toBeNull()
  })
  it('only offers versioned dedicated cancellation before execution', async () => {
    await start()
    await prepare()
    center.checked.value = true
    await center.confirm()
    await center.cancelQueued()
    expect(websites.cancel).toHaveBeenCalledWith(
      expect.objectContaining({ id: planId, version: 1, state: 'Queued' }),
    )
    await center.cancelQueued()
    expect(websites.cancel).toHaveBeenCalledTimes(1)
  })
  it('queries the original task until terminal and stops at Unknown without reapplying', async () => {
    vi.mocked(websites.publication).mockResolvedValue({
      ...operation,
      state: 'Unknown',
      version: 2,
    })
    await start()
    await prepare()
    center.checked.value = true
    await center.confirm()
    await vi.advanceTimersByTimeAsync(3000)
    await flushPromises()
    expect(center.publication.value?.state).toBe('Unknown')
    await vi.advanceTimersByTimeAsync(15000)
    expect(websites.publication).toHaveBeenCalledTimes(1)
    expect(websites.confirm).toHaveBeenCalledTimes(1)
    expect(websites.get).toHaveBeenCalledTimes(2)
  })
  it('does not allow a stale in-flight task read to overwrite a cancellation', async () => {
    const late = deferred<WebsitePublication>()
    vi.mocked(websites.publication).mockReturnValue(late.promise)
    await start()
    await prepare()
    center.checked.value = true
    await center.confirm()
    const reading = center.refreshPublication()
    await center.cancelQueued()
    late.resolve({ ...operation })
    await reading
    expect(center.publication.value?.state).toBe('Cancelled')
    expect(center.publication.value?.version).toBe(2)
  })
  it('does not automatically repeat a failed draft write', async () => {
    vi.mocked(websites.save).mockRejectedValue(new Error('timeout'))
    await start()
    const change = {
      displayName: draft.displayName,
      listeners: [listener],
      hostnames: ['example.test'],
      isDefault: false,
      expectedVersion: 0,
    }
    expect(await center.save(siteId, change)).toBe(false)
    await vi.advanceTimersByTimeAsync(30000)
    expect(websites.save).toHaveBeenCalledTimes(1)
    expect(center.saveNeedsQuery.value).toBe(true)
    expect(await center.retrySave()).toBe(false)
    const key = vi.mocked(websites.save).mock.calls[0]![1]
    vi.mocked(websites.saveReceipt).mockResolvedValueOnce({
      siteId,
      revisionId: planId,
      version: 1,
    })
    expect(await center.querySave()).toBe(true)
    expect(websites.saveReceipt).toHaveBeenCalledWith(siteId, key)
    expect(center.saveNeedsQuery.value).toBe(false)
    expect(websites.save).toHaveBeenCalledTimes(1)
    expect(websites.get).not.toHaveBeenCalled()
  })
  const change = {
    displayName: '新名称',
    listeners: [listener],
    hostnames: ['site.example'],
    isDefault: false,
    expectedVersion: 2,
  }
  it('only retries a missing receipt on request, using the frozen body and the original key', async () => {
    await start()
    vi.mocked(websites.save).mockRejectedValueOnce(new Error('lost'))
    const mutable = structuredClone(change)
    await center.save(siteId, mutable)
    mutable.displayName = 'changed'
    vi.mocked(websites.saveReceipt).mockRejectedValueOnce(new ApiError('gateway', 404, {}))
    expect(await center.querySave()).toBe(false)
    expect(await center.retrySave()).toBe(false)
    vi.mocked(websites.saveReceipt).mockRejectedValueOnce(
      new ApiError('missing', 404, { code: 'RESOURCE_NOT_FOUND' }),
    )
    expect(await center.querySave()).toBe(false)
    expect(center.saveNotFound.value).toBe(true)
    expect(await center.save(siteId, mutable)).toBe(false)
    expect(websites.save).toHaveBeenCalledTimes(1)
    expect(await center.retrySave()).toBe(true)
    expect(vi.mocked(websites.save).mock.calls[1]).toEqual(vi.mocked(websites.save).mock.calls[0])
    expect(vi.mocked(websites.save).mock.calls[1]![2]).toEqual(change)
    expect(await center.retrySave()).toBe(false)
  })
  it('keeps the editor on a mismatched receipt, then discards a late response after a user change', async () => {
    await start()
    vi.mocked(websites.save).mockRejectedValueOnce(new Error('lost'))
    await center.save(siteId, change)
    const receipt = { siteId, revisionId: planId, version: 3 }
    for (const mismatch of [{ siteId: planId }, { version: 4 }, { revisionId: 'bad' }]) {
      vi.mocked(websites.saveReceipt).mockResolvedValueOnce({ ...receipt, ...mismatch })
      expect(await center.querySave()).toBe(false)
      expect(center.saveNeedsQuery.value).toBe(true)
      expect(center.saveNotFound.value).toBe(false)
    }
    const later = deferred<typeof receipt>()
    vi.mocked(websites.saveReceipt).mockReturnValueOnce(later.promise)
    const query = center.querySave()
    user.value = { subject: 'peer', isAdministrator: true }
    later.resolve(receipt)
    expect(await query).toBe(false)
    expect(center.saveNeedsQuery.value).toBe(false)
    expect(center.notice.value).toBe('')
    expect(websites.save).toHaveBeenCalledTimes(1)
  })
  it('forgets a pending save when access is denied', async () => {
    await start()
    vi.mocked(websites.save).mockRejectedValueOnce(new Error('lost'))
    await center.save(siteId, change)
    vi.mocked(websites.saveReceipt).mockRejectedValueOnce(new ApiError('denied', 403, {}))
    expect(await center.querySave()).toBe(false)
    expect(center.saveNeedsQuery.value).toBe(false)
    expect(center.administrator.value).toBe(false)
    expect(await center.retrySave()).toBe(false)
  })
  it('protects published or busy sites from draft deletion', async () => {
    await start()
    await center.open(siteId)
    expect(await center.deleteDraft()).toBe(false)
    center.selected.value!.publishedDraft = null
    center.selected.value!.hostBusy = true
    expect(await center.deleteDraft()).toBe(false)
    center.selected.value!.hostBusy = false
    expect(await center.deleteDraft()).toBe(true)
    expect(websites.deleteDraft).toHaveBeenCalledWith(siteId, expect.any(String), 3)
    expect(center.notice.value).toContain('内容文件和历史保留')
  })
})

describe('HTTPS selection and server approval', () => {
  const tls = {
    certificateId: '33333333-3333-4333-8333-333333333333',
    certificateVersion: 2,
    publicSha256: 'd'.repeat(64),
    listeners: [listener],
  }
  async function tlsPreview(actual: typeof tls | undefined = tls) {
    vi.mocked(websites.runtime).mockResolvedValue({
      enabled: true,
      allocation: [listener],
      supportsTls: true,
    })
    vi.mocked(websites.get).mockResolvedValue({
      ...structuredClone(status),
      draft: { ...draft, tls },
    })
    vi.mocked(websites.prepare).mockResolvedValue({ ...preview, tls: actual })
    await start()
    await prepare()
    center.checked.value = true
  }
  it('requires the explicitly advertised TLS capability before saving or preparing', async () => {
    vi.mocked(websites.get).mockResolvedValue({
      ...structuredClone(status),
      draft: { ...draft, tls },
    })
    await start()
    await center.open(siteId)
    await center.prepare('Publish')
    expect(websites.prepare).not.toHaveBeenCalled()
    expect(
      await center.save(siteId, {
        displayName: 'HTTPS',
        listeners: [listener],
        hostnames: ['site.example'],
        isDefault: false,
        expectedVersion: 3,
        tls,
      }),
    ).toBe(false)
    expect(websites.save).not.toHaveBeenCalled()
  })
  it('cannot confirm when the server omitted the TLS revision', async () => {
    await tlsPreview()
    center.approval.value!.tls = undefined
    expect(center.canConfirm.value).toBe(false)
    await center.confirm()
    expect(websites.confirm).not.toHaveBeenCalled()
  })
  it.each(['certificateVersion', 'publicSha256', 'listeners'] as const)(
    'cannot confirm a different server %s',
    async (field) => {
      await tlsPreview()
      center.approval.value!.tls = {
        ...tls,
        [field]: field === 'certificateVersion' ? 3 : field === 'listeners' ? [] : 'e'.repeat(64),
      }
      expect(center.canConfirm.value).toBe(false)
      await center.confirm()
      expect(websites.confirm).not.toHaveBeenCalled()
    },
  )
  it('confirms the exact server revision once and disables confirmation on capability loss', async () => {
    await tlsPreview()
    expect(center.canConfirm.value).toBe(true)
    center.runtime.value!.supportsTls = false
    expect(center.canConfirm.value).toBe(false)
    center.runtime.value!.supportsTls = true
    await center.confirm()
    expect(websites.confirm).toHaveBeenCalledTimes(1)
    expect(center.registration.value).toBe('Registered')
  })
})
