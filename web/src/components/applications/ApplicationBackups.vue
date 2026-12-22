<script setup lang="ts">
import {
  acknowledgeCancellation,
  mergeJobRead,
  requestJobCancellation,
  terminalStates,
} from '@/services/jobCancellation'
import { computed, onUnmounted, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { ApiError, apiRequest, apiUrl } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { enqueueOperation, planOperation } from '@/services/operations'
import type { BackupRecord, Job } from '@/services/contracts'
import { formatBytes as size } from '@/services/displayUnits'
import { trialType, trialReport } from '@/services/applicationRestoreTrial'
import { restoreInstructions } from './restoreInstructions'

const props = defineProps<{ modelValue: boolean; resourceId: string }>()
const emit = defineEmits<{ 'update:modelValue': [value: boolean] }>()
const records = ref<BackupRecord[]>([])
const job = ref<Job | null>(null)
const trialRecordId = ref('')
const validJobId = /^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/
const consistency = ref<'quiesced' | 'live'>('quiesced')
const retentionDays = ref(14)
const retentionCount = ref(14)
const loading = ref(false)
const busy = ref(false)
const error = ref('')
const denied = ref(false)
const pending = computed(() => !!job.value && !terminalStates.has(job.value.state))
const slug = computed(() => props.resourceId.replace(/^application:/, ''))
let epoch = 0
let loadGeneration = 0
let timer: ReturnType<typeof setTimeout> | undefined
const authorized = () => authSession.user.value?.isAdministrator === true && !denied.value
const canManage = computed(authorized)
const selected = ref<BackupRecord | null>(null)
const restoreSource = ref<'direct' | 'pair' | 'import'>('direct')
const restoreView = ref<'plan' | 'unpack'>('plan')
function selectSource(source: typeof restoreSource.value) {
  restoreSource.value = source
  restoreView.value = 'plan'
}
const checkedAt = ref(Date.now())
watch(records, (rows, _, cleanup) => {
  let expiryTimer: ReturnType<typeof setTimeout>
  function refresh() {
    checkedAt.value = Date.now()
    const next = Math.min(
      ...rows
        .map((row) => Date.parse(row.expiresAtUtc ?? ''))
        .filter((time) => time > checkedAt.value),
    )
    if (Number.isFinite(next))
      expiryTimer = setTimeout(refresh, Math.min(next - checkedAt.value, 2147483647))
  }
  refresh()
  cleanup(() => clearTimeout(expiryTimer))
})
const instructions = computed(() =>
  selected.value &&
  canManage.value &&
  !busy.value &&
  !pending.value &&
  !loading.value &&
  !error.value
    ? restoreInstructions(selected.value, props.resourceId, checkedAt.value)
    : null,
)
const vRevealRestore = {
  mounted(element: HTMLElement) {
    element.scrollIntoView({ block: 'nearest' })
  },
}
function showRestore(record: BackupRecord) {
  checkedAt.value = Date.now()
  selectSource('direct')
  selected.value = selected.value === record ? null : record
}
const stop = () => {
  clearTimeout(timer)
  timer = undefined
}
function reset() {
  selected.value = null
  epoch++
  loadGeneration++
  stop()
  records.value = []
  job.value = null
  trialRecordId.value = ''
  loading.value = false
  busy.value = false
  error.value = ''
  denied.value = false
}
function fail(reason: unknown) {
  if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
    reset()
    denied.value = true
  }
  error.value = reason instanceof Error ? reason.message : '备份服务暂不可用，请稍后重试。'
}
function label(state: string) {
  return (
    (
      {
        Running: '执行中',
        Queued: '排队中',
        Waiting: '等待执行',
        Succeeded: '已完成',
        Failed: '失败',
        CancelRequested: '正在取消',
        Canceled: '已取消',
        Expired: '已清理',
      } as Record<string, string>
    )[state] || state
  )
}
const date = (value: string | null) =>
  value ? new Date(value).toLocaleString('zh-CN', { hour12: false }) : '—'
async function load() {
  if (!props.modelValue || !authorized()) return
  selected.value = null
  const current = ++loadGeneration
  loading.value = true
  error.value = ''
  try {
    const result = await apiRequest<BackupRecord[]>(
      `backups/records?take=100&instanceResourceId=${encodeURIComponent(props.resourceId)}`,
    )
    if (current !== loadGeneration || !props.modelValue) return
    if (!Array.isArray(result)) throw new Error('备份历史响应格式无效。')
    records.value = result
    const running = result.find((item) => ['Running', 'Queued'].includes(item.status))
    const activeTrial = result.find(
      (item) =>
        item.instanceResourceId === props.resourceId &&
        item.latestTrial?.jobType === trialType &&
        validJobId.test(item.latestTrial.id) &&
        ['Queued', 'Running', 'Waiting', 'CancelRequested'].includes(item.latestTrial.state),
    )
    if (activeTrial?.latestTrial && !pending.value) {
      trialRecordId.value = activeTrial.id
      job.value = activeTrial.latestTrial
    } else if (running && !pending.value) {
      const active = await apiRequest<Job>(`jobs/${running.jobId}`)
      if (
        current === loadGeneration &&
        props.modelValue &&
        !pending.value &&
        active.id === running.jobId
      ) {
        trialRecordId.value = ''
        job.value = active
      }
    }
  } catch (reason) {
    if (current === loadGeneration) fail(reason)
  } finally {
    if (current === loadGeneration) {
      loading.value = false
      // A history request can fail after the server has already accepted the job.
      if (timer === undefined) schedule()
    }
  }
}
function schedule() {
  stop()
  if (!props.modelValue || !pending.value || !authorized() || document.hidden) return
  timer = setTimeout(() => {
    timer = undefined
    void poll()
  }, 6000)
}
async function poll() {
  if (!job.value || !pending.value || !props.modelValue || !authorized()) return
  const current = epoch
  const id = job.value.id
  const previous = job.value
  try {
    const result = await apiRequest<Job>(`jobs/${id}`)
    if (current !== epoch || job.value !== previous) return
    if (result.id !== id || (previous.jobType === trialType && result.jobType !== trialType))
      throw new Error('任务信息不匹配，请刷新后重试。')
    job.value = mergeJobRead(previous, result)
    error.value = ''
    if (terminalStates.has(result.state)) await load()
    else schedule()
  } catch (reason) {
    if (current !== epoch || job.value !== previous) return
    fail(reason)
    if (!(reason instanceof ApiError && [401, 403].includes(reason.status))) schedule()
  }
}
async function submit(
  action: 'backup' | 'verify-backup' | 'rehearse-restore' | 'cleanup-backups',
  record?: BackupRecord,
) {
  if (busy.value || pending.value || !authorized()) return
  const current = epoch
  const resource = props.resourceId
  const trial = action === 'rehearse-restore'
  if (trial && (!record || !canRehearse(record))) return
  const parameters: Record<string, string> = {}
  if (action === 'backup') parameters.consistency = consistency.value
  else if (action === 'cleanup-backups') {
    parameters.retentionDays = String(retentionDays.value)
    parameters.retentionCount = String(retentionCount.value)
  } else {
    if (!record) return
    parameters.backupId = record.jobId.replace(/-/g, '')
    if (trial) {
      parameters.recordId = record.id
      parameters.checksum = record.checksum!
      parameters.archiveBytes = String(record.sizeBytes)
    }
  }
  const valid = () => {
    if (current !== epoch || !authorized()) return false
    if (
      !trial ||
      (record &&
        canRehearse(record) &&
        record.id === parameters.recordId &&
        record.jobId.replace(/-/g, '') === parameters.backupId &&
        record.checksum === parameters.checksum &&
        String(record.sizeBytes) === parameters.archiveBytes)
    )
      return true
    error.value = '备份记录已变更或过期，请刷新后重试。'
    return false
  }
  busy.value = true
  error.value = ''
  try {
    const plan = await planOperation('applications', action, resource, parameters)
    if (!valid()) return
    await ElMessageBox.confirm(
      [...plan.changes, ...plan.warnings].join('\n'),
      action === 'backup'
        ? '确认应用备份'
        : action === 'verify-backup'
          ? '确认校验备份'
          : trial
            ? '确认试恢复'
            : '确认清理旧备份',
      {
        type: action === 'cleanup-backups' ? 'error' : 'warning',
        confirmButtonText: '确认提交',
        cancelButtonText: '取消',
      },
    )
    if (!valid()) return
    const result = await enqueueOperation(
      'applications',
      action,
      resource,
      parameters,
      true,
      plan.planHash,
    )
    if (current !== epoch) return
    trialRecordId.value = trial && record ? record.id : ''
    job.value = result
    ElMessage.success('任务已提交，关闭窗口不会中止任务。')
    await load()
  } catch (reason) {
    if (current === epoch && reason !== 'cancel' && reason !== 'close') fail(reason)
  } finally {
    if (current === epoch) busy.value = false
  }
}
function canRehearse(record: BackupRecord, now = Date.now()) {
  const empty = '00000000-0000-0000-0000-000000000000'
  return (
    authorized() &&
    props.modelValue &&
    !loading.value &&
    !pending.value &&
    !error.value &&
    records.value.includes(record) &&
    record.id !== empty &&
    record.jobId !== empty &&
    /^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(record.id) &&
    Number.isSafeInteger(record.sizeBytes) &&
    record.sizeBytes! > 0 &&
    record.sizeBytes! <= 107374182400 &&
    !!restoreInstructions(record, props.resourceId, now)
  )
}
const trialSummary = computed(() =>
  job.value
    ? trialReport(job.value, {
        resourceId: props.resourceId,
        record: records.value.find((item) => item.id === trialRecordId.value),
      })
    : '',
)

function downloadable(record: BackupRecord) {
  return (
    authorized() &&
    props.modelValue &&
    !busy.value &&
    !loading.value &&
    !pending.value &&
    !error.value &&
    records.value.includes(record) &&
    /^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(record.id) &&
    !!restoreInstructions(record, props.resourceId, Date.now())
  )
}

async function download(record: BackupRecord) {
  if (!downloadable(record)) return
  const current = epoch
  const checksum = record.checksum
  try {
    await ElMessageBox.confirm(
      '备份包含应用数据和 .env 中的密码或密钥。请保存在只有你能访问的目录中。',
      '下载应用备份',
      {
        type: 'warning',
        confirmButtonText: '确认下载',
        cancelButtonText: '取消',
      },
    )
    if (!checksum || current !== epoch || !downloadable(record) || checksum !== record.checksum)
      return
    const link = document.createElement('a')
    link.href = apiUrl(
      `backups/records/${record.id}/download?${new URLSearchParams({ expectedVersion: checksum })}`,
    )
    link.referrerPolicy = 'same-origin'
    document.body.append(link)
    try {
      link.click()
    } finally {
      link.remove()
    }
  } catch (reason) {
    if (current === epoch && reason !== 'cancel' && reason !== 'close') fail(reason)
  }
}

const canCancel = computed(() => pending.value && job.value?.state !== 'CancelRequested')
async function cancel() {
  if (!canCancel.value || busy.value || !authorized()) return
  const current = epoch
  const id = job.value!.id
  try {
    await ElMessageBox.confirm(
      job.value?.jobType === trialType
        ? '取消后，主机会删除试恢复的临时文件。'
        : '取消后，请等待主机清理临时文件并恢复容器。',
      '确认取消任务',
      {
        type: 'warning',
        confirmButtonText: '请求取消',
        cancelButtonText: '继续执行',
      },
    )
    if (current !== epoch || !authorized() || !canCancel.value || job.value?.id !== id) return
    busy.value = true
    await requestJobCancellation(id)
    if (current === epoch && job.value?.id === id && pending.value) {
      acknowledgeCancellation(job.value)
      ElMessage.info('已请求取消，正在等待任务收尾。')
      await poll()
    }
  } catch (reason) {
    if (current === epoch && reason !== 'cancel' && reason !== 'close') fail(reason)
  } finally {
    if (current === epoch) busy.value = false
  }
}
function visibility() {
  if (document.hidden) stop()
  else if (props.modelValue) void poll()
}
document.addEventListener('visibilitychange', visibility)
watch(
  () => [
    props.modelValue,
    props.resourceId,
    authSession.user.value?.subject,
    authSession.user.value?.isAdministrator,
  ],
  () => {
    reset()
    if (props.modelValue && authorized()) void load()
  },
  { immediate: true },
)
onUnmounted(() => {
  reset()
  document.removeEventListener('visibilitychange', visibility)
})
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    title="应用备份"
    top="6vh"
    width="min(850px, calc(100vw - 24px))"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <div class="application-backups">
      <p v-if="canManage" class="backup-resource">{{ slug }}</p>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon />
      <el-alert
        title="备份包含配置、应用 data 目录和独占本地卷。容器可写层、tmpfs 和外部服务的数据不在备份内。"
        type="info"
        :closable="false"
      />
      <p class="backup-notice">
        选择暂停归档后，应用会暂时停止响应，完成或取消后恢复。数据库请使用原生备份，暂停应用不能保证事务一致。
      </p>
      <div class="backup-toolbar">
        <el-select
          v-model="consistency"
          aria-label="归档一致性"
          :disabled="busy || pending || !canManage"
        >
          <el-option label="暂停归档 · 临时暂停应用" value="quiesced" /><el-option
            label="实时归档 · 文件可能变化"
            value="live"
          />
        </el-select>
        <el-button
          type="primary"
          :loading="busy"
          :disabled="pending || !canManage"
          @click="submit('backup')"
          >立即备份</el-button
        >
        <el-button :loading="loading" :disabled="!canManage" @click="load">刷新历史</el-button>
      </div>
      <section v-if="job" class="backup-job" aria-live="polite">
        <strong>{{ label(job.state) }} · {{ job.id.slice(0, 8) }}</strong>
        <span v-if="trialSummary">{{ trialSummary }}</span
        ><span v-else>{{ job.phase }}</span
        ><small v-if="job.errorCode">{{ job.errorCode }}</small>
        <el-progress v-if="job.progressPercent !== null" :percentage="job.progressPercent" />
        <el-button v-if="canCancel" link type="danger" :disabled="busy" @click="cancel"
          >请求取消</el-button
        >
      </section>
      <div class="backup-retention">
        <span>旧备份清理</span>
        <el-input-number v-model="retentionDays" aria-label="保留天数" :min="1" :max="3650" />
        <span>天 /</span
        ><el-input-number v-model="retentionCount" aria-label="保留份数" :min="1" :max="365" /><span
          >份</span
        >
        <el-button :disabled="busy || pending || !canManage" @click="submit('cleanup-backups')"
          >预检并清理</el-button
        >
      </div>
      <small class="backup-notice"
        >清理超出天数或份数的旧归档，但至少保留最新一份；应用运行数据不受影响。</small
      >
      <h3>最近 100 条备份记录</h3>
      <el-empty v-if="!loading && !records.length" description="暂无备份记录" />
      <div v-loading="loading" class="archive-list">
        <article v-for="record in records" :key="record.id" class="archive-row">
          <div>
            <strong>{{ date(record.startedAtUtc) }}</strong
            ><el-tag
              size="small"
              :type="
                record.status === 'Failed'
                  ? 'danger'
                  : record.status === 'Succeeded'
                    ? 'success'
                    : 'info'
              "
              >{{ label(record.status) }}</el-tag
            >
          </div>
          <small
            >{{ size(record.sizeBytes) }} · {{ record.policyId ? '自动策略' : '手动备份' }} ·
            校验：{{ date(record.verifiedAtUtc) }}</small
          >
          <small v-if="record.checksum" class="archive-checksum"
            >SHA256：{{ record.checksum }}</small
          >
          <small
            v-if="record.latestTrial?.jobType === trialType && record.latestTrial.id !== job?.id"
            >{{ trialReport(record.latestTrial, { resourceId, record }) }} ·
            {{ date(record.latestTrial.completedAtUtc ?? record.latestTrial.createdAtUtc) }}</small
          >
          <small v-if="record.errorCode">{{ record.errorCode }}</small>
          <div>
            <el-button
              link
              type="primary"
              :disabled="record.status !== 'Succeeded' || busy || pending"
              @click="submit('verify-backup', record)"
              >校验此备份</el-button
            >
            <el-button
              v-if="canManage && canRehearse(record, checkedAt)"
              link
              type="primary"
              :disabled="busy"
              @click="submit('rehearse-restore', record)"
              >试恢复</el-button
            >
            <el-button
              v-if="canManage && restoreInstructions(record, resourceId, checkedAt)"
              link
              type="primary"
              :disabled="busy || pending || loading || !!error"
              :aria-expanded="selected === record && !!instructions"
              @click="showRestore(record)"
              >隔离恢复说明</el-button
            >
            <el-button
              v-if="canManage && restoreInstructions(record, resourceId, checkedAt)"
              link
              type="primary"
              :disabled="!downloadable(record)"
              @click="download(record)"
              >下载备份</el-button
            >
          </div>
          <section
            v-if="selected === record && instructions"
            v-reveal-restore
            class="restore-guide"
            aria-label="隔离恢复说明"
          >
            <p>请用普通账号在已安装 Whale Deck 的主机上运行命令。备份含 .env，请妥善保管。</p>
            <div class="restore-actions">
              <el-button
                v-for="(label, key) in {
                  direct: '直接使用 .tar',
                  pair: '已有两个文件',
                  import: '从导出包导入',
                }"
                :key="key"
                size="small"
                :aria-pressed="restoreSource === key"
                :type="restoreSource === key ? 'primary' : 'default'"
                @click="selectSource(key)"
                >{{ label }}</el-button
              >
            </div>
            <template v-if="restoreSource === 'pair'">
              <p>把 folder 设为副本目录的绝对路径。目录权限为 0700，以下两个文件的权限为 0600。</p>
              <code>{{ instructions.archive }}</code>
              <code>{{ instructions.metadata }}</code>
            </template>
            <p v-else>
              把 .tar 放进权限为 0700 的目录，文件权限设为 0600。把 bundle 设为文件的绝对路径。
            </p>
            <template v-if="restoreSource === 'import'">
              <p>需要单独保留压缩文件和元数据时，运行以下命令。</p>
              <code>{{ instructions.importCommand }}</code>
              <p>导入后，选择“已有两个文件”，把 folder 设为返回的 copyDirectory 对应的完整路径。</p>
            </template>
            <template v-else>
              <div class="restore-actions">
                <el-button
                  v-for="(label, key) in { plan: '1. 检查备份', unpack: '2. 解包到新目录' }"
                  :key="key"
                  size="small"
                  :aria-pressed="restoreView === key"
                  :type="restoreView === key ? 'primary' : 'default'"
                  @click="restoreView = key"
                  >{{ label }}</el-button
                >
              </div>
              <p v-if="restoreView === 'plan'">
                只检查文件和剩余空间。确认 spaceAvailable 和 entriesAvailable 都为 true 后再解包。
              </p>
              <p v-else>在同一终端运行以下命令。工具只创建新目录，不启动应用或覆盖已有数据。</p>
              <code>{{
                (restoreSource === 'direct' ? instructions.directCommand : instructions.command) +
                (restoreView === 'plan' ? ' --plan' : '')
              }}</code>
              <p v-if="restoreView === 'unpack'">在返回的 directory 目录里查看 verified.json。</p>
            </template>
          </section>
        </article>
      </div>
    </div>
    <template #footer
      ><el-button @click="emit('update:modelValue', false)">关闭</el-button></template
    >
  </el-dialog>
</template>

<style scoped>
.application-backups {
  display: grid;
  gap: 14px;
  min-width: 0;
  max-height: min(680px, calc(100dvh - 220px));
  overflow: auto;
  padding-right: 4px;
}
.application-backups > * {
  min-width: 0;
}
.backup-resource {
  margin: 0;
  color: var(--el-color-primary);
  overflow-wrap: anywhere;
}
.backup-notice {
  margin: 0;
  font-size: 12px;
  line-height: 1.8;
  color: var(--el-text-color-secondary);
}
.backup-toolbar,
.backup-retention,
.archive-row > div {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}
.backup-toolbar .el-select {
  width: 270px;
  max-width: 100%;
}
.backup-toolbar .el-button,
.backup-retention .el-button {
  margin-left: 0;
}
.backup-retention .el-input-number {
  width: 118px;
}
.backup-job,
.archive-row {
  display: grid;
  gap: 8px;
  border: 1px solid var(--el-border-color-lighter);
  border-radius: 8px;
  padding: 12px;
}
.archive-list {
  display: grid;
  gap: 10px;
  min-height: 80px;
}
.archive-row small,
.backup-job span,
.backup-job small {
  font-size: 12px;
  overflow-wrap: anywhere;
  color: var(--el-text-color-secondary);
}
.archive-checksum {
  word-break: break-all;
}
.restore-guide {
  min-width: 0;
  padding: 10px;
  background: var(--el-fill-color-light);
  border-radius: 6px;
  font-size: 13px;
  line-height: 1.6;
  overflow-wrap: anywhere;
}
.restore-guide p {
  margin: 4px 0;
}
.restore-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}
.restore-actions .el-button {
  margin: 0;
}
.restore-guide code {
  display: block;
  user-select: all;
  color: var(--el-text-color-primary);
}
.application-backups h3 {
  margin: 4px 0 0;
  font-size: 14px;
}
@media (max-width: 600px) {
  .backup-toolbar .el-select {
    width: 100%;
  }
  .application-backups {
    max-height: calc(100dvh - 190px);
  }
}
</style>
