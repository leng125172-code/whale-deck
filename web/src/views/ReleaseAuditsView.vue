<script setup lang="ts">
import { onUnmounted, ref, watch } from 'vue'
import { RefreshRight } from '@element-plus/icons-vue'
import { ElCard } from 'element-plus'
import { ApiError, apiRequest, apiUrl, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { formatBytes } from '@/services/displayUnits'
import type { Job } from '@/services/contracts'

interface ReportImage {
  target: string
  manifestDigest: string
  packages: number
}

interface AuditReport {
  reportSha256: string
  releaseSha256: string
  sourceRevision: string
  databaseRevision: string
  architecture: string
  generatorVersion: string
  scannerVersion: string | null
  databaseBuiltAt: string | null
  sizeBytes: number
  exceptionPolicySha256?: string | null
  images: ReportImage[]
}

interface Findings {
  scannedAt: string
  matches: number
  openMatches: number
  exceptedMatches: number
  matchesWithFixes: number
}

interface AuditDetail {
  report: AuditReport
  findings: Findings | null
}

const endpoint = 'security/release-audits'
const reports = ref<AuditReport[]>([])
const unavailable = ref(0)
const detail = ref<AuditDetail | null>(null)
const loading = ref(false)
const detailLoading = ref(false)
const error = ref('')
const releaseDigest = ref('')
const scanError = ref('')
const submitting = ref(false)
const submittedJob = ref<Job | null>(null)
let listRequest: AbortController | undefined
let detailRequest: AbortController | undefined
let scanRequest: AbortController | undefined
let scanSubmission: { digest: string; key: string } | undefined

function clearScan() {
  scanRequest?.abort()
  releaseDigest.value = ''
  scanError.value = ''
  submitting.value = false
  submittedJob.value = null
  scanSubmission = undefined
}

async function submitScan() {
  const digest = releaseDigest.value.trim()
  if (submitting.value || !authSession.user.value?.isAdministrator) return
  if (!/^[a-f0-9]{64}$/.test(digest)) {
    scanError.value = '请输入 64 位小写十六进制 SHA-256。'
    return
  }
  if (scanSubmission?.digest !== digest) scanSubmission = { digest, key: createIdempotencyKey() }
  const request = new AbortController()
  scanRequest = request
  submitting.value = true
  scanError.value = ''
  submittedJob.value = null
  try {
    const job = await apiRequest<Job>(`${endpoint}/scans`, {
      method: 'POST',
      body: JSON.stringify({ releaseSha256: digest, idempotencyKey: scanSubmission.key }),
      signal: request.signal,
    })
    if (request.signal.aborted) return
    submittedJob.value = job
    scanSubmission = undefined
    releaseDigest.value = ''
  } catch (reason) {
    if (request.signal.aborted) return
    if (reason instanceof ApiError && (reason.status === 401 || reason.status === 403)) {
      clearReports()
      clearScan()
    }
    scanError.value =
      reason instanceof ApiError ? reason.message : '暂未收到任务回执，可以用相同摘要重试。'
  } finally {
    if (!request.signal.aborted) submitting.value = false
  }
}

function clearReports() {
  listRequest?.abort()
  detailRequest?.abort()
  reports.value = []
  unavailable.value = 0
  detail.value = null
  loading.value = false
  detailLoading.value = false
  error.value = ''
}

function showError(reason: unknown) {
  if (reason instanceof ApiError && (reason.status === 401 || reason.status === 403)) clearReports()
  error.value = reason instanceof Error ? reason.message : '读取发布包报告失败'
}

async function load() {
  clearReports()
  if (!authSession.user.value?.isAdministrator) return
  const request = new AbortController()
  listRequest = request
  loading.value = true
  try {
    const result = await apiRequest<{ reports: AuditReport[]; unavailableReports: number }>(
      endpoint,
      {
        signal: request.signal,
      },
    )
    if (request.signal.aborted) return
    reports.value = result.reports
    unavailable.value = result.unavailableReports
  } catch (reason) {
    if (!request.signal.aborted) showError(reason)
  } finally {
    if (!request.signal.aborted) loading.value = false
  }
}

function reportPath(digest: string) {
  return `${endpoint}/${encodeURIComponent(digest)}`
}

async function read(report: AuditReport) {
  detailRequest?.abort()
  const request = new AbortController()
  detailRequest = request
  detail.value = null
  detailLoading.value = true
  error.value = ''
  try {
    const result = await apiRequest<AuditDetail>(reportPath(report.reportSha256), {
      signal: request.signal,
    })
    if (!request.signal.aborted) detail.value = result
  } catch (reason) {
    if (!request.signal.aborted) showError(reason)
  } finally {
    if (!request.signal.aborted) detailLoading.value = false
  }
}

const formatDate = (value: string) => new Date(value).toLocaleString('zh-CN')

watch(
  () => [authSession.user.value?.subject, authSession.user.value?.isAdministrator],
  () => {
    clearScan()
    void load()
  },
  { immediate: true },
)
onUnmounted(() => {
  clearReports()
  clearScan()
})
</script>

<template>
  <section class="release-audits">
    <header class="release-audits-header">
      <h2>镜像审计报告</h2>
      <el-button :icon="RefreshRight" :loading="loading" @click="load()">刷新</el-button>
    </header>
    <el-card v-if="authSession.user.value?.isAdministrator" shadow="never">
      <el-form class="scan-form" label-position="top" @submit.prevent="submitScan">
        <el-form-item label="已暂存发布包的 SHA-256" :error="scanError">
          <el-input
            v-model="releaseDigest"
            maxlength="64"
            :disabled="submitting"
            spellcheck="false"
          />
        </el-form-item>
        <el-button type="primary" native-type="submit" :loading="submitting">扫描发布包</el-button>
        <router-link v-if="submittedJob" :to="{ name: 'jobs', query: { jobId: submittedJob.id } }">
          查看扫描任务
        </router-link>
      </el-form>
    </el-card>
    <el-alert v-if="error" :title="error" type="error" show-icon :closable="false" />
    <el-alert
      v-if="unavailable > 0"
      :title="`${unavailable} 个已发布的报告无法读取`"
      type="warning"
      show-icon
      :closable="false"
    />
    <p v-if="loading" role="status">正在读取已发布的报告</p>
    <el-empty v-else-if="reports.length === 0 && !error" description="尚无已发布的报告" />
    <ul v-else-if="reports.length" class="release-report-list">
      <li v-for="report in reports" :key="report.reportSha256">
        <div>
          <code :title="report.sourceRevision">{{ report.sourceRevision.slice(0, 12) }}</code>
          <div class="release-report-summary">
            {{ report.images.length }} 个镜像 ·
            {{ report.scannerVersion ? '漏洞扫描' : '软件物料清单' }} ·
            {{ formatBytes(report.sizeBytes) }}
          </div>
        </div>
        <el-button link type="primary" @click="read(report)">查看</el-button>
      </li>
    </ul>
    <p v-if="detailLoading" role="status">正在校验并读取报告</p>
    <el-card v-if="detail" shadow="never">
      <template #header>
        <div class="release-audits-header">
          <h3>发布包报告</h3>
          <el-link
            type="primary"
            :href="apiUrl(`${reportPath(detail.report.reportSha256)}/download`)"
          >
            下载 ZIP
          </el-link>
        </div>
      </template>
      <dl class="release-audit-facts">
        <dt>应用版本</dt>
        <dd>
          <code>{{ detail.report.sourceRevision }}</code>
        </dd>
        <dt>发布包 SHA-256</dt>
        <dd>
          <code>{{ detail.report.releaseSha256 }}</code>
        </dd>
        <dt>报告 SHA-256</dt>
        <dd>
          <code>{{ detail.report.reportSha256 }}</code>
        </dd>
        <dt>数据库平台版本</dt>
        <dd>
          <code>{{ detail.report.databaseRevision }}</code>
        </dd>
        <dt>清单工具</dt>
        <dd>Syft {{ detail.report.generatorVersion }}</dd>
        <template v-if="detail.report.scannerVersion && detail.report.databaseBuiltAt">
          <dt>扫描工具与公告库</dt>
          <dd>
            Grype {{ detail.report.scannerVersion }} ·
            {{ formatDate(detail.report.databaseBuiltAt) }}
          </dd>
        </template>
        <template v-if="detail.report.exceptionPolicySha256">
          <dt>例外规则 SHA-256</dt>
          <dd>
            <code>{{ detail.report.exceptionPolicySha256 }}</code>
          </dd>
        </template>
        <template v-if="detail.findings">
          <dt>扫描时间</dt>
          <dd>{{ formatDate(detail.findings.scannedAt) }}</dd>
          <dt>按镜像累计的匹配</dt>
          <dd>
            {{ detail.findings.matches }} 条 · {{ detail.findings.openMatches }} 条待处理 ·
            {{ detail.findings.exceptedMatches }} 条例外 ·
            {{ detail.findings.matchesWithFixes }} 条含修复版本
          </dd>
        </template>
      </dl>
      <el-table :data="detail.report.images" row-key="target">
        <el-table-column prop="target" label="镜像" min-width="120" />
        <el-table-column label="OCI 清单摘要" min-width="110">
          <template #default="{ row }">
            <code :title="row.manifestDigest">{{ row.manifestDigest.slice(0, 12) }}</code>
          </template>
        </el-table-column>
        <el-table-column prop="packages" label="软件包" width="72" />
      </el-table>
    </el-card>
  </section>
</template>

<style scoped>
.release-audits {
  min-width: 0;
  display: grid;
  gap: 16px;
}
.release-audits-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 8px 16px;
}
.release-audits-header h2,
.release-audits-header h3 {
  margin: 0;
}
.scan-form {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 16px;
}
.scan-form .el-form-item {
  flex: 1 0 100%;
  margin-bottom: 12px;
}
.release-report-list {
  margin: 0;
  padding: 0;
  list-style: none;
}
.release-report-list li {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  align-items: center;
  gap: 10px 16px;
  padding: 10px 0;
  border-bottom: 1px solid var(--el-border-color-lighter);
}
.release-report-summary {
  color: var(--el-text-color-secondary);
  margin-top: 4px;
}
.release-audit-facts {
  display: grid;
  grid-template-columns: max-content minmax(0, 1fr);
  gap: 8px 16px;
  margin: 0 0 16px;
}
.release-audit-facts dt {
  color: var(--el-text-color-secondary);
}
.release-audit-facts dd {
  margin: 0;
  overflow-wrap: anywhere;
}
@media (max-width: 560px) {
  .release-audit-facts {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
