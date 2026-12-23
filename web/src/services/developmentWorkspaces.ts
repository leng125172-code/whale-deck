import { sha256 } from '@noble/hashes/sha2.js'
import { bytesToHex } from '@noble/hashes/utils.js'
import { ApiError, apiRequest, apiUrl, toApiError } from './apiClient'

export const workspacePath = '/development/workspaces'
const endpoint = 'development/workspaces'
const reportLimit = 512 * 1024

export interface WorkspaceBudget {
  cpuMillis: number
  memoryMiB: number
  diskMiB: number
}
export interface RuntimePin {
  key: string
  version: string
  image: string
}
export interface Workspace {
  id: string
  slug: string
  ownerSubject: string
  storageRootId: string
  state: string
  version: number
  lifecycleState?: string
  lifecycleVersion?: number
  budget: WorkspaceBudget
  environment: { version: number; runtimes: RuntimePin[]; services?: RuntimePin[] }
  environmentSha256: string
  template?: WorkspaceTemplateReference
  ideOrigin?: string | null
  localIdeReady?: boolean
}
export interface WorkspaceLocalIdePairing {
  origin: string
  pairingCode: string
  expiresAtUtc: string
}
interface WorkspaceIdeLaunch {
  action: string
  handoff: string
  expiresAtUtc: string
}
export interface WorkspacePreview {
  service: string
  origin: string
  slot: number
  ready: boolean
}
export interface WorkspaceCatalog {
  runtimes: RuntimePin[]
  storageRootIds: string[]
  capacity: WorkspaceBudget
  templates?: WorkspaceTemplate[]
}
interface WorkspaceTemplateReference {
  key: string
  manifestSha256: string
}
interface WorkspaceTemplate extends WorkspaceTemplateReference {
  runtimes: RuntimePin[]
  services?: RuntimePin[]
  budget: WorkspaceBudget
}
export interface WorkspaceRegistration {
  slug: string
  storageRootId: string
  runtimes: string[]
  budget: WorkspaceBudget
  template?: WorkspaceTemplateReference
}

const templateLabels = new Map([
  ['dotnet', '.NET / C#'],
  ['dotnet-vue', 'C# + Vue'],
  ['node-vue', 'Node.js / Vue'],
  ['python', 'Python'],
])

export const workspaceTemplateLabel = (key: string) => templateLabels.get(key) ?? key
export const workspaceServiceLabel = (key: string) => (key === 'postgres' ? 'PostgreSQL' : key)
export interface StoragePlan {
  workspaceId: string
  storageRootId: string
  environmentSha256: string
  diskMiB: number
  planSha256: string
}
export interface LifecyclePlan {
  workspaceId: string
  action: 'stop' | 'resume'
  expectedVersion: number
  planSha256: string
  retainsData: boolean
  reservesBudget: boolean
  requiresIdle: boolean
  ideRunId?: string
}
export interface LifecycleOperation {
  operationId: string
  workspaceId: string
  action: 'stop' | 'resume'
  state: string
  phase: string
  code: string | null
  completedAtUtc: string | null
}
export interface LifecycleEntry {
  operationId: string
  action: 'stop' | 'resume'
  state: 'Queued' | 'Running' | 'Succeeded'
  createdAtUtc: string
  completedAtUtc: string | null
}
interface LifecycleHistory {
  workspaceId: string
  items: LifecycleEntry[]
  nextBefore: string | null
}
export interface RunInput {
  runtime: string
  task: string
}
export interface WorkspaceRunMilestone {
  sequence: number
  kind: string
  occurredAtUtc: string
}
export interface WorkspaceRun extends RunInput {
  runId: string
  workspaceId: string
  state: string
  phase: string
  createdAtUtc: string
  completedAtUtc: string | null
  cancellationRequested: boolean
  errorCode: string | null
  hostStatus: string | null
  reportStatus: string | null
  exitCode?: number | null
  activity?: {
    items: WorkspaceRunMilestone[]
    nextAfter?: number | null
    isSettled: boolean
  } | null
}
export interface Page<T> {
  items: T[]
  nextAfter: string | null
}
interface CoverageMetric {
  covered: number
  total: number
}
export interface WorkspaceResourceTimeline {
  points: { elapsedMs: number; cpuUsageUsec: number; memoryCurrentBytes: number }[]
  limited: boolean
}
export interface WorkspaceOutputEvent {
  sequence: number
  elapsedMs: number
  stream: 'stdout' | 'stderr'
  kind: string
  code?: string | null
  count?: number | null
}
export interface WorkspaceOutputLog {
  items: WorkspaceOutputEvent[]
  limited: boolean
}
export interface WorkspaceRunResources {
  state: 'Pending' | 'Live' | 'Ended' | 'Unavailable'
  timeline?: WorkspaceResourceTimeline | null
  output?: WorkspaceOutputLog | null
}
export interface WorkspacePipelineStep extends RunInput {
  key: string
  dependsOn: string[]
}
export interface WorkspacePipeline {
  pipelineId: string
  workspaceId: string
  state: string
  cancellationRequested: boolean
  createdAtUtc: string
  completedAtUtc: string | null
  isolatedParallel?: boolean
  steps: Array<
    WorkspacePipelineStep & {
      state: string
      skipReason: string | null
      runId: string | null
      startedAtUtc: string | null
      completedAtUtc: string | null
      exitCode: number | null
    }
  >
}
export interface RunReport {
  workspaceId: string
  runId: string
  outcome: string
  exitCode: number | null
  finalizedAtUtc: string
  retainUntilUtc: string
  source: {
    fingerprint: string | null
    gitCommit: string | null
    dirty?: boolean | null
    changedDuringRun?: boolean | null
    dependencyLocks?: { files: { file: string; sha256: string }[]; limited: boolean }
  }
  environment: {
    digest: string
    version: number
    tools?: { name: string; version: string; imageDigest?: string }[]
  }
  reproduction?: {
    runtime: string
    task: string
    script: string
    cpuMillis: number
    memoryMiB: number
    deadlineSeconds: number
  }
  diagnostics?: {
    observations: {
      outputBytes: number
      scannedBytes: number
      scanLimitBytes: number
      scanLimited: boolean
      untrustedErrorCodes: string[]
      errorCodesLimited: boolean
      untrustedCategories: string[]
      resourceSamples: number
      resourceMaxima: Record<string, number>
      resourceTimeline?: WorkspaceResourceTimeline
      locations?: {
        items: { file: string; line: number; column: number; code: string }[]
        limited: boolean
      }
      stackFrames?: {
        items: { file: string; line: number; column?: number }[]
        limited: boolean
      }
    } | null
  }
  steps: {
    stepId: string
    key: string
    outcome: string
    exitCode: number | null
    tests: {
      artifactId: string
      format: string
      integrity: string
      collection?: string
      result: {
        state: string
        counts: { passed: number; failed: number; errors: number; skipped: number } | null
        coverage?: { lines: CoverageMetric; branches: CoverageMetric | null }
      } | null
    }[]
  }[]
}

const scope = (id: string) => `${endpoint}/${encodeURIComponent(id)}`
const runScope = (id: string, runId: string) => `${scope(id)}/runs/${encodeURIComponent(runId)}`
const pageQuery = (after?: string) =>
  after ? `?take=20&after=${encodeURIComponent(after)}` : '?take=20'
const post = (signal: AbortSignal, body?: object, key?: string): RequestInit => ({
  method: 'POST',
  signal,
  body: body ? JSON.stringify(body) : undefined,
  headers: key ? { 'Idempotency-Key': key } : undefined,
})

export const developmentWorkspaces = {
  catalog: (signal: AbortSignal) => apiRequest<WorkspaceCatalog>(`${endpoint}/catalog`, { signal }),
  list: (signal: AbortSignal, after?: string) =>
    apiRequest<Page<Workspace>>(endpoint + pageQuery(after), { signal }),
  get: (id: string, signal: AbortSignal) =>
    apiRequest<Workspace>(scope(id), { signal }, async (response) => ({
      ...((await response.json()) as Workspace),
      ideOrigin: response.headers.get('X-Workspace-Ide-Origin'),
      localIdeReady: response.headers.get('X-Workspace-Local-Ide') === 'ready',
    })),
  launchIde: (id: string, signal: AbortSignal) =>
    apiRequest<WorkspaceIdeLaunch>(`${scope(id)}/ide/launch`, post(signal)),
  pairLocalIde: (id: string, challenge: string, signal: AbortSignal) =>
    apiRequest<WorkspaceLocalIdePairing>(
      `${scope(id)}/local-ide/pair`,
      post(signal, { challenge }),
    ),
  previews: (id: string, signal: AbortSignal) =>
    apiRequest<WorkspacePreview[]>(`${scope(id)}/previews`, { signal }),
  launchPreview: (id: string, service: string, signal: AbortSignal) =>
    apiRequest<WorkspaceIdeLaunch>(
      `${scope(id)}/previews/${encodeURIComponent(service)}/launch`,
      post(signal),
    ),
  register: (input: WorkspaceRegistration, key: string, signal: AbortSignal) =>
    apiRequest<{ workspace: Workspace; replayed: boolean }>(endpoint, post(signal, input, key)),
  plan: (id: string, signal: AbortSignal) =>
    apiRequest<StoragePlan>(`${scope(id)}/storage-plan`, { signal }),
  allocate: (id: string, planSha256: string, signal: AbortSignal) =>
    apiRequest<Workspace>(`${scope(id)}/storage-allocation`, post(signal, { planSha256 })),
  preflight: (id: string, signal: AbortSignal) =>
    apiRequest<{ workspaceId: string; workspaceVersion: number; environmentSha256: string }>(
      `${scope(id)}/runner-preflight`,
      post(signal),
    ),
  lifecyclePlan: (id: string, action: 'stop' | 'resume', signal: AbortSignal) =>
    apiRequest<LifecyclePlan>(`${scope(id)}/lifecycle/plan?action=${action}`, { signal }),
  lifecycleHistory: (id: string, before: string | null, signal: AbortSignal) =>
    apiRequest<LifecycleHistory>(
      `${scope(id)}/lifecycle/history?take=10` +
        (before ? '&before=' + encodeURIComponent(before) : ''),
      { signal },
    ),
  lifecycleCurrent: (id: string, signal: AbortSignal) =>
    apiRequest<LifecycleOperation | null>(`${scope(id)}/lifecycle`, { signal }),
  lifecycleGet: (id: string, operationId: string, signal: AbortSignal) =>
    apiRequest<LifecycleOperation>(`${scope(id)}/lifecycle/${encodeURIComponent(operationId)}`, {
      signal,
    }),
  lifecycleApply: (id: string, plan: LifecyclePlan, key: string, signal: AbortSignal) =>
    apiRequest<LifecycleOperation>(
      `${scope(id)}/lifecycle`,
      post(signal, { action: plan.action, planSha256: plan.planSha256 }, key),
    ),
  lifecycleAuthorize: (id: string, operationId: string, signal: AbortSignal) =>
    apiRequest<LifecycleOperation>(
      `${scope(id)}/lifecycle/${encodeURIComponent(operationId)}/authorize`,
      post(signal),
    ),
  listRuns: (id: string, signal: AbortSignal, after?: string) =>
    apiRequest<Page<WorkspaceRun>>(`${scope(id)}/runs` + pageQuery(after), { signal }),
  run: (id: string, runId: string, signal: AbortSignal) =>
    apiRequest<WorkspaceRun>(runScope(id, runId), { signal }),
  liveResources: (id: string, runId: string, signal: AbortSignal) =>
    apiRequest<WorkspaceRunResources>(`${runScope(id, runId)}/resources`, { signal }),
  pipeline: (id: string, pipelineId: string, signal: AbortSignal) =>
    apiRequest<WorkspacePipeline>(`${scope(id)}/pipelines/${encodeURIComponent(pipelineId)}`, {
      signal,
    }),
  listPipelines: (id: string, signal: AbortSignal) =>
    apiRequest<WorkspacePipeline[]>(`${scope(id)}/pipelines`, { signal }),
  queuePipeline: (
    id: string,
    steps: WorkspacePipelineStep[],
    isolatedParallel: boolean,
    key: string,
    signal: AbortSignal,
  ) =>
    apiRequest<WorkspacePipeline>(
      `${scope(id)}/pipelines`,
      post(signal, isolatedParallel ? { steps, isolatedParallel } : { steps }, key),
    ),
  cancelPipeline: (id: string, pipelineId: string, signal: AbortSignal) =>
    apiRequest<WorkspacePipeline>(
      `${scope(id)}/pipelines/${encodeURIComponent(pipelineId)}/cancel`,
      post(signal),
    ),
  queue: (id: string, input: RunInput, key: string, signal: AbortSignal) =>
    apiRequest<WorkspaceRun>(`${scope(id)}/runs`, post(signal, input, key)),
  cancel: (id: string, runId: string, signal: AbortSignal) =>
    apiRequest<WorkspaceRun>(`${runScope(id, runId)}/cancel`, post(signal)),
}

export function redeemWorkspaceSession(
  launch: WorkspaceIdeLaunch,
  registeredOrigin: string,
  label = 'IDE',
) {
  const invalid = `${label} 启动地址已变更或票据已过期，请刷新后重新打开。`
  let action: URL
  try {
    action = new URL(launch.action)
  } catch {
    throw new ApiError(invalid, 422, {})
  }
  if (
    action.protocol !== 'https:' ||
    action.origin !== registeredOrigin ||
    action.hostname === window.location.hostname ||
    action.username ||
    action.password ||
    action.pathname !== '/.well-known/whaledeck/workspace-session' ||
    action.search ||
    action.hash ||
    typeof launch.handoff !== 'string' ||
    launch.handoff.length === 0 ||
    launch.handoff.length > 4096 ||
    !(Date.parse(launch.expiresAtUtc) > Date.now())
  )
    throw new ApiError(invalid, 422, {})

  const form = document.createElement('form')
  form.method = 'POST'
  form.action = action.href
  const handoff = document.createElement('input')
  handoff.type = 'hidden'
  handoff.name = 'handoff'
  handoff.value = launch.handoff
  form.append(handoff)
  document.body.append(form)
  try {
    form.submit()
  } finally {
    form.remove()
  }
}

export type RunReportFormat = 'json' | 'markdown' | 'diagnostics'

export async function readRunReport(
  id: string,
  runId: string,
  format: RunReportFormat,
  signal: AbortSignal,
) {
  const response = await fetch(apiUrl(`${runScope(id, runId)}/report/${format}`), {
    credentials: 'include',
    signal: AbortSignal.any([signal, AbortSignal.timeout(15_000)]),
    cache: 'no-store',
  })
  if (!response.ok) throw await toApiError(response)
  const digest = response.headers.get('X-Content-SHA256') ?? ''
  const reader = response.body?.getReader()
  if (!reader || !/^[a-f0-9]{64}$/.test(digest)) throw new Error('报告完整性核验失败。')
  const chunks: Uint8Array[] = []
  const limit = format === 'diagnostics' ? 2 * reportLimit + 4 * 1024 : reportLimit
  let length = 0
  try {
    while (true) {
      const chunk = await reader.read()
      if (chunk.done) break
      length += chunk.value.length
      if (length > limit) throw new Error('报告超过下载上限。')
      chunks.push(chunk.value)
    }
  } finally {
    await reader.cancel().catch(() => undefined)
  }
  const bytes = new Uint8Array(length)
  let offset = 0
  for (const chunk of chunks) {
    bytes.set(chunk, offset)
    offset += chunk.length
  }
  if (!length || bytesToHex(sha256(bytes)) !== digest) throw new Error('报告完整性核验失败。')
  return { bytes, digest }
}

export function workspaceError(error: unknown) {
  if (error instanceof ApiError) {
    if (error.problem.code === 'WORKSPACE_PIPELINE_GRAPH_INVALID')
      return '步骤或前置依赖无效。请检查循环依赖、重复步骤和缺失的步骤。'
    if (error.problem.code === 'WORKSPACE_PIPELINE_ALREADY_PENDING')
      return '这个空间已有流水线在执行，请等待完成或取消后再提交。'
    if (error.problem.code === 'WORKSPACE_RUN_AGENT_POSTGRES_REQUIRED')
      return '当前 Agent 尚未启用此模板需要的 PostgreSQL 测试服务。'
    if (error.problem.code === 'WORKSPACE_PIPELINE_PARALLEL_UNAVAILABLE')
      return '当前 Agent 暂不支持隔离并行，可取消勾选后提交串行流水线。'
    if (error.problem.code === 'WORKSPACE_PIPELINE_KEY_CONFLICT')
      return '这个提交键已关联另一份请求。请刷新流水线列表后重新提交。'
    if (error.problem.code === 'WORKSPACE_TEMPLATE_CHANGED')
      return '模板、固定镜像或预算已变化，请重新选择模板并核对版本。'
    if (error.problem.code === 'WORKSPACE_ARCHIVE_NOT_SETTLED')
      return '归档尚未取得原执行结束确认。请先完成或取消归档，再恢复空间。'
    if (error.problem.code === 'WORKSPACE_LIFECYCLE_NOT_IDLE')
      return '空间还有运行、导入或报告处理。请先完成或取消任务，再核对停用计划。'
    if (error.problem.code === 'WORKSPACE_LIFECYCLE_GIT_DRAINING')
      return '刚取消的 Git 获取仍在确认资源收尾，请稍后重新核对停用计划。'
    if (error.problem.code === 'WORKSPACE_LIFECYCLE_INACTIVE')
      return '空间已停用或正在切换状态。恢复后才能提交新任务和源码导入。'
    if (error.status === 403) return '当前账号没有这项开发空间权限，或权限已撤销。'
    if (error.status === 404) return '记录不存在、已到期或当前账号不可见。'
    if (error.status === 409)
      return error.problem.code
        ? `当前状态不允许该操作（${error.problem.code}）。请刷新并核对状态。`
        : '当前状态不允许该操作。请刷新并核对状态。'
    if (error.status < 500) return error.message
  }
  return '未能确认服务器结果。请检查连接后刷新，或用原提交重试。'
}
