import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ApiError, apiRequest, createIdempotencyKey } from './apiClient'
import { authSession } from './authSession'
import { fileQuery, type FileEntry, type FileRoot } from './fileManagement'
import {
  mutationTerminal,
  type FileMutationCommand,
  type FileMutationIntent,
  type FileMutationPlan,
  type FrozenFileMutation,
} from './fileMutations'

export interface WebsiteContentTarget {
  siteId: string
  contentRootId: string
}
export function createWebsiteContent(
  target: () => WebsiteContentTarget,
  disabled: () => boolean,
  denied: (reason: unknown) => void,
) {
  const candidate = ref<FileMutationCommand | null>(null)
  const plan = ref<FileMutationPlan | null>(null)
  const frozen = ref<FrozenFileMutation | null>(null)
  const intent = ref<FileMutationIntent | null>(null)
  const observed = ref<{ path: string; entry: FileEntry }[]>([])
  const checked = ref(false)
  const busy = ref(false)
  const error = ref('')
  const message = ref('尚未核对内容目录。')
  const publicDirectory = ref(false)
  const now = ref(Date.now())
  const base = computed(() => target().siteId.replace(/-/g, ''))
  const publicPath = computed(() => `${base.value}/public`)
  const indexPath = computed(() => `${publicPath.value}/index.html`)
  const administrator = computed(
    () => authSession.authenticated.value && authSession.user.value?.isAdministrator === true,
  )
  const unsettled = computed(() => !!intent.value && !mutationTerminal(intent.value.state))
  const locked = computed(() => busy.value || !!plan.value || !!frozen.value || unsettled.value)
  const expired = computed(
    () =>
      !plan.value ||
      !Number.isFinite(Date.parse(plan.value.expiresAtUtc)) ||
      Date.parse(plan.value.expiresAtUtc) <= now.value,
  )
  const canConfirm = computed(
    () =>
      administrator.value &&
      !disabled() &&
      !busy.value &&
      !!plan.value &&
      !frozen.value &&
      checked.value &&
      !expired.value,
  )
  let generation = 0
  let disposed = false
  let timer: ReturnType<typeof setTimeout> | undefined
  let clock: ReturnType<typeof setInterval> | undefined
  function reset() {
    generation++
    if (timer) clearTimeout(timer)
    if (clock) clearInterval(clock)
    timer = undefined
    clock = undefined
    candidate.value = null
    plan.value = null
    frozen.value = null
    intent.value = null
    observed.value = []
    checked.value = false
    busy.value = false
    error.value = ''
    message.value = '尚未核对内容目录。'
    publicDirectory.value = false
  }
  function live(current: number) {
    return !disposed && generation === current && administrator.value
  }
  function failure(reason: unknown) {
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      reset()
      denied(reason)
    }
    error.value = reason instanceof Error ? reason.message : '内容准备请求失败'
  }
  function validTarget() {
    return (
      /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(target().siteId) &&
      target().siteId !== '00000000-0000-0000-0000-000000000000' &&
      /^[a-z0-9][a-z0-9._-]{0,95}$/.test(target().contentRootId)
    )
  }
  async function entry(path: string): Promise<FileEntry | null> {
    try {
      return await apiRequest<FileEntry>(`files/entry?${fileQuery(target().contentRootId, path)}`)
    } catch (reason) {
      if (
        reason instanceof ApiError &&
        reason.status === 404 &&
        ['FILES_NOT_FOUND', 'RESOURCE_NOT_FOUND'].includes(reason.problem.code || '')
      )
        return null
      throw reason
    }
  }
  async function probe() {
    if (!administrator.value || locked.value || !validTarget()) return
    const current = generation
    busy.value = true
    error.value = ''
    candidate.value = null
    publicDirectory.value = false
    observed.value = []
    try {
      const roots = await apiRequest<FileRoot[]>('files/roots')
      if (!live(current)) return
      const root = roots.find((item) => item.id === target().contentRootId)
      if (
        !root ||
        !['files-list', 'files-stat', 'files-mutate'].every((action) =>
          root.actions.includes(action),
        )
      )
        throw new Error('本站内容根尚未授权目录查询与文件操作，请先完成主机目录配置。')
      for (const path of [base.value, publicPath.value]) {
        const value = await entry(path)
        if (!live(current)) return
        if (!value) {
          candidate.value = {
            kind: 'mkdir',
            source: null,
            target: { rootId: root.id, path },
            expectedVersion: 'ABSENT',
            mode: '0755',
          }
          message.value = `缺少目录 ${path}，可预览创建公开目录；只创建这一层，不覆盖已有目标。`
          return
        }
        if (value.kind !== 'Directory' || value.isProtected)
          throw new Error('内容路径不是可管理的普通目录，保留现状并停止准备。')
        observed.value.push({ path, entry: value })
      }
      publicDirectory.value = true
      const value = await entry(indexPath.value)
      if (!live(current)) return
      if (!value) {
        message.value = '目录已存在，请在内容目录上传 index.html；上传完成后重新核对。'
        return
      }
      if (value.kind !== 'File' || value.isProtected || !/^[0-9a-fA-F]{64}$/.test(value.version))
        throw new Error('首页不是可管理的普通单链接文件，保留现状并停止准备。')
      observed.value.push({ path: indexPath.value, entry: value })
      if (value.mode === '0644') {
        message.value = '目录和首页已找到；现有目录权限保留，实际网站可读性仍需发布时验证。'
        return
      }
      candidate.value = {
        kind: 'chmod',
        source: { rootId: root.id, path: indexPath.value },
        target: null,
        expectedVersion: value.version,
        mode: '0644',
      }
      message.value = `首页当前权限 ${value.mode}，可明确将这个版本设为公开可读的 0644；不修改其他文件、目录或所有者。`
    } catch (reason) {
      if (live(current)) failure(reason)
    } finally {
      if (live(current)) busy.value = false
    }
  }
  function sameCommand(a: FileMutationCommand, b: FileMutationCommand) {
    return (
      a.kind === b.kind &&
      a.mode === b.mode &&
      a.expectedVersion === b.expectedVersion &&
      a.source?.rootId === b.source?.rootId &&
      a.source?.path === b.source?.path &&
      a.target?.rootId === b.target?.rootId &&
      a.target?.path === b.target?.path
    )
  }
  async function prepare() {
    if (!administrator.value || disabled() || locked.value || !candidate.value) return
    const command = JSON.parse(JSON.stringify(candidate.value)) as FileMutationCommand
    const current = generation
    busy.value = true
    error.value = ''
    checked.value = false
    try {
      const value = await apiRequest<FileMutationPlan>('files/operations/plan', {
        method: 'POST',
        body: JSON.stringify(command),
      })
      if (!live(current)) return
      if (!sameCommand(value.command, command))
        throw new Error('内容计划与请求不一致，请重新核对。')
      plan.value = value
      now.value = Date.now()
      clock = setInterval(() => {
        now.value = Date.now()
      }, 1000)
    } catch (reason) {
      if (live(current)) failure(reason)
    } finally {
      if (live(current)) busy.value = false
    }
  }
  function dismiss() {
    if (busy.value || frozen.value) return
    plan.value = null
    checked.value = false
    if (clock) clearInterval(clock)
    clock = undefined
  }
  async function confirm() {
    now.value = Date.now()
    if (!canConfirm.value || !plan.value) return
    const current = generation
    frozen.value = {
      planHash: plan.value.planHash,
      confirmed: true,
      idempotencyKey: createIdempotencyKey(),
    }
    busy.value = true
    error.value = ''
    checked.value = false
    try {
      const value = await apiRequest<FileMutationIntent>('files/operations', {
        method: 'POST',
        headers: { 'Idempotency-Key': frozen.value.idempotencyKey },
        body: JSON.stringify(frozen.value),
      })
      if (!live(current)) return
      accept(value)
    } catch (reason) {
      if (live(current)) failure(reason)
    } finally {
      if (live(current)) busy.value = false
    }
  }
  function accept(value: FileMutationIntent) {
    if (!plan.value || !sameCommand(value.command, plan.value.command))
      throw new Error('原任务与内容计划不一致，停止并保留原确认。')
    intent.value = value
    frozen.value = null
    plan.value = null
    candidate.value = null
    if (clock) clearInterval(clock)
    clock = undefined
    if (!mutationTerminal(value.state) && value.state !== 'Unknown') schedule()
  }
  async function resolve() {
    if (!administrator.value || busy.value || !frozen.value) return
    const current = generation
    busy.value = true
    error.value = ''
    try {
      const value = await apiRequest<FileMutationIntent | null>('files/operations/resolve', {
        method: 'POST',
        headers: { 'Idempotency-Key': frozen.value.idempotencyKey },
        body: JSON.stringify(frozen.value),
      })
      if (!live(current)) return
      if (value) accept(value)
      else {
        frozen.value = null
        plan.value = null
        checked.value = false
        if (clock) clearInterval(clock)
        clock = undefined
        message.value = '原确认已明确过期且未登记，可重新核对内容。'
      }
    } catch (reason) {
      if (live(current)) failure(reason)
    } finally {
      if (live(current)) busy.value = false
    }
  }
  function schedule() {
    if (timer) clearTimeout(timer)
    timer = setTimeout(() => {
      void query()
    }, 2000)
  }
  async function query() {
    if (!administrator.value || !intent.value || busy.value) {
      if (intent.value && !mutationTerminal(intent.value.state) && intent.value.state !== 'Unknown')
        schedule()
      return
    }
    if (timer) clearTimeout(timer)
    timer = undefined
    const current = generation,
      id = intent.value.id
    try {
      const value = await apiRequest<FileMutationIntent>(
        `files/operations/${encodeURIComponent(id)}`,
      )
      if (!live(current) || intent.value?.id !== id) return
      if (!sameCommand(value.command, intent.value.command))
        throw new Error('原内容任务绑定已变化，停止查询。')
      if (value.version < intent.value.version) return
      intent.value = value
      if (value.state === 'Succeeded') {
        message.value = '原文件操作已完成，请重新核对内容后选择下一步。'
      } else if (!mutationTerminal(value.state) && value.state !== 'Unknown') schedule()
    } catch (reason) {
      if (live(current)) failure(reason)
    }
  }
  const stop = watch(
    [
      () => target().siteId,
      () => target().contentRootId,
      () => authSession.authenticated.value,
      () => authSession.user.value?.subject,
      () => authSession.user.value?.isAdministrator,
    ],
    reset,
    { flush: 'sync' },
  )
  onBeforeUnmount(() => {
    disposed = true
    stop()
    reset()
  })
  return {
    candidate,
    plan,
    frozen,
    intent,
    observed,
    checked,
    busy,
    error,
    message,
    publicDirectory,
    publicPath,
    administrator,
    locked,
    expired,
    canConfirm,
    probe,
    prepare,
    dismiss,
    confirm,
    resolve,
    query,
  }
}
