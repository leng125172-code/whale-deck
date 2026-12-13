import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, ref } from 'vue'
import { flushPromises, mount } from '@vue/test-utils'
import { ApiError } from '@/services/apiClient'
import { createWebsiteContent } from '@/services/websiteContent'
import type { FileEntry } from '@/services/fileManagement'
import type { FileMutationCommand, FileMutationIntent } from '@/services/fileMutations'

const { request, identity } = vi.hoisted(() => ({
  request: vi.fn<(path: string, init?: RequestInit) => Promise<unknown>>(),
  identity: { user: null as unknown, authenticated: null as unknown },
}))
vi.mock('@/services/apiClient', async (original) => ({
  ...(await original<typeof import('@/services/apiClient')>()),
  apiRequest: request,
}))
vi.mock('@/services/authSession', () => ({ authSession: identity }))
const user = ref<{ subject: string; isAdministrator: boolean } | null>(null)
const authenticated = ref(false)
identity.user = user
identity.authenticated = authenticated
const target = ref({
  siteId: '11111111-1111-4111-8111-111111111111',
  contentRootId: 'whaledeck.files.sites',
})
const disabled = ref(false)
const base = '11111111111141118111111111111111'
const version = 'a'.repeat(64)
const directory = (name: string): FileEntry => ({
  name,
  kind: 'Directory',
  sizeBytes: 0,
  modifiedAtUnixMs: 0,
  version,
  mode: '0755',
  isProtected: false,
})
const entries = new Map<string, FileEntry>()
let planned: FileMutationCommand
let operation: FileMutationIntent
let content: ReturnType<typeof createWebsiteContent>
const denied = vi.fn<(reason: unknown) => void>()
const wrappers: ReturnType<typeof mount>[] = []
function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((yes) => {
    resolve = yes
  })
  return { promise, resolve }
}
function start() {
  const wrapper = mount(
    defineComponent({
      setup() {
        content = createWebsiteContent(
          () => target.value,
          () => disabled.value,
          denied,
        )
        return () => null
      },
    }),
  )
  wrappers.push(wrapper)
  return wrapper
}
async function preview() {
  await content.probe()
  await content.prepare()
}
function writes(path: string) {
  return request.mock.calls.filter(([url]) => url === path)
}
beforeEach(() => {
  vi.useFakeTimers()
  request.mockReset()
  denied.mockReset()
  entries.clear()
  authenticated.value = true
  user.value = { subject: 'owner', isAdministrator: true }
  disabled.value = false
  target.value = {
    siteId: '11111111-1111-4111-8111-111111111111',
    contentRootId: 'whaledeck.files.sites',
  }
  request.mockImplementation(async (path, init) => {
    if (path === 'files/roots')
      return [
        {
          id: target.value.contentRootId,
          name: '网站内容',
          actions: ['files-list', 'files-stat', 'files-mutate', 'files-upload'],
        },
      ]
    if (path.startsWith('files/entry?')) {
      const key = new URLSearchParams(path.split('?')[1]).get('path')!
      const value = entries.get(key)
      if (!value) throw new ApiError('missing', 404, { code: 'RESOURCE_NOT_FOUND' })
      return { ...value }
    }
    if (path === 'files/operations/plan') {
      planned = JSON.parse(init!.body as string) as FileMutationCommand
      return {
        planHash: 'secret-file-plan',
        expiresAtUtc: new Date(Date.now() + 60000).toISOString(),
        command: planned,
        sizeBytes: 0,
        warning: '只操作明确版本',
      }
    }
    if (path === 'files/operations') {
      operation = {
        id: '22222222-2222-4222-8222-222222222222',
        jobId: 'job',
        command: planned,
        sizeBytes: 0,
        state: 'Pending',
        expiresAtUtc: '2099-01-01T00:00:00Z',
        resultCode: null,
        version: 1,
        publishedVersion: null,
        sourceRetained: false,
      }
      return { ...operation }
    }
    if (path.startsWith('files/operations/')) return { ...operation }
    throw new Error('Unexpected request')
  })
})
afterEach(() => {
  wrappers.splice(0).forEach((wrapper) => wrapper.unmount())
  vi.useRealTimers()
})

describe('explicit website content preparation', () => {
  it('preserves an approval when a parent rerenders an equivalent target object', async () => {
    start()
    await preview()
    target.value = { ...target.value }
    await flushPromises()
    expect(content.plan.value?.planHash).toBe('secret-file-plan')
    expect(content.locked.value).toBe(true)
  })
  it('performs no automatic requests or writes on mount', () => {
    start()
    expect(request).not.toHaveBeenCalled()
  })
  it('plans only the first absent directory, with public0755 and no recursive mkdir', async () => {
    start()
    await preview()
    expect(planned).toEqual({
      kind: 'mkdir',
      source: null,
      target: { rootId: target.value.contentRootId, path: base },
      expectedVersion: 'ABSENT',
      mode: '0755',
    })
    expect(content.locked.value).toBe(true)
    expect(writes('files/operations')).toEqual([])
    await content.confirm()
    expect(writes('files/operations')).toEqual([])
    content.checked.value = true
    await Promise.all([content.confirm(), content.confirm()])
    expect(writes('files/operations')).toHaveLength(1)
    await content.probe()
    expect(writes('files/operations/plan')).toHaveLength(1)
  })
  it('creates public only after the previous actual operation succeeded and metadata was reread', async () => {
    start()
    await preview()
    content.checked.value = true
    await content.confirm()
    entries.set(base, directory(base))
    operation.state = 'Succeeded'
    operation.version = 2
    await content.query()
    await content.probe()
    await content.prepare()
    expect(planned.target?.path).toBe(base + '/public')
    expect(writes('files/operations')).toHaveLength(1)
  })
  it('allows upload navigation only after both actual directories are observed', async () => {
    entries.set(base, directory(base))
    start()
    await content.probe()
    expect(content.publicDirectory.value).toBe(false)
    entries.set(base + '/public', directory('public'))
    await content.probe()
    expect(content.publicDirectory.value).toBe(true)
    expect(content.candidate.value).toBeNull()
    expect(content.message.value).toContain('上传 index.html')
  })
  it('preserves existing directory modes and prepares an exact-version single-file0644 approval', async () => {
    entries.set(base, { ...directory(base), mode: '0750' })
    entries.set(base + '/public', directory('public'))
    entries.set(base + '/public/index.html', {
      ...directory('index.html'),
      kind: 'File',
      mode: '0600',
    })
    start()
    await preview()
    expect(planned).toEqual({
      kind: 'chmod',
      source: { rootId: target.value.contentRootId, path: base + '/public/index.html' },
      target: null,
      expectedVersion: version,
      mode: '0644',
    })
    expect(content.observed.value[0]?.entry.mode).toBe('0750')
    expect(content.message.value).toContain('不修改其他文件、目录或所有者')
  })
  it('does not alter an already0644 index or claim runtime health', async () => {
    entries.set(base, directory(base))
    entries.set(base + '/public', directory('public'))
    entries.set(base + '/public/index.html', {
      ...directory('index.html'),
      kind: 'File',
      mode: '0644',
    })
    start()
    await content.probe()
    await content.prepare()
    expect(content.candidate.value).toBeNull()
    expect(content.message.value).toContain('实际网站可读性仍需发布时验证')
    expect(writes('files/operations/plan')).toEqual([])
  })
  it.each([
    { kind: 'Symlink', isProtected: true },
    { kind: 'File', isProtected: false },
    { kind: 'Directory', isProtected: true },
  ])('refuses an existing unsafe path %j', async (value) => {
    entries.set(base, { ...directory(base), ...value })
    start()
    await preview()
    expect(content.error.value).toContain('停止准备')
    expect(writes('files/operations/plan')).toEqual([])
  })
  it('does not interpret a gateway or route404 as an absent target', async () => {
    request.mockRejectedValueOnce(
      new ApiError('Agent gone', 404, { code: 'AGENT_RESOURCE_NOT_FOUND' }),
    )
    start()
    await content.probe()
    expect(content.candidate.value).toBeNull()
  })
  it('requires the current root mutation authorization', async () => {
    request.mockResolvedValueOnce([
      { id: target.value.contentRootId, actions: ['files-list', 'files-stat'] },
    ])
    start()
    await preview()
    expect(content.error.value).toContain('尚未授权')
    expect(content.candidate.value).toBeNull()
  })
  it('refuses a mismatched signed plan without showing a confirmable state', async () => {
    start()
    await content.probe()
    request.mockResolvedValueOnce({
      planHash: 'bad',
      expiresAtUtc: '2099-01-01T00:00:00Z',
      command: { ...content.candidate.value, mode: '0777' },
    })
    await content.prepare()
    expect(content.plan.value).toBeNull()
    expect(content.error.value).toContain('不一致')
  })
  it('an expired plan cannot be confirmed after the click-time check', async () => {
    start()
    await preview()
    content.checked.value = true
    vi.setSystemTime(Date.now() + 61000)
    await content.confirm()
    expect(writes('files/operations')).toEqual([])
  })
  it('lost confirmation retains the exact frozen key and resolves without resending', async () => {
    start()
    await preview()
    content.checked.value = true
    request.mockRejectedValueOnce(new Error('lost response'))
    await content.confirm()
    const original = writes('files/operations')[0]![1]!
    content.dismiss()
    expect(content.plan.value).not.toBeNull()
    await content.confirm()
    expect(writes('files/operations')).toHaveLength(1)
    request.mockResolvedValueOnce(null)
    await content.resolve()
    expect(writes('files/operations/resolve')[0]![1]).toEqual(original)
    expect(content.frozen.value).toBeNull()
    expect(content.plan.value).toBeNull()
    expect(content.locked.value).toBe(false)
  })
  it('unknown preserves the original intent and prevents the next operation', async () => {
    start()
    await preview()
    content.checked.value = true
    await content.confirm()
    operation.state = 'Unknown'
    operation.version = 2
    await content.query()
    const before = request.mock.calls.length
    await content.probe()
    await content.prepare()
    await vi.advanceTimersByTimeAsync(10000)
    expect(request.mock.calls).toHaveLength(before)
    expect(content.locked.value).toBe(true)
  })
  it.each(['subject', 'logout', 'role', 'target'])(
    'clears secrets and ignores a late submission on %s change',
    async (change) => {
      start()
      await preview()
      content.checked.value = true
      const late = deferred<FileMutationIntent>()
      request.mockReturnValueOnce(late.promise)
      const promise = content.confirm()
      if (change === 'subject') user.value = { subject: 'other', isAdministrator: true }
      if (change === 'role') user.value = { subject: 'owner', isAdministrator: false }
      if (change === 'logout') authenticated.value = false
      if (change === 'target')
        target.value = { ...target.value, siteId: '33333333-3333-4333-8333-333333333333' }
      late.resolve({ ...operation, command: planned })
      await promise
      await flushPromises()
      expect(content.frozen.value).toBeNull()
      expect(content.plan.value).toBeNull()
      expect(content.intent.value).toBeNull()
    },
  )
  it('server403 clears approval before the session cache refreshes', async () => {
    start()
    await preview()
    content.checked.value = true
    request.mockRejectedValueOnce(new ApiError('revoked', 403, {}))
    await content.confirm()
    expect(denied).toHaveBeenCalledTimes(1)
    expect(content.frozen.value).toBeNull()
    expect(content.plan.value).toBeNull()
  })
  it('stops automatic polling after read failure and allows only a manual original query', async () => {
    start()
    await preview()
    content.checked.value = true
    await content.confirm()
    request.mockRejectedValueOnce(new Error('read failed'))
    await content.query()
    const before = request.mock.calls.length
    await vi.advanceTimersByTimeAsync(10000)
    expect(request.mock.calls).toHaveLength(before)
    expect(content.intent.value?.id).toBe(operation.id)
    await content.query()
    expect(request.mock.calls).toHaveLength(before + 1)
  })
})
