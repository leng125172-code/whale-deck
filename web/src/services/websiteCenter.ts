import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ApiError, createIdempotencyKey } from './apiClient'
import { authSession } from './authSession'
import {
  websites,
  sameRedirect,
  sameTransferLimits,
  websitePublicationTerminal,
  websiteListenerLabel,
  type WebsiteChange,
  type WebsiteDraft,
  type WebsitePlan,
  type WebsitePlanCommand,
  type WebsitePublication,
  type WebsiteRuntime,
  type WebsiteStatus,
} from './websites'

/** Component-lifetime approval secrets stay in memory and are discarded on identity loss. */
export function createWebsiteCenter() {
  const copy = <T>(value: T): T => JSON.parse(JSON.stringify(value)) as T
  const runtime = ref<WebsiteRuntime | null>(null)
  const runtimeError = ref('')
  const runtimeTraceId = ref('')
  const items = ref<WebsiteDraft[]>([])
  const nextAfter = ref<string | null>(null)
  const selected = ref<WebsiteStatus | null>(null)
  const publication = ref<WebsitePublication | null>(null)
  const approval = ref<WebsitePlan | null>(null)
  const approvalDraft = ref<WebsiteDraft | null>(null)
  const registration = ref<
    'Preview' | 'Submitting' | 'Uncertain' | 'Ready' | 'Registered' | 'Expired'
  >('Preview')
  const checked = ref(false)
  const busy = ref(false)
  const loading = ref(false)
  const error = ref('')
  const traceId = ref('')
  const notice = ref('')
  const now = ref(Date.now())
  let generation = 0
  let selection = 0
  let timer: ReturnType<typeof setTimeout> | undefined
  let clock: ReturnType<typeof setInterval> | undefined
  let disposed = false
  type SaveRequest = { siteId: string; key: string; change: WebsiteChange }
  let pendingSave: SaveRequest | null = null
  const saveNeedsQuery = ref(false)
  const saveNotFound = ref(false)
  function discardSave() {
    pendingSave = null
    saveNeedsQuery.value = false
    saveNotFound.value = false
  }
  let pendingPreview: {
    siteId: string
    key: string
    command: WebsitePlanCommand
    draft: WebsiteDraft
  } | null = null
  const previewUncertain = ref(false)
  const accessDenied = ref(false)
  const administrator = computed(
    () =>
      !accessDenied.value &&
      authSession.authenticated.value &&
      authSession.user.value?.isAdministrator === true,
  )
  const canWrite = computed(
    () =>
      administrator.value &&
      runtime.value?.enabled === true &&
      !busy.value &&
      !loading.value &&
      !approval.value &&
      !previewUncertain.value,
  )
  const expired = computed(
    () =>
      !approval.value ||
      !Number.isFinite(Date.parse(approval.value.expiresAtUtc)) ||
      Date.parse(approval.value.expiresAtUtc) <= now.value,
  )
  const approvalRedirectMatches = computed(() => {
    const expected = approvalDraft.value?.routing.httpsRedirect
    return (
      (!expected || runtime.value?.supportsHttpsRedirect === true) &&
      sameRedirect(expected, approval.value?.httpsRedirect)
    )
  })
  const approvalLimitsMatch = computed(() => {
    const expected = approvalDraft.value?.routing.transferLimits
    return (
      (!expected || runtime.value?.supportsTransferLimits === true) &&
      sameTransferLimits(expected, approval.value?.transferLimits)
    )
  })
  const approvalTlsMatches = computed(() => {
    const expected = approvalDraft.value?.tls
    const actual = approval.value?.tls
    if (!expected) return !actual
    return (
      runtime.value?.supportsTls === true &&
      !!actual &&
      actual.certificateId === expected.certificateId &&
      actual.certificateVersion === expected.certificateVersion &&
      actual.publicSha256 === expected.publicSha256 &&
      actual.listeners.map(websiteListenerLabel).sort().join('|') ===
        expected.listeners.map(websiteListenerLabel).sort().join('|')
    )
  })
  const canConfirm = computed(
    () =>
      administrator.value &&
      runtime.value?.enabled === true &&
      !!approval.value &&
      registration.value === 'Preview' &&
      checked.value &&
      approvalTlsMatches.value &&
      approvalRedirectMatches.value &&
      approvalLimitsMatch.value &&
      !expired.value &&
      !busy.value,
  )

  function clearApproval() {
    approval.value = null
    approvalDraft.value = null
    pendingPreview = null
    previewUncertain.value = false
    checked.value = false
    registration.value = 'Preview'
    if (clock) clearInterval(clock)
    clock = undefined
  }
  function reset() {
    discardSave()
    generation++
    selection++
    if (timer) clearTimeout(timer)
    timer = undefined
    runtime.value = null
    runtimeError.value = ''
    runtimeTraceId.value = ''
    items.value = []
    nextAfter.value = null
    selected.value = null
    publication.value = null
    clearApproval()
    busy.value = false
    loading.value = false
    error.value = ''
    traceId.value = ''
    notice.value = ''
  }
  function live(current: number) {
    return !disposed && current === generation && administrator.value
  }
  function failure(reason: unknown) {
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      reset()
      accessDenied.value = true
    }
    error.value = reason instanceof Error ? reason.message : '网站请求失败'
    traceId.value = reason instanceof ApiError ? reason.problem.traceId || '' : ''
  }
  function clearError() {
    error.value = ''
    traceId.value = ''
  }

  async function load(more = false) {
    if (!administrator.value || busy.value || loading.value || (more && !nextAfter.value)) return
    const current = generation
    loading.value = true
    clearError()
    try {
      // A failed Agent must not hide durable drafts and publication history.
      const [firstPolicy, page] = await Promise.allSettled([
        websites.runtime(),
        websites.list(more ? nextAfter.value! : undefined),
      ])
      if (!live(current)) return
      let policy = firstPolicy
      // Only repeat the read. A draft or publication may already have been committed.
      if (
        page.status === 'fulfilled' &&
        firstPolicy.status === 'rejected' &&
        firstPolicy.reason instanceof ApiError &&
        firstPolicy.reason.status === 503 &&
        (firstPolicy.reason.retryAfterSeconds ?? 0) <= 1
      ) {
        runtime.value = null
        await new Promise((resolve) => setTimeout(resolve, 1000))
        if (!live(current)) return
        const [retry] = await Promise.allSettled([websites.runtime()])
        if (!live(current)) return
        policy = retry
      }
      runtimeTraceId.value = ''
      if (policy.status === 'fulfilled') {
        runtime.value = policy.value
        runtimeError.value = ''
      } else {
        runtime.value = null
        runtimeError.value = '网站运行环境暂不可用。仍可查询草稿和原任务。请稍后点“刷新列表”重试。'
        if (policy.reason instanceof ApiError && policy.reason.status === 503) {
          const id = policy.reason.problem.traceId
          if (typeof id === 'string' && /^[a-zA-Z0-9:._-]{1,128}$/.test(id))
            runtimeTraceId.value = id
        }
        if (policy.reason instanceof ApiError && [401, 403].includes(policy.reason.status)) {
          failure(policy.reason)
          return
        }
      }
      if (page.status === 'rejected') throw page.reason
      items.value = more
        ? [
            ...new Map(
              [...items.value, ...page.value.items].map((item) => [item.siteId, item]),
            ).values(),
          ]
        : page.value.items
      nextAfter.value = page.value.nextAfter
    } catch (reason) {
      if (live(current)) failure(reason)
    } finally {
      if (live(current)) loading.value = false
    }
  }

  async function open(siteId: string) {
    if (!administrator.value || busy.value || approval.value || previewUncertain.value) return
    const current = generation
    const ticket = ++selection
    if (timer) clearTimeout(timer)
    publication.value = null
    selected.value = null
    loading.value = true
    clearError()
    try {
      const value = await websites.get(siteId)
      if (!live(current) || ticket !== selection) return
      selected.value = value
      publication.value = value.activePublication ?? value.latestPublication
      schedule()
    } catch (reason) {
      if (live(current) && ticket === selection) failure(reason)
    } finally {
      if (live(current) && ticket === selection) loading.value = false
    }
  }

  async function save(siteId: string, change: WebsiteChange) {
    if (!canWrite.value || pendingSave) return false
    return submitSave({ siteId, key: createIdempotencyKey(), change: copy(change) })
  }

  async function submitSave(request: SaveRequest) {
    if (request.change.httpsRedirect && runtime.value?.supportsHttpsRedirect !== true) {
      error.value = '当前 Agent 不支持 HTTPS 跳转，请先升级。'
      return false
    }
    if (request.change.transferLimits && runtime.value?.supportsTransferLimits !== true) {
      error.value = '当前 Agent 不支持网站限速，请先升级。'
      return false
    }
    if (request.change.tls && runtime.value?.supportsTls !== true) {
      error.value = '当前运行环境不支持 HTTPS，请更新宿主组件后刷新。'
      return false
    }
    const current = generation
    busy.value = true
    clearError()
    notice.value = ''
    saveNotFound.value = false
    try {
      const result = await websites.save(request.siteId, request.key, copy(request.change))
      if (!live(current)) return false
      if (
        result.draft.siteId !== request.siteId ||
        !sameRedirect(request.change.httpsRedirect, result.draft.routing.httpsRedirect) ||
        !sameTransferLimits(request.change.transferLimits, result.draft.routing.transferLimits) ||
        result.draft.version !== request.change.expectedVersion + 1
      )
        throw new Error('返回的草稿与本次保存不符。')
      discardSave()
      notice.value = result.replayed
        ? `这次保存已生成草稿 v${result.draft.version}。`
        : '草稿已保存，尚未发布。'
      return true
    } catch (reason) {
      if (live(current)) {
        failure(reason)
        if (live(current)) {
          pendingSave = request
          saveNeedsQuery.value = true
        }
      }
      return false
    } finally {
      if (live(current)) busy.value = false
    }
  }

  async function querySave() {
    const request = pendingSave
    if (!request || !administrator.value || busy.value || loading.value) return false
    const current = generation
    busy.value = true
    saveNotFound.value = false
    clearError()
    try {
      const receipt = await websites.saveReceipt(request.siteId, request.key)
      if (!live(current) || request !== pendingSave) return false
      if (
        receipt.siteId !== request.siteId ||
        receipt.version !== request.change.expectedVersion + 1 ||
        !Number.isSafeInteger(receipt.version) ||
        !/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(receipt.revisionId) ||
        receipt.revisionId === '00000000-0000-0000-0000-000000000000'
      )
        throw new Error('保存记录与本次修改不符。')
      discardSave()
      notice.value = `这次修改已保存为草稿 v${receipt.version}。网站详情显示最新版本。`
      return true
    } catch (reason) {
      if (live(current) && request === pendingSave) {
        if (
          reason instanceof ApiError &&
          reason.status === 404 &&
          reason.problem.code === 'RESOURCE_NOT_FOUND'
        )
          saveNotFound.value = true
        else failure(reason)
      }
      return false
    } finally {
      if (live(current)) busy.value = false
    }
  }

  async function retrySave() {
    if (!canWrite.value || !saveNotFound.value || !pendingSave) return false
    return submitSave(pendingSave)
  }

  async function prepare(action: WebsitePlanCommand['action']) {
    if (
      !canWrite.value ||
      !selected.value ||
      selected.value.draft.state !== 'Draft' ||
      selected.value.hostBusy
    )
      return
    const value = selected.value
    if (
      (value.draft.routing.httpsRedirect || value.publishedDraft?.routing.httpsRedirect) &&
      runtime.value?.supportsHttpsRedirect !== true
    ) {
      error.value = '当前 Agent 不支持 HTTPS 跳转，请先升级。'
      return
    }
    if (
      (value.draft.routing.transferLimits || value.publishedDraft?.routing.transferLimits) &&
      runtime.value?.supportsTransferLimits !== true
    ) {
      error.value = '当前 Agent 不支持网站限速，请先升级。'
      return
    }
    if ((value.draft.tls || value.publishedDraft?.tls) && runtime.value?.supportsTls !== true) {
      error.value = '当前运行环境不支持 HTTPS 发布，请更新宿主组件后刷新。'
      return
    }
    pendingPreview = {
      siteId: value.draft.siteId,
      key: createIdempotencyKey(),
      draft: copy(
        action === 'Unpublish' && value.publishedDraft ? value.publishedDraft : value.draft,
      ),
      command: {
        draftVersion: value.draft.version,
        publishedVersion: value.publishedVersion,
        hostVersion: value.hostVersion,
        action,
      },
    }
    await recoverPreview()
  }
  async function deleteDraft() {
    if (
      !canWrite.value ||
      !selected.value ||
      selected.value.publishedDraft ||
      selected.value.hostBusy
    )
      return false
    const current = generation
    const draft = selected.value.draft
    busy.value = true
    clearError()
    try {
      await websites.deleteDraft(draft.siteId, createIdempotencyKey(), draft.version)
      if (!live(current)) return false
      selected.value = null
      publication.value = null
      notice.value = '未发布草稿已删除，内容文件和历史保留。'
      return true
    } catch (reason) {
      if (live(current)) failure(reason)
      return false
    } finally {
      if (live(current)) busy.value = false
    }
  }
  async function recoverPreview() {
    if (!administrator.value || busy.value || !pendingPreview || approval.value) return
    const frozen = pendingPreview
    const current = generation
    busy.value = true
    clearError()
    try {
      const value = await websites.prepare(frozen.siteId, frozen.key, frozen.command)
      if (!live(current)) return
      approval.value = value
      approvalDraft.value = frozen.draft
      // A replay can return a registered or expired approval, never a renewed one.
      registration.value =
        value.state === 'Ready'
          ? 'Preview'
          : value.state === 'Registered'
            ? 'Registered'
            : 'Expired'
      previewUncertain.value = false
      now.value = Date.now()
      clock = setInterval(() => {
        now.value = Date.now()
      }, 1000)
    } catch (reason) {
      if (live(current)) {
        previewUncertain.value = true
        failure(reason)
      }
    } finally {
      if (live(current)) busy.value = false
    }
  }
  function dismissPreview() {
    if (busy.value || !['Preview', 'Registered', 'Expired'].includes(registration.value)) return
    clearApproval()
  }
  async function confirm() {
    now.value = Date.now()
    if (!canConfirm.value || !approval.value) return
    const frozen = approval.value
    const current = generation
    busy.value = true
    registration.value = 'Submitting'
    clearError()
    try {
      const value = await websites.confirm(frozen)
      if (!live(current)) return
      publication.value = value
      if (selected.value) selected.value.hostBusy = true
      registration.value = 'Registered'
      checked.value = false
      schedule()
    } catch (reason) {
      if (live(current)) {
        registration.value = 'Uncertain'
        checked.value = false
        failure(reason)
      }
    } finally {
      if (live(current)) busy.value = false
    }
  }
  async function resolve() {
    if (!administrator.value || busy.value || !approval.value) return
    const frozen = approval.value
    const current = generation
    busy.value = true
    clearError()
    try {
      const value = await websites.resolve(frozen)
      if (!live(current)) return
      if (value.state === 'Registered' && value.publication) {
        publication.value = value.publication
        if (selected.value)
          selected.value.hostBusy = !['Applied', 'Restored', 'Cancelled'].includes(
            value.publication.state,
          )
        registration.value = 'Registered'
        schedule()
      } else registration.value = value.state === 'Expired' ? 'Expired' : 'Ready'
      checked.value = false
    } catch (reason) {
      if (live(current)) failure(reason)
    } finally {
      if (live(current)) busy.value = false
    }
  }
  function schedule() {
    if (timer) clearTimeout(timer)
    timer = undefined
    if (!disposed && publication.value && !websitePublicationTerminal(publication.value.state))
      timer = setTimeout(() => {
        void refreshPublication()
      }, 3000)
  }
  async function refreshPublication() {
    if (!administrator.value || !publication.value || busy.value) {
      schedule()
      return
    }
    const current = generation
    const id = publication.value.id
    try {
      const value = await websites.publication(id)
      if (!live(current) || publication.value?.id !== id) return
      if (value.version < publication.value.version) return
      publication.value = value
      if (
        websitePublicationTerminal(value.state) &&
        selected.value?.draft.siteId === value.siteId
      ) {
        const ticket = selection
        const status = await websites.get(value.siteId)
        if (live(current) && publication.value?.id === id && ticket === selection)
          selected.value = status
      }
      if (live(current)) schedule()
    } catch (reason) {
      // A failed read stops polling. The user can query this exact operation again.
      if (live(current) && publication.value?.id === id) failure(reason)
    }
  }
  async function cancelQueued() {
    if (!administrator.value || busy.value || publication.value?.state !== 'Queued') return
    const current = generation
    const frozen = { ...publication.value }
    busy.value = true
    clearError()
    try {
      const value = await websites.cancel(frozen)
      if (live(current)) {
        publication.value = value
        if (selected.value) selected.value.hostBusy = value.state !== 'Cancelled'
        schedule()
      }
    } catch (reason) {
      if (live(current)) failure(reason)
    } finally {
      if (live(current)) busy.value = false
    }
  }
  const stop = watch(
    () => [
      authSession.authenticated.value,
      authSession.user.value?.subject,
      authSession.user.value?.isAdministrator,
    ],
    () => {
      accessDenied.value = false
      reset()
      if (administrator.value) void load()
    },
    { immediate: true, flush: 'sync' },
  )
  onBeforeUnmount(() => {
    disposed = true
    stop()
    reset()
  })
  return {
    runtime,
    runtimeError,
    runtimeTraceId,
    items,
    nextAfter,
    selected,
    publication,
    approval,
    approvalDraft,
    registration,
    checked,
    busy,
    loading,
    error,
    traceId,
    notice,
    administrator,
    canWrite,
    expired,
    canConfirm,
    approvalTlsMatches,
    approvalRedirectMatches,
    approvalLimitsMatch,
    previewUncertain,
    load,
    open,
    save,
    saveNeedsQuery,
    saveNotFound,
    discardSave,
    querySave,
    retrySave,
    deleteDraft,
    prepare,
    recoverPreview,
    dismissPreview,
    confirm,
    resolve,
    refreshPublication,
    cancelQueued,
    reportFailure: failure,
  }
}
