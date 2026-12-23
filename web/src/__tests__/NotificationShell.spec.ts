import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { ref } from 'vue'
import ElementPlus from 'element-plus'
import { ApiError } from '@/services/apiClient'
import AppShell from '@/layouts/AppShell.vue'
import type { CurrentUser } from '@/services/contracts'

const { request, session, push } = vi.hoisted(() => ({
  push: vi.fn<(path: string) => Promise<void>>(),
  request: vi.fn<(path: string) => Promise<unknown>>(),
  session: { user: null as unknown, authenticated: null as unknown },
}))
vi.mock('@/services/apiClient', async (original) => ({
  ...(await original<typeof import('@/services/apiClient')>()),
  apiRequest: request,
}))
vi.mock('@/services/authSession', () => ({ authSession: session }))
vi.mock('vue-router', async (original) => ({
  ...(await original<typeof import('vue-router')>()),
  useRoute: () => ({ path: '/portal' }),
  useRouter: () => ({ push }),
}))
const user = ref<CurrentUser | null>(null)
const authenticated = ref(true)
session.user = user
session.authenticated = authenticated
const wrappers: ReturnType<typeof mount>[] = []
const identity = (administrator: boolean): CurrentUser => ({
  subject: 'test-user',
  name: 'Test',
  groups: [],
  isAdministrator: administrator,
  permissionExpiresAtUtc: new Date(Date.now() + 7200000).toISOString(),
})
function create() {
  const wrapper = mount(AppShell, {
    attachTo: document.body,
    global: {
      plugins: [ElementPlus],
      stubs: { RouterView: true, RouterLink: true, ThemeSwitch: true },
    },
  })
  wrappers.push(wrapper)
  return wrapper
}
beforeEach(() => {
  vi.clearAllMocks()
  authenticated.value = true
  user.value = identity(false)
  request.mockImplementation(async (path) =>
    path === 'notifications/summary'
      ? { unreadCount: 3, totalCount: 5, snapshotSequence: 10 }
      : path.startsWith('notifications?')
        ? { items: [], nextBefore: null, snapshotSequence: 10 }
        : [],
  )
})
afterEach(() => {
  wrappers.splice(0).forEach((wrapper) => wrapper.unmount())
  document.body.innerHTML = ''
})

describe('Notification shell scope', () => {
  it('ordinary users have a real unread inbox but no task or management activity controls', async () => {
    const wrapper = create()
    await flushPromises()
    expect(wrapper.find('button[aria-label="通知"]').exists()).toBe(true)
    expect(wrapper.find('button[aria-label="任务"]').exists()).toBe(false)
    expect(wrapper.find('button[aria-label="通知"] .el-badge__content').text()).toBe('3')
    await wrapper.find('button[aria-label="通知"]').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('消息中心')
    expect(document.body.textContent).not.toContain('活动告警')
    expect(request.mock.calls.some(([path]) => path.startsWith('alerts'))).toBe(false)
  })
  it('opens only the site named by the availability notice', async () => {
    user.value = identity(true)
    const sourceId = '11111111-1111-4111-8111-111111111111'
    const targetPath = '/websites?siteId=' + sourceId
    const message = {
      id: 'incident',
      sourceId,
      targetPath,
      sequence: 2,
      sourceKind: 'Website',
      messageCode: 'WEBSITE_CHECK_DOWN',
      title: '首页连续两次检查异常',
      summary: '检查首页',
      severity: 'Critical',
      occurredAtUtc: '2026-12-16T00:00:00Z',
      publishedAtUtc: '2026-12-16T00:00:00Z',
      readAtUtc: null,
    }
    request.mockImplementation(async (path) =>
      path.startsWith('notifications?')
        ? {
            items: [
              {
                ...message,
                id: 'old',
                sequence: 1,
                targetPath: '/websites?siteId=22222222-2222-4222-8222-222222222222',
              },
              message,
            ],
            snapshotSequence: 2,
            nextBefore: null,
          }
        : path === 'notifications/summary'
          ? { unreadCount: 2, totalCount: 2, snapshotSequence: 2 }
          : [],
    )
    const wrapper = create()
    await flushPromises()
    await wrapper.find('button[aria-label="通知"]').trigger('click')
    await flushPromises()
    const buttons = Array.from(
      document.querySelectorAll<HTMLButtonElement>('[data-test="inbox-message"] button'),
    ).filter((x) => x.textContent?.trim() === '查看详情')
    expect(buttons).toHaveLength(2)
    buttons[0]!.click()
    await flushPromises()
    expect(push).not.toHaveBeenCalled()
    buttons[1]!.click()
    await flushPromises()
    expect(push).toHaveBeenCalledExactlyOnceWith(targetPath)
  })
  it('downgrade closes private drawers and ignores a late administrator response', async () => {
    user.value = identity(true)
    let finish: (value: unknown) => void = () => {}
    request.mockImplementation(async (path) =>
      path.startsWith('alerts?')
        ? new Promise((resolve) => {
            finish = resolve
          })
        : path === 'notifications/summary'
          ? { unreadCount: 9, totalCount: 9, snapshotSequence: 9 }
          : [],
    )
    const wrapper = create()
    await flushPromises()
    expect(wrapper.find('button[aria-label="任务"]').exists()).toBe(true)
    user.value = identity(false)
    await flushPromises()
    finish([{ id: 'private', summaryCode: 'PRIVATE_ADMIN_RISK', state: 'Active' }])
    await flushPromises()
    expect(wrapper.find('button[aria-label="任务"]').exists()).toBe(false)
    expect(document.body.textContent).not.toContain('PRIVATE_ADMIN_RISK')
    authenticated.value = false
    user.value = null
    await flushPromises()
    expect(wrapper.find('button[aria-label="通知"] .el-badge__content').exists()).toBe(false)
  })
})

describe('开发空间导航', () => {
  const catalog = 'development/workspaces/catalog'
  const valid = { runtimes: [], storageRootIds: [], capacity: {} }
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] }))
  afterEach(() => vi.useRealTimers())

  it('目录暂时不可用时按 Retry-After 重试，成功后显示入口', async () => {
    const load = vi
      .fn<() => Promise<typeof valid>>()
      .mockRejectedValueOnce(new ApiError('busy', 503, {}, 4))
      .mockResolvedValue(valid)
    request.mockImplementation(async (path) => (path === catalog ? load() : []))
    const wrapper = create()
    await flushPromises()
    expect(wrapper.text()).not.toContain('开发空间')
    await vi.advanceTimersByTimeAsync(3999)
    expect(load).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1)
    await flushPromises()
    expect(load).toHaveBeenCalledTimes(2)
    expect(wrapper.text()).toContain('开发空间')
  })

  it.each([
    [401, 1],
    [403, 1],
    [503, 2],
  ])('目录返回 %i 时限制请求次数', async (status, count) => {
    const load = vi
      .fn<() => Promise<typeof valid>>()
      .mockRejectedValue(new ApiError('error', status, {}))
    request.mockImplementation(async (path) => (path === catalog ? load() : []))
    const wrapper = create()
    await flushPromises()
    await vi.advanceTimersByTimeAsync(10000)
    expect(load).toHaveBeenCalledTimes(count)
    expect(wrapper.text()).not.toContain('开发空间')
  })

  it('换账号后忽略前一个用户迟到的重试结果', async () => {
    let resolve!: (result: typeof valid) => void
    const late = new Promise<typeof valid>((done) => {
      resolve = done
    })
    const load = vi
      .fn<() => Promise<typeof valid>>()
      .mockRejectedValueOnce(new ApiError('busy', 503, {}))
      .mockReturnValueOnce(late)
      .mockRejectedValue(new ApiError('denied', 403, {}))
    request.mockImplementation(async (path) => (path === catalog ? load() : []))
    const wrapper = create()
    await flushPromises()
    await vi.advanceTimersByTimeAsync(2000)
    expect(load).toHaveBeenCalledTimes(2)
    user.value = { ...identity(false), subject: 'other' }
    await flushPromises()
    resolve(valid)
    await flushPromises()
    expect(load).toHaveBeenCalledTimes(3)
    expect(wrapper.text()).not.toContain('开发空间')
  })

  it('用户退出后取消等待中的重试', async () => {
    const load = vi
      .fn<() => Promise<typeof valid>>()
      .mockRejectedValueOnce(new ApiError('busy', 503, {}))
      .mockResolvedValue(valid)
    request.mockImplementation(async (path) => (path === catalog ? load() : []))
    const wrapper = create()
    await flushPromises()
    authenticated.value = false
    await flushPromises()
    await vi.advanceTimersByTimeAsync(10000)
    expect(load).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).not.toContain('开发空间')
  })
})
