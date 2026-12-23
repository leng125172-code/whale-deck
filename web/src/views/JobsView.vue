<script setup lang="ts">
import {
  acknowledgeCancellation,
  mergeJobRead,
  requestJobCancellation,
  terminalStates,
} from '@/services/jobCancellation'
import { computed, inject, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { routeLocationKey } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { apiRequest, apiUrl, createIdempotencyKey } from '@/services/apiClient'
import { stageSecret, subscribeToJob, type OperationPlan } from '@/services/operations'
import ContainerRecycleJobResult from '@/components/containers/ContainerRecycleJobResult.vue'
import ContainerRecycleRestoreJobResult from '@/components/containers/ContainerRecycleRestoreJobResult.vue'
import ContainerRecyclePurgeJobResult from '@/components/containers/ContainerRecyclePurgeJobResult.vue'
import ContainerRecycleArchiveJobResult from '@/components/containers/ContainerRecycleArchiveJobResult.vue'
import ContainerRecycleArchiveRetirementJobResult from '@/components/containers/ContainerRecycleArchiveRetirementJobResult.vue'
import { retirementJob } from '@/services/containerRecycleArchiveRetirements'
import { validDirectoryId } from '@/services/containerDirectories'
import ContainerAclJobResult from '@/components/containers/ContainerAclJobResult.vue'
import ContainerRecursiveAclRestoreJobResult from '@/components/containers/ContainerRecursiveAclRestoreJobResult.vue'
import { readAclJobResult } from '@/services/containerAclJobResults'
import { readRecyclePurgeJobResult } from '@/services/containerRecyclePurgeJobResults'
import { readRecycleArchiveJobResult } from '@/services/containerRecycleArchiveJobResults'
import { trialReport, trialType } from '@/services/applicationRestoreTrial'
import type { Job, JobEvent } from '@/services/contracts'

const route = inject(routeLocationKey, null)
const jobs = ref<Job[]>([])
const loading = ref(false)
const selected = ref<Job | null>(null)
function phaseLabel(jobType: string, phase: string) {
  if (jobType !== 'containers.image-build') return phase
  if (!phase.startsWith('BuildStep:')) return phase
  const match =
    /^BuildStep:(COPY|RUN|FROM|WORKDIR|USER|ENV|LABEL|EXPOSE|CMD|ENTRYPOINT):([1-9]\d{0,4})\/([1-9]\d{0,4})$/.exec(
      phase,
    )
  if (!match || Number(match[2]) > Number(match[3])) return '构建镜像'
  return '当前阶段第 ' + match[2] + '/' + match[3] + ' 步 · ' + match[1]
}

const imageWrite = computed(() => {
  const job = selected.value
  const build = job?.jobType === 'containers.image-build'
  const pull = job?.jobType === 'containers.pull'
  const tag = job?.jobType === 'containers.image-tag'
  if (
    !job ||
    (!build && !tag && !pull && job.jobType !== 'containers.image-push') ||
    job.state !== 'Succeeded' ||
    !job.resultJson
  )
    return null
  try {
    const value = JSON.parse(job.resultJson)
    const validDigest = (s: unknown) => typeof s === 'string' && /^sha256:[a-f0-9]{64}$/.test(s)
    if (
      Object.keys(value).length !== (tag || pull ? 2 : 3) ||
      !validDigest(value.imageId) ||
      (!tag &&
        !pull &&
        !(build
          ? typeof value.contextSha256 === 'string' && /^[a-f0-9]{64}$/.test(value.contextSha256)
          : validDigest(value.digest))) ||
      typeof value.target !== 'string' ||
      (pull
        ? value.target.length > 255 ||
          value.target.includes('..') ||
          !/^[a-z0-9][a-z0-9._/-]*(?::[\w][\w.-]{0,127})?(?:@sha256:[a-f0-9]{64})?$/.test(
            value.target,
          )
        : !/^[a-z0-9./:_-]+:[\w.-]+$/.test(value.target))
    )
      return null
    return {
      build,
      label: pull ? '已拉取' : tag ? '已添加本地标签' : build ? '已构建' : '已推送',
      target: value.target,
      digest: pull || tag ? null : build ? value.contextSha256 : value.digest,
      imageId: value.imageId,
    }
  } catch {
    return null
  }
})
const removedImages = computed<string[] | null>(() => {
  const job = selected.value
  if (
    job?.jobType !== 'containers.prune' ||
    !['Succeeded', 'Failed'].includes(job.state) ||
    !job.resultJson
  )
    return null
  try {
    const result = JSON.parse(job.resultJson)
    const ids: unknown = result.removed
    if (
      Object.keys(result).length !== 1 ||
      !Array.isArray(ids) ||
      new Set(ids).size !== ids.length ||
      !ids.every((id) => typeof id === 'string' && /^sha256:[a-f0-9]{64}$/.test(id))
    )
      return null
    return ids
  } catch {
    return null
  }
})
const events = ref<JobEvent[]>([])
const streamNotice = ref('')
const eventsTruncated = ref(false)
const eventsExpanded = ref(false)
const drawerVisible = ref(false)
const eventPreviewCount = 3
const olderEventCount = computed(() => Math.max(0, events.value.length - eventPreviewCount))
const visibleEvents = computed(() =>
  eventsExpanded.value ? events.value : events.value.slice(-eventPreviewCount),
)
let timer: number | undefined
let unsubscribe: (() => void) | undefined
let openVersion = 0
const aclTask = computed(
  () =>
    !!selected.value &&
    ['containers.files.acl', 'containers.files.acl-plan'].includes(selected.value.jobType),
)
const recursiveAclTask = computed(
  () =>
    !!selected.value &&
    [
      'containers.files.recursive-acl',
      'containers.files.recursive-acl-plan',
      'containers.files.recycle-restore',
      'containers.files.recycle-restore-plan',
      'containers.files.recycle-purge',
      'containers.files.recycle-purge-plan',
      'containers.files.recycle-archive',
      'containers.files.recycle-archive-plan',
      'containers.files.recycle',
      'containers.files.recycle-plan',
      'containers.files.recursive-acl-restore',
      'containers.files.recursive-acl-restore-plan',
    ].includes(selected.value.jobType),
)
const recursiveAclNotice = computed(
  () => !!selected.value && selected.value.jobType.startsWith('containers.files.recursive-acl'),
)
const recycleNotice = computed(
  () => !!selected.value && selected.value.jobType.startsWith('containers.files.recycle'),
)
const workspaceNotices = new Map([
  ['development.workspace.lifecycle', '请在开发空间页面查看启停状态或重新授权继续。'],
  ['development.workspace.run', '请在开发空间的运行记录中查看任务，或从空间内重新运行。'],
  ['development.workspace.pipeline', '打开流水线可查看各步骤，或取消未完成的任务。'],
  ['development.workspace.archive', '请在开发空间的归档页面查看进度、取消归档或重新提交。'],
])
const workspaceNotice = computed(() => workspaceNotices.get(selected.value?.jobType ?? ''))
const workspaceIdPattern = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/
function validWorkspaceKey(value?: string): value is string {
  return (
    typeof value === 'string' &&
    workspaceIdPattern.test(value) &&
    value !== '00000000-0000-0000-0000-000000000000'
  )
}
const workspaceLink = computed(() => {
  const job = selected.value
  const root = '/development/workspaces'
  if (!job || !validWorkspaceKey(job.workspaceId)) return { href: root, text: '打开开发空间' }
  const path = root + '/' + job.workspaceId
  if (job.jobType === 'development.workspace.pipeline' && validWorkspaceKey(job.id))
    return { href: path + '/pipelines/' + job.id, text: '查看本次流水线' }
  if (job.jobType === 'development.workspace.run' && validWorkspaceKey(job.id))
    return { href: path + '/runs/' + job.id, text: '查看本次运行' }
  if (
    job.jobType === 'development.workspace.pipeline' ||
    job.jobType === 'development.workspace.run'
  )
    return { href: path + '/runs', text: '打开空间运行页' }
  return { href: path + '/environment', text: '打开空间环境' }
})
const cancelPending = ref(false)
const canCancel = computed(
  () =>
    selected.value &&
    !selected.value.jobType.startsWith('websites.') &&
    !workspaceNotice.value &&
    selected.value.state !== 'CancelRequested' &&
    !terminalStates.has(selected.value.state) &&
    !(
      recursiveAclTask.value &&
      [
        'AwaitingContainerRecursiveAclResolution',
        'AwaitingContainerRecursiveAclReceipt',
        'AwaitingContainerRecyclePurgeReceipt',
        'AwaitingContainerRecycleArchiveReceipt',
        'AwaitingContainerRecursiveAclRestoreResolution',
        'AwaitingContainerRecursiveAclRestoreReceipt',
      ].includes(selected.value.phase)
    ) &&
    !(
      selected.value.jobType === 'containers.files.recycle-purge' &&
      (selected.value.phase === 'AwaitingContainerRecyclePurgeReceipt' ||
        readRecyclePurgeJobResult(
          selected.value.resultJson,
          selected.value.id,
          selected.value.jobType,
          selected.value.state,
        )?.state === 'Unknown')
    ) &&
    !retirementJob(selected.value.jobType) &&
    !(
      selected.value.jobType === 'containers.files.recycle-archive' &&
      (selected.value.phase === 'AwaitingContainerRecycleArchiveReceipt' ||
        readRecycleArchiveJobResult(
          selected.value.resultJson,
          selected.value.id,
          selected.value.jobType,
          selected.value.state,
        )?.state === 'Unknown')
    ) &&
    !(
      aclTask.value &&
      (selected.value.phase === 'AwaitingContainerAclReceipt' ||
        readAclJobResult(selected.value.resultJson, selected.value.jobType, selected.value.state)
          ?.state === 'Unknown')
    ),
)
const byteUpload = computed(
  () =>
    !!selected.value &&
    [
      'files.upload',
      'containers.files.upload',
      'containers.files.restore',
      'containers.files.mkdir',
    ].includes(selected.value.jobType),
)
const canRetry = computed(
  () =>
    selected.value &&
    !selected.value.jobType.startsWith('websites.') &&
    !workspaceNotice.value &&
    !byteUpload.value &&
    !aclTask.value &&
    !recursiveAclTask.value &&
    !retirementJob(selected.value.jobType) &&
    ['Failed', 'Canceled', 'RolledBack'].includes(selected.value.state),
)
interface RetryContext {
  jobId: string
  jobType: string
  resourceId: string | null
  requiresInput: boolean
  inputKind: string | null
}
const retryContext = ref<RetryContext | null>(null)
const retryVisible = ref(false)
const retryBusy = ref(false)
const retryInput = ref('')
const retryInputTicket = ref<string | null>(null)
const retryPlan = ref<{ context: RetryContext; plan: OperationPlan | null } | null>(null)
const retryKey = ref('')
const retryError = ref('')
const diagnosticBundleId = computed(() => {
  if (selected.value?.jobType !== 'platform.diagnostic-bundle' || !selected.value.resultJson)
    return ''
  try {
    const value = JSON.parse(selected.value.resultJson) as { bundleId?: unknown }
    return typeof value.bundleId === 'string' && /^[a-f0-9]{32}$/.test(value.bundleId)
      ? value.bundleId
      : ''
  } catch {
    return ''
  }
})
const releaseScanReport = computed(() => {
  if (
    selected.value?.jobType !== 'release-audit.scan' ||
    selected.value.state !== 'Succeeded' ||
    !selected.value.resultJson
  )
    return ''
  try {
    const result = JSON.parse(selected.value.resultJson) as { reportSha256?: unknown }
    return typeof result.reportSha256 === 'string' && /^[a-f0-9]{64}$/.test(result.reportSha256)
      ? result.reportSha256
      : ''
  } catch {
    return ''
  }
})
const releaseScanFailure = computed(() => {
  if (selected.value?.jobType !== 'release-audit.scan') return ''
  switch (selected.value.errorCode) {
    case 'RELEASE_SCAN_DATABASE_STALE':
      return '漏洞库已超过五天。更新宿主机暂存的漏洞库后重试。'
    case 'RELEASE_SCAN_DATABASE_INVALID':
      return '无法验证暂存的漏洞库。检查其来源和格式后重试。'
    case 'RELEASE_SCAN_EXCEPTION_INVALID':
      return '发布包的漏洞例外规则无效。检查暂存的规则后重试。'
    default:
      return ''
  }
})

function stateType(state: string) {
  if (state === 'Succeeded') return 'success'
  if (state === 'Failed') return 'danger'
  if (state === 'Canceled' || state === 'RolledBack') return 'warning'
  return 'primary'
}

async function load() {
  loading.value = true
  const selectedId = selected.value?.id
  const version = openVersion
  try {
    const result = await apiRequest<Job[]>('jobs?take=100')
    const previous = new Map(jobs.value.map((job) => [job.id, job]))
    jobs.value = result.map((job) => mergeJobRead(previous.get(job.id), job))
    if (selectedId && selected.value?.id === selectedId && version === openVersion) {
      const detail =
        jobs.value.find((item) => item.id === selectedId) ??
        (await apiRequest<Job>(`jobs/${selectedId}`))
      if (selected.value?.id === selectedId && version === openVersion)
        selected.value = mergeJobRead(selected.value, detail)
    }
  } finally {
    loading.value = false
  }
}

function openJob(job: Job) {
  return openJobById(job.id)
}

async function openJobById(id: string) {
  const version = ++openVersion
  unsubscribe?.()
  events.value = []
  eventsExpanded.value = false
  streamNotice.value = ''
  eventsTruncated.value = false
  const detail = await apiRequest<Job>(`jobs/${id}`)
  if (version !== openVersion) return
  selected.value = mergeJobRead(
    jobs.value.find((job) => job.id === id),
    detail,
  )
  drawerVisible.value = true
  unsubscribe = subscribeToJob(id, {
    progress(event) {
      if (version !== openVersion || !drawerVisible.value) return
      streamNotice.value = ''
      events.value.push(event)
      if (events.value.length > 500) {
        eventsTruncated.value = true
        events.value = events.value.slice(-500)
      }
      if (selected.value) {
        if (terminalStates.has(selected.value.state)) return
        if (selected.value.state === 'CancelRequested' && !terminalStates.has(event.state)) return
        selected.value.state = event.state
        selected.value.phase = event.phase
        selected.value.progressPercent = event.progressPercent
      }
      if (
        terminalStates.has(event.state) ||
        (event.phase === 'Unknown' && selected.value && retirementJob(selected.value.jobType))
      )
        void load().catch(() => {})
    },
    error: () => {
      if (version !== openVersion || !drawerVisible.value) return
      streamNotice.value = '事件连接中断，请刷新或重新打开详情核对状态。'
      void load().catch(() => {})
    },
  })
}

watch(drawerVisible, (visible) => {
  if (!visible) {
    openVersion++
    unsubscribe?.()
  }
})

async function cancelJob() {
  if (!selected.value || !canCancel.value || cancelPending.value) return
  const id = selected.value.id
  const version = openVersion
  cancelPending.value = true
  try {
    await ElMessageBox.confirm('主机可能需要一些时间清理临时文件。', '取消任务', {
      type: 'warning',
      confirmButtonText: '请求取消',
      cancelButtonText: '继续执行',
    })
    if (
      version !== openVersion ||
      !drawerVisible.value ||
      selected.value?.id !== id ||
      !canCancel.value
    )
      return
    try {
      await requestJobCancellation(id)
      const row = jobs.value.find((job) => job.id === id)
      if (row) acknowledgeCancellation(row)
      if (version === openVersion && selected.value?.id === id)
        acknowledgeCancellation(selected.value)
      ElMessage.success('已提交取消请求')
    } catch {
      ElMessage.warning('未能确认取消请求，请核对最新任务状态。')
    }
    await load().catch(() => ElMessage.warning('任务状态刷新失败，请稍后重试。'))
  } catch (reason) {
    if (reason !== 'cancel' && reason !== 'close') throw reason
  } finally {
    cancelPending.value = false
  }
}

async function openRetry() {
  if (!selected.value || !canRetry.value) return
  try {
    retryContext.value = await apiRequest<RetryContext>(`jobs/${selected.value.id}/retry-context`)
    retryInput.value = ''
    retryInputTicket.value = null
    retryPlan.value = null
    retryError.value = ''
    retryKey.value = createIdempotencyKey()
    retryVisible.value = true
  } catch {
    ElMessage.error('当前任务无法重试，请检查任务状态后刷新')
  }
}

async function previewRetry() {
  if (!retryContext.value) return
  retryBusy.value = true
  retryError.value = ''
  try {
    if (retryContext.value.requiresInput) {
      if (!retryInput.value) {
        ElMessage.warning('请重新输入本次操作所需的凭据或环境变量')
        return
      }
      const assignments =
        retryContext.value.inputKind === 'environment' &&
        ['applications.install', 'containers.create'].includes(retryContext.value.jobType)
      const ticket = assignments
        ? await stageSecret(retryInput.value, 'environment')
        : await stageSecret(retryInput.value)
      retryInputTicket.value = ticket.token
      retryInput.value = ''
    }
    retryPlan.value = await apiRequest<{ context: RetryContext; plan: OperationPlan | null }>(
      `jobs/${retryContext.value.jobId}/retry/plan`,
      { method: 'POST', body: JSON.stringify({ inputTicket: retryInputTicket.value }) },
    )
  } catch {
    retryError.value = '预检未通过，请检查目标资源及操作条件后重新预检。'
    retryInputTicket.value = null
  } finally {
    retryBusy.value = false
  }
}

async function submitRetry() {
  if (!retryContext.value || !retryPlan.value) return
  retryBusy.value = true
  retryError.value = ''
  try {
    const job = await apiRequest<Job>(`jobs/${retryContext.value.jobId}/retry`, {
      method: 'POST',
      headers: { 'Idempotency-Key': retryKey.value },
      body: JSON.stringify({
        idempotencyKey: retryKey.value,
        inputTicket: retryInputTicket.value,
        planHash: retryPlan.value.plan?.planHash ?? null,
        confirmed: true,
      }),
    })
    retryVisible.value = false
    retryInputTicket.value = null
    ElMessage.success('已创建重试任务，原任务记录已保留')
    await load()
    await openJob(job)
  } catch {
    retryError.value = '提交失败，请检查资源状态。若计划或凭据已过期，请重新预检。'
    retryPlan.value = null
  } finally {
    retryBusy.value = false
  }
}

function clearRetryInput() {
  retryInput.value = ''
  retryInputTicket.value = null
}

function downloadDiagnosticBundle() {
  if (!diagnosticBundleId.value) return
  const anchor = document.createElement('a')
  anchor.href = apiUrl(`platform/diagnostics/${diagnosticBundleId.value}`)
  anchor.download = `whaledeck-diagnostics-${diagnosticBundleId.value}.tar.gz`
  document.body.appendChild(anchor)
  anchor.click()
  anchor.remove()
}

watch(
  () => route?.query.jobId,
  (id) => {
    if (typeof id === 'string' && validDirectoryId(id))
      void openJobById(id).catch(() => ElMessage.warning('任务暂时无法查询'))
  },
  { immediate: true },
)

onMounted(() => {
  void load()
  timer = window.setInterval(load, 6000)
})
onBeforeUnmount(() => {
  openVersion++
  window.clearInterval(timer)
  unsubscribe?.()
})
</script>

<template>
  <div class="jobs-page">
    <header class="page-heading">
      <div>
        <span class="panel__eyebrow">OPERATIONS</span>
        <h1>任务中心</h1>
        <p>点开任务查看进度和结果。失败后可以重新检查再试。</p>
      </div>
      <el-button :loading="loading" @click="load">刷新</el-button>
    </header>
    <section class="panel" v-loading="loading">
      <el-table :data="jobs" row-key="id" empty-text="暂无任务" @row-click="openJob">
        <el-table-column prop="jobType" label="任务" min-width="210"
          ><template #default="scope">{{
            scope.row.jobType === trialType ? '应用备份试恢复' : scope.row.jobType
          }}</template></el-table-column
        >
        <el-table-column label="状态" width="130"
          ><template #default="scope"
            ><el-tag :type="stateType(scope.row.state)" effect="light">{{
              scope.row.state === 'CancelRequested' ? '正在取消' : scope.row.state
            }}</el-tag></template
          ></el-table-column
        >
        <el-table-column label="阶段" min-width="180">
          <template #default="{ row }">{{ phaseLabel(row.jobType, row.phase) }}</template>
        </el-table-column>
        <el-table-column label="进度" width="180"
          ><template #default="scope"
            ><el-progress
              v-if="typeof scope.row.progressPercent === 'number'"
              :percentage="scope.row.progressPercent"
              :status="scope.row.state === 'Failed' ? 'exception' : undefined"
            />
            <span v-else>进度未报告</span></template
          ></el-table-column
        >
        <el-table-column prop="errorCode" label="错误码" min-width="180" />
        <el-table-column prop="createdAtUtc" label="创建时间" min-width="210" />
        <el-table-column label="操作" width="90" fixed="right"
          ><template #default="scope"
            ><el-button link type="primary" @click.stop="openJob(scope.row)"
              >详情</el-button
            ></template
          ></el-table-column
        >
      </el-table>
    </section>

    <el-drawer v-model="drawerVisible" title="任务详情" size="min(560px, 94vw)" destroy-on-close>
      <template v-if="selected">
        <el-alert
          v-if="workspaceNotice"
          :title="workspaceNotice"
          type="info"
          :closable="false"
          show-icon
        >
          <el-link :href="workspaceLink.href">{{ workspaceLink.text }}</el-link>
        </el-alert>
        <el-alert
          v-if="releaseScanFailure"
          :title="releaseScanFailure"
          type="warning"
          :closable="false"
          show-icon
        />
        <el-descriptions class="job-details" :column="1" border>
          <el-descriptions-item label="任务 ID">{{ selected.id }}</el-descriptions-item>
          <el-descriptions-item label="类型">{{ selected.jobType }}</el-descriptions-item>
          <el-descriptions-item label="状态"
            ><el-tag :type="stateType(selected.state)">{{
              selected.state === 'CancelRequested' ? '正在取消' : selected.state
            }}</el-tag></el-descriptions-item
          >
          <el-descriptions-item label="阶段">{{
            phaseLabel(selected.jobType, selected.phase)
          }}</el-descriptions-item>
          <el-descriptions-item label="错误码">{{
            selected.errorCode || '—'
          }}</el-descriptions-item>
          <el-descriptions-item label="结果">
            <el-link
              v-if="releaseScanReport"
              type="primary"
              :href="apiUrl(`security/release-audits/${releaseScanReport}/download`)"
              >下载扫描报告</el-link
            >
            <span v-else-if="selected.jobType === trialType">{{ trialReport(selected) }}</span>
            <div v-else-if="imageWrite" class="image-receipt">
              <p>{{ imageWrite.label }} {{ imageWrite.target }}</p>
              <template v-if="imageWrite.digest">
                <p>{{ imageWrite.build ? '构建包 SHA-256' : '仓库摘要' }}</p>
                <code>{{ imageWrite.digest }}</code>
              </template>
              <p>本地镜像</p>
              <code>{{ imageWrite.imageId }}</code>
            </div>
            <span v-else-if="selected.errorCode === 'IMAGE_PULL_NOT_CONFIRMED'">
              未能确认镜像已拉取。请检查镜像名称、标签和仓库连接后重试。本地同名镜像可能仍是旧版本。
            </span>
            <div v-else-if="selected.jobType === 'containers.pull'">
              <p v-if="selected.state === 'Canceled'">已取消拉取，请刷新镜像列表。</p>
              <p v-else-if="['Succeeded', 'Failed'].includes(selected.state)">
                无法确认拉取结果。请核对任务记录和本地镜像 ID，列表中可能仍是旧镜像。
              </p>
              <p v-else>等待 Docker 确认拉取结果。</p>
            </div>
            <div v-else-if="selected.jobType === 'containers.image-tag'">
              <p v-if="selected.errorCode === 'IMAGE_TAG_IN_USE'">标签已被使用，请换一个版本号。</p>
              <p v-else-if="selected.errorCode === 'IMAGE_TAG_SOURCE_UNAVAILABLE'">
                源镜像已移除或受保护，请刷新镜像列表。
              </p>
              <p v-else-if="['Succeeded', 'Failed', 'Canceled'].includes(selected.state)">
                无法确认标签是否已添加。请先刷新镜像列表，核对标签和镜像 ID。
              </p>
              <p v-else>正在添加本地标签。</p>
            </div>
            <div v-else-if="selected.jobType === 'containers.image-build'">
              <p v-if="selected.state === 'CancelRequested'">已请求停止构建，正在等待主机确认。</p>
              <p v-else-if="selected.state === 'Canceled'">
                构建已取消。重试前请刷新镜像列表，确认目标标签是否可用。
              </p>
              <p v-else-if="selected.errorCode === 'IMAGE_TAG_IN_USE'">
                标签已被占用，请刷新镜像列表后换一个版本号。
              </p>
              <p v-else-if="selected.errorCode === 'IMAGE_BUILD_PLAN_REJECTED'">
                构建前检查未通过，请核对构建包和计划有效期。
              </p>
              <p v-else-if="selected.errorCode === 'IMAGE_BUILD_FAILED'">
                <template v-if="selected.phase.startsWith('BuildStep:COPY:')">
                  复制文件失败，请核对源文件路径和
                  .dockerignore。跨阶段复制时，请检查上一阶段的输出。
                </template>
                <template v-else-if="selected.phase.startsWith('BuildStep:RUN:')">
                  命令执行失败。构建时不能联网，请确认所需工具和依赖已备齐。
                </template>
                <template v-else>构建失败，请检查 Dockerfile、构建包内容和 Buildx 服务。</template>
              </p>
              <p v-else-if="['Succeeded', 'Failed', 'Canceled'].includes(selected.state)">
                无法确认构建结果，请先刷新镜像列表再重试。
              </p>
              <p
                v-else-if="selected.phase === 'Building' || selected.phase.startsWith('BuildStep:')"
              >
                正在构建镜像。
              </p>
              <p v-else-if="selected.phase === 'VerifyingImage'">正在核对镜像 ID 和标签。</p>
              <p v-else>等待构建。</p>
            </div>
            <span
              v-else-if="
                selected.jobType === 'containers.image-push' &&
                ['Failed', 'Succeeded', 'Canceled'].includes(selected.state)
              "
            >
              无法确认推送结果。请先到仓库核对标签和摘要，再检查本地镜像和推送权限。
            </span>
            <div v-else-if="selected.jobType === 'containers.prune'" class="image-receipt">
              <template v-if="removedImages">
                <p>Docker 已确认删除 {{ removedImages.length }} 个镜像。</p>
                <code v-for="image in removedImages" :key="image">{{ image }}</code>
              </template>
              <p v-else-if="selected.errorCode === 'IMAGE_CLEANUP_PLAN_REJECTED'">
                清理前检查未通过，请重新查看镜像清单。
              </p>
              <p v-else-if="['Failed', 'Succeeded', 'Canceled'].includes(selected.state)">
                未收到有效的删除记录，请刷新镜像列表核对。
              </p>
              <p v-else>等待清理结果。</p>
              <p v-if="removedImages && selected.state === 'Failed'">
                清理已中断。请刷新镜像列表，核对其余镜像后再操作。
              </p>
            </div>
            <ContainerAclJobResult
              v-else-if="aclTask"
              :job-type="selected.jobType"
              :state="selected.state"
              :result-json="selected.resultJson"
            />
            <ContainerRecursiveAclRestoreJobResult
              v-else-if="
                [
                  'containers.files.recursive-acl-restore',
                  'containers.files.recursive-acl-restore-plan',
                ].includes(selected.jobType)
              "
              :job-id="selected.id"
              :job-type="selected.jobType"
              :state="selected.state"
              :result-json="selected.resultJson"
            />
            <ContainerRecyclePurgeJobResult
              v-else-if="
                ['containers.files.recycle-purge', 'containers.files.recycle-purge-plan'].includes(
                  selected.jobType,
                )
              "
              :job-id="selected.id"
              :job-type="selected.jobType"
              :state="selected.state"
              :result-json="selected.resultJson"
            />
            <ContainerRecycleArchiveRetirementJobResult
              v-else-if="retirementJob(selected.jobType)"
              :job-id="selected.id"
              :job-type="selected.jobType"
              :state="selected.state"
              :result-json="selected.resultJson"
              @changed="load"
            />
            <ContainerRecycleArchiveJobResult
              v-else-if="
                [
                  'containers.files.recycle-archive',
                  'containers.files.recycle-archive-plan',
                ].includes(selected.jobType)
              "
              :job-id="selected.id"
              :job-type="selected.jobType"
              :state="selected.state"
              :result-json="selected.resultJson"
            />
            <ContainerRecycleRestoreJobResult
              v-else-if="
                [
                  'containers.files.recycle-restore',
                  'containers.files.recycle-restore-plan',
                ].includes(selected.jobType)
              "
              :job-id="selected.id"
              :job-type="selected.jobType"
              :state="selected.state"
              :result-json="selected.resultJson"
            />
            <ContainerRecycleJobResult
              v-else-if="
                ['containers.files.recycle', 'containers.files.recycle-plan'].includes(
                  selected.jobType,
                )
              "
              :job-id="selected.id"
              :job-type="selected.jobType"
              :state="selected.state"
              :result-json="selected.resultJson"
            />
            <pre v-else class="job-result">{{
              selected.resultJson ||
              (terminalStates.has(selected.state)
                ? '任务已结束，未记录可展示的安全结果。'
                : '任务尚未结束，暂无可展示的安全结果。')
            }}</pre>
            <el-button
              v-if="diagnosticBundleId"
              class="diagnostic-download"
              type="primary"
              @click="downloadDiagnosticBundle"
              >下载诊断包</el-button
            >
          </el-descriptions-item>
        </el-descriptions>
        <el-alert
          v-if="recursiveAclNotice"
          title="递归ACL只能基于当前目录树生成专属预检并明确确认，原任务不会通用重试；部分修改或未知结果须在文件页核对原任务、实际计数和HDD历史。"
          type="info"
          :closable="false"
        />
        <el-link v-if="recursiveAclNotice" href="/files">前往文件页核对原递归ACL任务</el-link>
        <el-alert
          v-if="recycleNotice"
          title="回收、恢复或留存清理请回到容器文件，选择当前对象或原回收来源并生成专属预检。原任务不会通用重试；未知结果请在文件页核对原任务和HDD历史。"
          type="info"
          :closable="false"
        />
        <el-link v-if="recycleNotice" href="/files">前往文件页核对原回收、恢复或清理任务</el-link>
        <el-alert
          v-if="aclTask"
          title="重新修改 ACL 请回到容器文件，基于当前对象版本生成新预检；未知结果请在文件页面的容器 ACL 恢复入口核对并明确处置。原任务不会自动重复执行。"
          type="info"
          :closable="false"
        />
        <el-alert
          v-if="byteUpload"
          title="重新上传或恢复请回到文件页面，重新选择来源并确认基于当前版本的新计划。原任务不会自动重传或重复发布。"
          type="info"
          :closable="false"
        />
        <section class="job-events" aria-labelledby="job-events-title">
          <header class="job-events__header">
            <div>
              <h3 id="job-events-title">实时事件</h3>
              <p v-if="events.length">显示 {{ visibleEvents.length }} / {{ events.length }} 条</p>
            </div>
            <el-button
              v-if="olderEventCount"
              class="job-events__toggle"
              text
              type="primary"
              aria-controls="job-event-list"
              :aria-expanded="eventsExpanded"
              @click="eventsExpanded = !eventsExpanded"
            >
              {{ eventsExpanded ? '收起较早事件' : `再显示 ${olderEventCount} 条事件` }}
            </el-button>
          </header>
          <el-alert
            v-if="eventsTruncated"
            title="页面保留最近 500 条事件，完整历史保留在服务端。"
            type="info"
            :closable="false"
          />
          <el-alert v-if="streamNotice" :title="streamNotice" type="warning" :closable="false" />
          <p v-if="!events.length" class="job-events__empty">暂无事件</p>
          <el-timeline v-else id="job-event-list">
            <el-timeline-item
              v-for="event in visibleEvents"
              :key="event.sequence"
              :timestamp="event.occurredAtUtc"
              placement="top"
            >
              <div class="job-events__phase">
                <strong>{{ phaseLabel(selected.jobType, event.phase) }}</strong>
                <el-tag
                  size="small"
                  :type="event.phase === 'Unknown' ? 'warning' : stateType(event.state)"
                >
                  {{ event.phase === 'Unknown' ? '结果待核对' : event.state }}
                </el-tag>
              </div>
              <div class="job-events__details">
                <span>{{ event.messageCode }}</span>
                <span>
                  {{ event.progressPercent === null ? '进度未报告' : `${event.progressPercent}%` }}
                </span>
              </div>
            </el-timeline-item>
          </el-timeline>
        </section>
      </template>
      <template #footer
        ><el-button v-if="canRetry" type="primary" @click="openRetry">重新预检并重试</el-button
        ><el-button
          v-if="canCancel"
          type="danger"
          plain
          :disabled="cancelPending"
          @click="cancelJob"
          >取消任务</el-button
        ></template
      >
    </el-drawer>
    <el-dialog
      v-model="retryVisible"
      title="重试任务"
      width="min(560px, 94vw)"
      :close-on-click-modal="false"
      @closed="clearRetryInput"
    >
      <template v-if="retryContext">
        <el-alert v-if="retryError" :title="retryError" type="error" :closable="false" />
        <el-descriptions :column="1" border>
          <el-descriptions-item label="原任务">{{ retryContext.jobId }}</el-descriptions-item>
          <el-descriptions-item label="操作">{{ retryContext.jobType }}</el-descriptions-item>
          <el-descriptions-item label="资源">{{
            retryContext.resourceId || '新资源'
          }}</el-descriptions-item>
        </el-descriptions>
        <p>重试会新建任务，并按当前资源状态重新校验。请确认之前的操作结果和本次影响。</p>
        <el-form v-if="retryContext.requiresInput && !retryPlan" label-position="top">
          <el-form-item
            :label="
              retryContext.jobType === 'applications.configure'
                ? '重新输入应用配置补丁（JSON）'
                : retryContext.inputKind === 'environment'
                  ? '重新输入环境变量，每行填写 KEY=value'
                  : '重新输入密码'
            "
          >
            <el-input
              v-model="retryInput"
              :type="retryContext.inputKind === 'environment' ? 'textarea' : 'password'"
              :rows="5"
              :show-password="retryContext.inputKind !== 'environment'"
              autocomplete="new-password"
            />
          </el-form-item>
        </el-form>
        <template v-if="retryPlan">
          <el-alert title="预检完成，请确认后提交新的任务" type="info" :closable="false" />
          <ul v-if="retryPlan.plan?.changes.length">
            <li v-for="change in retryPlan.plan.changes" :key="change">{{ change }}</li>
          </ul>
          <el-alert
            v-for="warning in retryPlan.plan?.warnings"
            :key="warning"
            :title="warning"
            type="warning"
            :closable="false"
          />
        </template>
      </template>
      <template #footer>
        <el-button :disabled="retryBusy" @click="retryVisible = false">取消</el-button>
        <el-button v-if="!retryPlan" type="primary" :loading="retryBusy" @click="previewRetry"
          >重新预检</el-button
        >
        <el-button v-else type="primary" :loading="retryBusy" @click="submitRetry"
          >确认重试</el-button
        >
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.image-receipt {
  overflow-wrap: anywhere;
  max-height: 18rem;
  overflow-y: auto;
}
.image-receipt code {
  display: block;
  margin-block: 4px;
}

.jobs-page {
  display: grid;
  gap: 18px;
}
.job-result {
  overflow-wrap: anywhere;
  margin: 0;
  white-space: pre-wrap;
}
.job-details :deep(.el-descriptions__table) {
  table-layout: fixed;
}
.job-details :deep(.el-descriptions__label) {
  width: 76px;
}
.job-details :deep(.el-descriptions__content) {
  overflow-wrap: anywhere;
}
.job-events {
  display: grid;
  gap: 12px;
  margin-top: 24px;
  padding: 14px;
  border: 1px solid var(--el-border-color-lighter);
  border-radius: 12px;
  background: var(--whaledeck-soft-bg);
}
.job-events__header,
.job-events__phase,
.job-events__details {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 4px 10px;
}
.job-events__header,
.job-events__phase {
  justify-content: space-between;
}
.job-events__toggle {
  --el-button-text-color: var(--el-text-color-primary);
  --el-button-hover-text-color: var(--el-text-color-primary);
  --el-button-active-text-color: var(--el-text-color-primary);
}
.job-events__phase :deep(.el-tag) {
  color: var(--el-text-color-primary);
}
.job-events h3 {
  margin: 0;
  font-size: 16px;
}
.job-events p {
  margin: 4px 0 0;
  color: var(--el-text-color-regular);
  font-size: 12px;
}
.job-events p.job-events__empty {
  margin: 0;
}
.job-events__phase strong,
.job-events__details {
  min-width: 0;
  overflow-wrap: anywhere;
}
.job-events__details {
  margin-top: 4px;
  color: var(--el-text-color-regular);
}
.job-events :deep(.el-timeline) {
  margin: 0;
  padding-inline-start: 10px;
}
.job-events :deep(.el-timeline-item__timestamp) {
  color: var(--el-text-color-regular);
  overflow-wrap: anywhere;
}
.diagnostic-download {
  margin-top: 12px;
}
</style>
