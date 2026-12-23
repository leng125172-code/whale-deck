import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import JobsView from '@/views/JobsView.vue'
import { result as restoreJobResult } from './fixtures/recursiveAclRestoreJobResult'
import { acknowledgeCancellation, mergeJobRead } from '@/services/jobCancellation'
import type { JobEvent } from '@/services/contracts'

const { request, stage, subscribe } = vi.hoisted(() => ({
  request: vi.fn<(path: string, init?: RequestInit) => Promise<unknown>>(),
  stage: vi.fn<(value?: string) => Promise<{ token: string }>>(),
  subscribe:
    vi.fn<
      (
        id: string,
        handlers: { progress: (event: JobEvent) => void; error: () => void },
      ) => () => void
    >(),
}))
vi.mock('@/services/apiClient', () => ({
  apiRequest: request,
  apiUrl: (path: string) => `/api/v1/${path}`,
  createIdempotencyKey: () => 'new-retry-key',
}))
vi.mock('@/services/operations', () => ({ stageSecret: stage, subscribeToJob: subscribe }))

const source = {
  id: 'source-job',
  jobType: 'containers.delete',
  state: 'Failed',
  phase: 'Failed',
  progressPercent: 10,
  errorCode: 'DOCKER_OPERATION_FAILED',
  createdAtUtc: '2026-10-12T01:00:00Z',
  completedAtUtc: '2026-10-12T01:01:00Z',
  resultJson: null,
}
const context = {
  jobId: source.id,
  jobType: source.jobType,
  resourceId: 'temporary-container',
  requiresInput: false,
  inputKind: null,
}
const plan = {
  planHash: 'fresh-plan',
  expiresAtUtc: '2099-01-01T00:00:00Z',
  changes: ['删除临时容器'],
  warnings: ['数据将按所选策略处理'],
}
const stubs = {
  ElDrawer: {
    props: ['modelValue'],
    template: '<section v-if="modelValue"><slot/><slot name="footer"/></section>',
  },
  ElDialog: {
    props: ['modelValue'],
    template: '<section v-if="modelValue"><slot/><slot name="footer"/></section>',
  },
}
const wrappers: ReturnType<typeof mount>[] = []

beforeEach(() => {
  request.mockReset()
  stage.mockReset()
  subscribe.mockReset()
  subscribe.mockReturnValue(() => {})
  request.mockImplementation(async (path: string) => {
    if (path === 'jobs?take=100') return [source]
    if (path === `jobs/${source.id}`) return source
    if (path.endsWith('/retry-context')) return context
    if (path.endsWith('/retry/plan')) return { context, plan }
    if (path.endsWith('/retry')) return { ...source, id: 'retry-job', state: 'Queued' }
    if (path === 'jobs/retry-job') return { ...source, id: 'retry-job', state: 'Queued' }
    throw new Error(`Unexpected request: ${path}`)
  })
})
afterEach(() => {
  wrappers.splice(0).forEach((wrapper) => wrapper.unmount())
})

for (const action of ['build', 'push', 'tag', 'pull']) {
  const build = action === 'build'
  const pull = action === 'pull'
  const tag = action === 'tag'
  it.each(['ok', 'extra', 'failed'])(
    'shows only confirmed ' + action + ' details (%s)',
    async (scenario) => {
      const digest = (build ? '' : 'sha256:') + 'd'.repeat(64)
      const target = pull ? 'postgres@sha256:' + 'b'.repeat(64) : 'ghcr.io/team/app:V1'
      const row = {
        ...source,
        jobType: pull ? 'containers.pull' : 'containers.image-' + action,
        state: scenario === 'failed' ? 'Failed' : 'Succeeded',
        errorCode: null,
        resultJson: JSON.stringify({
          target,
          [build ? 'contextSha256' : 'digest']: tag || pull ? undefined : digest,
          imageId: 'sha256:' + 'a'.repeat(64),
          other: scenario === 'extra' ? 'hidden-data' : undefined,
        }),
      }
      request.mockImplementation(async (path: string) =>
        path.endsWith('/events') ? [] : path === 'jobs?take=100' ? [row] : row,
      )
      const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
      wrappers.push(wrapper)
      await flushPromises()
      await wrapper.get('.el-table__body tr').trigger('click')
      await flushPromises()
      expect(wrapper.text().includes(digest)).toBe(!tag && !pull && scenario === 'ok')
      expect(wrapper.text().includes('已拉取')).toBe(pull && scenario === 'ok')
      expect(wrapper.text().includes('已添加本地标签')).toBe(tag && scenario === 'ok')
      expect(wrapper.text().includes(target)).toBe(scenario === 'ok')
      expect(wrapper.text()).not.toContain('hidden-data')
      expect(
        wrapper
          .text()
          .includes(
            pull
              ? '无法确认拉取结果'
              : tag
                ? '无法确认标签是否已添加'
                : build
                  ? '无法确认构建结果'
                  : '无法确认推送结果',
          ),
      ).toBe(scenario !== 'ok')
    },
  )
}

it.each([
  ['BuildStep:COPY:2/4', '当前阶段第 2/4 步 · COPY', '复制文件失败'],
  ['BuildStep:RUN:1/3', '当前阶段第 1/3 步 · RUN', '构建时不能联网'],
  ['BuildStep:UNKNOWN:9/3 hidden-data', '构建镜像', '请检查 Dockerfile'],
])('renders only safe image build phase fields (%s)', async (phase, label, hint) => {
  const row = {
    ...source,
    jobType: 'containers.image-build',
    phase,
    errorCode: 'IMAGE_BUILD_FAILED',
  }
  request.mockImplementation(async (path: string) =>
    path.endsWith('/events') ? [{ ...row, sequence: 1 }] : path === 'jobs?take=100' ? [row] : row,
  )
  const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
  wrappers.push(wrapper)
  await flushPromises()
  await wrapper.get('.el-table__body tr').trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain(label)
  expect(wrapper.text()).toContain(hint)
  expect(wrapper.text()).not.toContain('hidden-data')
})

it('keeps pending and completed build cancellation visible across event replay', async () => {
  const job = {
    ...source,
    jobType: 'containers.image-build',
    state: 'CancelRequested',
    phase: 'BuildStep:RUN:2/2',
    completedAtUtc: null,
    errorCode: null,
  }
  request.mockImplementation(async (path: string) =>
    path.endsWith('/events') ? [] : path === 'jobs?take=100' ? [{ ...job }] : { ...job },
  )
  const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
  wrappers.push(wrapper)
  await flushPromises()
  await wrapper.get('.el-table__body tr').trigger('click')
  await flushPromises()
  const handler = subscribe.mock.calls[0]![1]
  const stale = {
    state: 'Running',
    phase: 'Building',
    sequence: 1,
    progressPercent: 30,
    messageCode: 'JOB_RUNNING',
    occurredAtUtc: source.createdAtUtc,
  }
  handler.progress(stale)
  await flushPromises()
  expect(wrapper.text()).toContain('正在等待主机确认')
  expect(wrapper.findAll('button').some((button) => button.text() === '取消任务')).toBe(false)
  job.state = 'Canceled'
  job.phase = 'Canceled'
  handler.progress({
    ...stale,
    sequence: 2,
    state: 'Canceled',
    phase: 'Canceled',
    messageCode: 'JOB_CANCELED',
  })
  await flushPromises()
  handler.progress(stale)
  await flushPromises()
  expect(wrapper.text()).toContain('构建已取消')
  expect(wrapper.text()).not.toContain('正在构建镜像')
  expect(wrapper.findAll('button').some((button) => button.text() === '取消任务')).toBe(false)
})

it('warns that a local tag may be stale after an unconfirmed pull', async () => {
  const row = {
    ...source,
    jobType: 'containers.pull',
    errorCode: 'IMAGE_PULL_NOT_CONFIRMED',
    resultJson: 'hidden-data',
  }
  request.mockImplementation(async (path: string) =>
    path.endsWith('/events') ? [] : path === 'jobs?take=100' ? [row] : row,
  )
  const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
  wrappers.push(wrapper)
  await flushPromises()
  await wrapper.get('.el-table__body tr').trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain('本地同名镜像可能仍是旧版本')
  expect(wrapper.text()).not.toContain('hidden-data')
})

describe('Image cleanup receipts', () => {
  it.each(['partial', 'invalid', 'rejected'])(
    'shows only confirmed deletions for %s',
    async (kind) => {
      const image = 'sha256:' + 'd'.repeat(64)
      const row = {
        ...source,
        jobType: 'containers.prune',
        errorCode:
          kind === 'rejected' ? 'IMAGE_CLEANUP_PLAN_REJECTED' : 'IMAGE_CLEANUP_INTERRUPTED',
        resultJson:
          kind === 'rejected'
            ? null
            : JSON.stringify({
                removed: [image],
                ...(kind === 'invalid' ? { extra: 'hidden-data' } : {}),
              }),
      }
      request.mockImplementation(async (path: string) =>
        path.endsWith('/events') ? [] : path === 'jobs?take=100' ? [row] : row,
      )
      const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
      wrappers.push(wrapper)
      await flushPromises()
      await wrapper.get('.el-table__body tr').trigger('click')
      await flushPromises()
      const result = wrapper.get('.image-receipt').text()
      expect(result).not.toContain('hidden-data')
      expect(result.includes(image)).toBe(kind === 'partial')
      expect(result).toContain(
        kind === 'partial'
          ? '清理已中断'
          : kind === 'invalid'
            ? '未收到有效的删除记录'
            : '清理前检查未通过',
      )
    },
  )
})

describe('Job retry', () => {
  it.each([
    ['websites.publish', 'Queued'],
    ['websites.unpublish', 'Queued'],
    ['websites.publish', 'Failed'],
    ['websites.unpublish', 'Failed'],
  ])(
    '%s in %s requires the website workflow instead of generic cancellation or retry',
    async (jobType, state) => {
      const row = { ...source, jobType, state }
      request.mockImplementation(async (path: string) =>
        path.endsWith('/events') ? [] : path === 'jobs?take=100' ? [row] : row,
      )
      const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
      wrappers.push(wrapper)
      await flushPromises()
      await wrapper.get('.el-table__body tr').trigger('click')
      await flushPromises()
      expect(wrapper.findAll('button').some((button) => button.text() === '重新预检并重试')).toBe(
        false,
      )
      expect(wrapper.findAll('button').some((button) => button.text() === '取消任务')).toBe(false)
      expect(
        request.mock.calls.some(([path]) => path.includes('/retry') || path.endsWith('/cancel')),
      ).toBe(false)
    },
  )

  it('renders restore job facts and never falls back to raw private JSON', async () => {
    const result = restoreJobResult
    const row = {
      ...source,
      id: result.jobId,
      jobType: 'containers.files.recursive-acl-restore',
      state: 'Succeeded',
      resultJson: JSON.stringify(result),
    }
    request.mockImplementation(async (path) =>
      path.endsWith('/events') ? [] : path === 'jobs?take=100' ? [row] : row,
    )
    const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
    wrappers.push(wrapper)
    await flushPromises()
    await wrapper.get('.el-table__body tr').trigger('click')
    await flushPromises()
    expect(wrapper.get('[aria-label="递归ACL恢复安全结果"]').text()).toContain('来源原修改2')
    expect(wrapper.get('[aria-label="本次恢复实际结果"]').text()).toContain('实际修改4')
    expect(wrapper.findAll('button').some((b) => b.text() === '重新预检并重试')).toBe(false)
  })
  it.each([
    'containers.files.recycle-plan',
    'containers.files.recycle',
    'containers.files.recycle-restore-plan',
    'containers.files.recycle-restore',
    'containers.files.recycle-purge',
    'containers.files.recycle-purge-plan',
    'containers.files.recycle-archive',
    'containers.files.recycle-archive-plan',
    'containers.files.recursive-acl-plan',
    'containers.files.recursive-acl',
    'containers.files.recursive-acl-restore-plan',
    'containers.files.recursive-acl-restore',
  ])('%s never offers generic retry', async (jobType) => {
    const row = { ...source, jobType }
    request.mockImplementation(async (path: string) =>
      path.endsWith('/events') ? [] : path === 'jobs?take=100' ? [row] : row,
    )
    const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
    wrappers.push(wrapper)
    await flushPromises()
    await wrapper.get('.el-table__body tr').trigger('click')
    await flushPromises()
    expect(wrapper.findAll('button').some((b) => b.text() === '重新预检并重试')).toBe(false)
    expect(wrapper.text()).toContain('原任务不会通用重试')
    const recycle = jobType.startsWith('containers.files.recycle')
    const expected = recycle
      ? '前往文件页核对原回收、恢复或清理任务'
      : '前往文件页核对原递归ACL任务'
    const unrelated = recycle
      ? '前往文件页核对原递归ACL任务'
      : '前往文件页核对原回收、恢复或清理任务'
    expect(wrapper.text()).toContain(expected)
    expect(wrapper.text()).not.toContain(unrelated)
    expect(request.mock.calls.some(([path]) => path.includes('/retry'))).toBe(false)
  })

  it.each([
    'files.upload',
    'containers.files.upload',
    'containers.files.restore',
    'containers.files.mkdir',
  ])('%s requires a selected file and never exposes generic retry', async (jobType) => {
    const upload = { ...source, jobType }
    request.mockImplementation(async (path: string) => {
      if (path === 'jobs?take=100') return [upload]
      if (path === `jobs/${source.id}`) return upload
      throw new Error(`Unexpected request: ${path}`)
    })
    const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
    wrappers.push(wrapper)
    await flushPromises()
    await wrapper.get('.el-table__body tr').trigger('click')
    await flushPromises()
    expect(wrapper.findAll('button').some((button) => button.text() === '重新预检并重试')).toBe(
      false,
    )
    expect(wrapper.text()).toContain('原任务不会自动重传或重复发布')
    expect(request.mock.calls.some(([path]) => path.includes('/retry'))).toBe(false)
  })
  it('loads persisted events even for a finished job and closes the subscription on unmount', async () => {
    const close = vi.fn<() => void>()
    subscribe.mockReturnValue(close)
    const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
    await flushPromises()
    await wrapper.get('.el-table__body tr').trigger('click')
    await flushPromises()
    expect(subscribe).toHaveBeenCalledWith(source.id, expect.any(Object))
    const handler = subscribe.mock.calls[0]![1]
    handler.progress({
      sequence: 1,
      state: 'Failed',
      phase: '已记录的失败',
      progressPercent: null,
      messageCode: 'FAILED',
      occurredAtUtc: source.completedAtUtc,
    })
    await flushPromises()
    expect(wrapper.find('.el-timeline').text()).toContain('已记录的失败')
    wrapper.unmount()
    expect(close).toHaveBeenCalledOnce()
  })

  it('previews current changes and submits only after explicit confirmation with a new key', async () => {
    const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
    wrappers.push(wrapper)
    await flushPromises()
    await wrapper.get('.el-table__body tr').trigger('click')
    await flushPromises()
    const click = async (label: string) => {
      const button = wrapper.findAll('button').find((item) => item.text() === label)
      expect(button).toBeDefined()
      await button!.trigger('click')
      await flushPromises()
    }
    await click('重新预检并重试')
    await click('重新预检')
    expect(wrapper.text()).toContain('删除临时容器')
    expect(request.mock.calls.some(([path]) => path.endsWith('/retry'))).toBe(false)
    await click('确认重试')
    const submitted = request.mock.calls.find(([path]) => path.endsWith('/retry'))
    expect(submitted).toBeDefined()
    expect(submitted![1]!.headers).toEqual({ 'Idempotency-Key': 'new-retry-key' })
    expect(JSON.parse(submitted![1]!.body as string)).toMatchObject({
      confirmed: true,
      planHash: 'fresh-plan',
      idempotencyKey: 'new-retry-key',
    })
  })

  it.each([
    [source.jobType, 'password', 'acceptance-example-only'],
    ['applications.install', 'environment', 'BOX_CAPACITY=25'],
    ['containers.create', 'environment', 'X=1'],
    ['applications.configure', 'environment', '{"services":{}}'],
  ])(
    'requires replacement input outside the retry payload for %s',
    async (jobType, inputKind, replacement) => {
      const secretContext = { ...context, jobType, requiresInput: true, inputKind }
      request.mockImplementation(async (path: string) => {
        if (path === 'jobs?take=100') return [source]
        if (path === `jobs/${source.id}`) return source
        if (path.endsWith('/retry-context')) return secretContext
        if (path.endsWith('/retry/plan')) return { context: secretContext, plan }
        throw new Error(`Unexpected request: ${path}`)
      })
      stage.mockResolvedValue({ token: 'restaged-ticket' })
      const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
      wrappers.push(wrapper)
      await flushPromises()
      await wrapper.get('.el-table__body tr').trigger('click')
      await flushPromises()
      await wrapper
        .findAll('button')
        .find((item) => item.text() === '重新预检并重试')!
        .trigger('click')
      await flushPromises()
      await wrapper
        .findAll('button')
        .find((item) => item.text() === '重新预检')!
        .trigger('click')
      await flushPromises()
      expect(stage).not.toHaveBeenCalled()
      expect(request.mock.calls.some(([path]) => path.endsWith('/retry/plan'))).toBe(false)
      await wrapper
        .get(inputKind === 'password' ? 'input[type="password"]' : 'textarea')
        .setValue(replacement)
      await wrapper
        .findAll('button')
        .find((item) => item.text() === '重新预检')!
        .trigger('click')
      await flushPromises()
      const expectedArgs =
        inputKind === 'environment' && jobType !== 'applications.configure'
          ? [replacement, 'environment']
          : [replacement]
      expect(stage.mock.calls).toEqual([expectedArgs])
      const preview = request.mock.calls.find(([path]) => path.endsWith('/retry/plan'))
      expect(JSON.parse(preview![1]!.body as string)).toEqual({ inputTicket: 'restaged-ticket' })
      expect(preview![1]!.body).not.toContain(replacement)
    },
  )
})

describe('Task result empty states', () => {
  const workspaceId = '5422dfc0-e1d0-43f3-adb8-baa762118605'
  const runId = '005163e5-32c4-4340-b0c9-48321fe58126'
  it.each([
    ['run', workspaceId, runId, '/' + workspaceId + '/runs/' + runId],
    ['pipeline', workspaceId, runId, '/' + workspaceId + '/pipelines/' + runId],
    ['pipeline', workspaceId, '../other', '/' + workspaceId + '/runs'],
    ['archive', workspaceId, runId, '/' + workspaceId + '/environment'],
    ['lifecycle', workspaceId, runId, '/' + workspaceId + '/environment'],
    ['run', workspaceId, '../other', '/' + workspaceId + '/runs'],
    ['run', '00000000-0000-0000-0000-000000000000', runId, ''],
    ['archive', '../other', runId, ''],
  ])('routes %s for workspace %s and job %s', async (kind, id, jobId, suffix) => {
    const job = { ...source, id: jobId, jobType: 'development.workspace.' + kind, workspaceId: id }
    request.mockImplementation(async (path) =>
      path === 'jobs?take=100' ? [{ ...job }] : { ...job },
    )
    const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
    wrappers.push(wrapper)
    await flushPromises()
    await wrapper.get('.el-table__body tr').trigger('click')
    await flushPromises()
    expect(wrapper.get('a[href^="/development/workspaces"]').attributes('href')).toBe(
      '/development/workspaces' + suffix,
    )
  })

  it.each(
    [
      ['lifecycle', '请在开发空间页面查看启停状态或重新授权继续'],
      ['run', '运行记录'],
      ['pipeline', '流水线'],
      ['archive', '归档'],
    ].flatMap(([kind, notice]) =>
      ['Running', 'Failed', 'Canceled', 'RolledBack'].map((state) => ({ kind, notice, state })),
    ),
  )(
    'workspace $kind $state keeps its bound controls on the workspace page',
    async ({ kind, notice, state }) => {
      const job = {
        ...source,
        jobType: 'development.workspace.' + kind,
        state,
        phase: 'HostConfirmation',
      }
      request.mockImplementation(async (path) =>
        path === 'jobs?take=100' ? [{ ...job }] : { ...job },
      )
      const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
      wrappers.push(wrapper)
      await flushPromises()
      await wrapper.get('.el-table__body tr').trigger('click')
      await flushPromises()
      expect(wrapper.text()).toContain(notice)
      expect(wrapper.get('a[href="/development/workspaces"]').text()).toBe('打开开发空间')
      expect(
        wrapper
          .findAll('button')
          .some((button) => ['取消任务', '重新预检并重试'].includes(button.text())),
      ).toBe(false)
      expect(
        request.mock.calls.some(([path]) => path.includes('/cancel') || path.includes('/retry')),
      ).toBe(false)
    },
  )

  it.each(['containers.files.acl', 'containers.files.acl-plan'])(
    '%s never offers generic retry or Unknown cancellation',
    async (jobType) => {
      const job = { ...source, jobType, state: 'Running', phase: 'AwaitingContainerAclReceipt' }
      request.mockImplementation(async (path) =>
        path === 'jobs?take=100' ? [{ ...job }] : { ...job },
      )
      const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
      wrappers.push(wrapper)
      await flushPromises()
      await wrapper.get('.el-table__body tr').trigger('click')
      await flushPromises()
      expect(wrapper.findAll('button').some((b) => b.text() === '取消任务')).toBe(false)
      job.state = 'Failed'
      job.phase = 'Acknowledged'
      await wrapper
        .findAll('button')
        .find((b) => b.text() === '刷新')!
        .trigger('click')
      await flushPromises()
      expect(wrapper.findAll('button').some((b) => b.text() === '重新预检并重试')).toBe(false)
      expect(wrapper.text()).toContain('原任务不会自动重复执行')
      expect(
        request.mock.calls.some(([path]) => path.includes('/retry') || path.includes('/cancel')),
      ).toBe(false)
    },
  )
  it.each(['Succeeded', 'Failed', 'Canceled', 'RolledBack', 'Queued', 'Running'])(
    '%s does not imply an empty result is waiting for success',
    async (state) => {
      const job = { ...source, state }
      request.mockImplementation(async (path) => (path === 'jobs?take=100' ? [job] : job))
      const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
      wrappers.push(wrapper)
      await flushPromises()
      await wrapper.get('.el-table__body tr').trigger('click')
      await flushPromises()
      expect(wrapper.get('.job-result').text()).toBe(
        ['Queued', 'Running'].includes(state)
          ? '任务尚未结束，暂无可展示的安全结果。'
          : '任务已结束，未记录可展示的安全结果。',
      )
      expect(wrapper.text()).not.toContain('任务成功后')
    },
  )
})

it('refreshes the original result after terminal SSE even when the task left the latest list', async () => {
  let detailReads = 0
  const job = { ...source, state: 'Running', resultJson: null as string | null }
  request.mockImplementation(async (path) => {
    if (path === 'jobs?take=100') return detailReads ? [] : [job]
    if (path === `jobs/${job.id}`) {
      detailReads++
      return { ...job }
    }
    throw new Error(`Unexpected request: ${path}`)
  })
  const wrapper = mount(JobsView, { global: { plugins: [ElementPlus], stubs } })
  wrappers.push(wrapper)
  await flushPromises()
  await wrapper.get('.el-table__body tr').trigger('click')
  await flushPromises()
  job.state = 'Succeeded'
  job.resultJson = '{"safe":"original result"}'
  subscribe.mock.calls[0]![1].progress({
    sequence: 2,
    state: 'Succeeded',
    phase: 'Completed',
    progressPercent: 100,
    messageCode: 'COMPLETED',
    occurredAtUtc: source.completedAtUtc,
  })
  await flushPromises()
  expect(wrapper.get('.job-result').text()).toBe(job.resultJson)
  expect(detailReads).toBe(2)
  expect(request.mock.calls.some(([, init]) => init?.method)).toBe(false)
})

describe('cancellation updates', () => {
  it.each(['applications.rehearse-restore', 'containers.image-build'])(
    '%s keeps the accepted request until an actual result arrives',
    (jobType) => {
      const job = { ...source, jobType, state: 'Waiting' }
      acknowledgeCancellation(job)
      expect(job.state).toBe('CancelRequested')
      for (const state of ['Queued', 'Running', 'Waiting']) {
        expect(mergeJobRead(job, { ...job, state })).toBe(job)
      }
      for (const state of ['Canceled', 'Failed', 'Succeeded', 'RolledBack']) {
        const finished = { ...job, state }
        expect(mergeJobRead(job, finished)).toBe(finished)
        acknowledgeCancellation(finished)
        expect(finished.state).toBe(state)
        expect(mergeJobRead(finished, job)).toBe(finished)
      }
      const other = { ...job, state: 'Running', id: 'another-job' }
      expect(mergeJobRead(job, other)).toBe(other)
    },
  )

  it('does not assume a cancellation state for other operations', () => {
    const job = { ...source, state: 'Running' }
    acknowledgeCancellation(job)
    expect(job.state).toBe('Running')
  })
})
