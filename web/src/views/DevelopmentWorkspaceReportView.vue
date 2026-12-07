<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { ElCard, ElMessage } from 'element-plus'
import WorkspaceResourceTrend from '@/components/WorkspaceResourceTrend.vue'
import { ApiError } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { copyText } from '@/services/clipboard'
import {
  readRunReport,
  workspaceError,
  workspacePath,
  type RunReport,
  type RunReportFormat,
} from '@/services/developmentWorkspaces'

const route = useRoute()
const id = computed(() => String(route.params.workspaceId ?? ''))
const runId = computed(() => String(route.params.runId ?? ''))
const report = ref<RunReport | null>(null)
const digest = ref('')
const error = ref('')
const loading = ref(false)
const downloading = ref(false)
let lifetime: AbortController

watch(
  () => [id.value, runId.value, authSession.user.value?.subject],
  (_, __, onCleanup) => {
    const controller = new AbortController()
    lifetime = controller
    onCleanup(() => controller.abort())
    loading.value = false
    downloading.value = false
    void load()
  },
  { immediate: true },
)

function failure(reason: unknown) {
  if (reason instanceof ApiError) {
    if ([401, 403, 404].includes(reason.status)) {
      report.value = null
      digest.value = ''
    }
    error.value = workspaceError(reason)
  } else if (
    reason instanceof Error &&
    ['报告完整性核验失败。', '报告超过下载上限。'].includes(reason.message)
  ) {
    error.value = reason.message
  } else error.value = '无法读取运行报告，请刷新后重试。'
}

async function load() {
  if (loading.value) return
  const signal = lifetime.signal
  const workspaceId = id.value
  const target = runId.value
  loading.value = true
  report.value = null
  digest.value = ''
  error.value = ''
  try {
    const result = await readRunReport(workspaceId, target, 'json', signal)
    if (signal.aborted) return
    const value = JSON.parse(
      new TextDecoder('utf-8', { fatal: true }).decode(result.bytes),
    ) as RunReport
    if (
      value.workspaceId !== workspaceId.toLowerCase() ||
      value.runId !== target.toLowerCase() ||
      !value.source ||
      !value.environment ||
      !Array.isArray(value.steps)
    )
      throw new Error('报告完整性核验失败。')
    report.value = value
    digest.value = result.digest
  } catch (reason) {
    if (!signal.aborted) failure(reason)
  } finally {
    if (!signal.aborted) loading.value = false
  }
}

const reportAttachments: Record<RunReportFormat, { type: string; suffix: string }> = {
  json: { type: 'application/json', suffix: '.json' },
  markdown: { type: 'text/markdown;charset=utf-8', suffix: '.md' },
  diagnostics: { type: 'application/zip', suffix: '-diagnostics.zip' },
}

async function download(format: RunReportFormat) {
  if (downloading.value || !report.value) return
  const signal = lifetime.signal
  const target = runId.value
  downloading.value = true
  error.value = ''
  try {
    const result = await readRunReport(id.value, target, format, signal)
    if (signal.aborted) return
    const { type, suffix } = reportAttachments[format]
    const url = URL.createObjectURL(new Blob([result.bytes], { type }))
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = `workspace-run-${target}${suffix}`
    anchor.click()
    window.setTimeout(() => URL.revokeObjectURL(url), 1000)
  } catch (reason) {
    if (!signal.aborted) failure(reason)
  } finally {
    if (!signal.aborted) downloading.value = false
  }
}

async function copyReproduction() {
  const script = report.value?.reproduction?.script
  if (!script) return
  try {
    await copyText(script)
    ElMessage.success('复现命令已复制')
  } catch {
    ElMessage.error('剪贴板不可用，请选中命令手动复制。')
  }
}

const states: Record<string, string> = {
  Succeeded: '成功',
  Failed: '失败',
  Canceled: '已取消',
  Unknown: '未知',
  Interrupted: '中断',
  TimedOut: '超时',
  Skipped: '跳过',
  Matched: '摘要匹配',
  Mismatch: '摘要不匹配',
  Missing: '缺失',
  Unverified: '无法核验',
  Present: '已采集',
  Rejected: '采集被拒绝',
  TooLarge: '超限',
  Unavailable: '不可用',
  IntegrityFailure: '完整性核验失败',
  Parsed: '已解析',
  Invalid: '格式无效',
  Unreadable: '无法读取',
  Inconsistent: '报告计数不一致',
  NoCases: '没有测试用例',
  NoCoverage: '没有可测量的覆盖率',
  TooComplex: '超出解析限制',
}
const label = (value: string) => states[value] ?? value
const observed = (value: boolean | null | undefined) =>
  value == null ? '未知' : value ? '是' : '否'
const clueLabels: Record<string, string> = {
  NoSpace: '磁盘空间不足',
  QuotaExceeded: '磁盘超出配额',
  OutOfMemory: '内存不足',
  RuntimeStartupFailure: '运行时启动失败',
  PermissionDenied: '权限不足',
  ResourceUnavailable: '资源暂不可用',
}
const resourceLabels: Record<string, string> = {
  'memory.peak:bytes': '内存峰值（字节）',
  'memory.events:oom': '内存耗尽事件',
  'memory.events:oom_kill': '内存耗尽终止',
  'memory.events:max': '内存达上限事件',
  'pids.events:max': '进程数达上限事件',
  'cpu.stat:usage_usec': 'CPU 累计消耗（微秒）',
  'cpu.stat:nr_throttled': 'CPU 限流次数',
  'cpu.stat:throttled_usec': 'CPU 限流时间（微秒）',
}
const diagnostics = computed(() => report.value?.diagnostics?.observations)
const coverageLabel = (metric: { covered: number; total: number } | null) =>
  metric?.total ? `${metric.covered}/${metric.total}` : '无可测量项'
</script>

<template>
  <section class="workspace-report" aria-labelledby="workspace-report-title">
    <header>
      <RouterLink :to="workspacePath">开发空间</RouterLink>
      <h1 id="workspace-report-title">运行报告</h1>
      <p>
        <code>{{ runId }}</code>
      </p>
    </header>
    <el-alert v-if="error" :title="error" :closable="false" type="error" show-icon />
    <el-button v-if="!report" :loading="loading" @click="load">重新读取</el-button>

    <template v-if="report">
      <el-card shadow="never">
        <template #header><strong>运行结论</strong></template>
        <dl>
          <dt>状态</dt>
          <dd>{{ label(report.outcome) }}</dd>
          <dt>退出码</dt>
          <dd>{{ report.exitCode ?? '未知' }}</dd>
          <dt>结算时间</dt>
          <dd>{{ new Date(report.finalizedAtUtc).toLocaleString() }}</dd>
          <dt>保留至</dt>
          <dd>{{ new Date(report.retainUntilUtc).toLocaleString() }}</dd>
          <dt>源码指纹</dt>
          <dd>
            <code>{{ report.source.fingerprint ?? '未知' }}</code>
          </dd>
          <dt>Git 提交</dt>
          <dd>
            <code>{{ report.source.gitCommit ?? '未知' }}</code>
          </dd>
          <dt>与导入内容不同</dt>
          <dd>{{ observed(report.source.dirty) }}</dd>
          <dt>运行期间工作树变化</dt>
          <dd>{{ observed(report.source.changedDuringRun) }}</dd>
          <dt>环境摘要</dt>
          <dd>
            <code>{{ report.environment.digest }}</code>
          </dd>
          <template v-for="tool in report.environment.tools" :key="tool.name">
            <dt>{{ tool.name }} 版本</dt>
            <dd>{{ tool.version }}</dd>
            <template v-if="tool.imageDigest">
              <dt>{{ tool.name }} 锁定镜像</dt>
              <dd>
                <code>{{ tool.imageDigest }}</code>
              </dd>
            </template>
          </template>
          <dt>报告 SHA-256</dt>
          <dd>
            <code>{{ digest }}</code>
          </dd>
        </dl>
        <section v-if="report.source.dependencyLocks" aria-label="启动时的依赖锁文件">
          <h3>启动时的依赖锁文件</h3>
          <dl v-if="report.source.dependencyLocks.files.length">
            <template v-for="lock in report.source.dependencyLocks.files" :key="lock.file">
              <dt>
                <code>{{ lock.file }}</code>
              </dt>
              <dd>
                <code>{{ lock.sha256 }}</code>
              </dd>
            </template>
          </dl>
          <p v-else-if="!report.source.dependencyLocks.limited">未发现受支持的依赖锁文件。</p>
          <p v-if="report.source.dependencyLocks.limited">部分候选未纳入报告。</p>
        </section>
        <div class="report-actions">
          <el-button :disabled="downloading" @click="download('json')">下载 JSON</el-button>
          <el-button :disabled="downloading" @click="download('markdown')">下载 Markdown</el-button>
          <el-button :disabled="downloading" @click="download('diagnostics')">下载诊断包</el-button>
        </div>
      </el-card>

      <el-card v-if="report.reproduction" shadow="never">
        <template #header><strong>空间内复现</strong></template>
        <p>核对源码指纹与环境摘要后，从开发空间根目录执行。</p>
        <dl>
          <dt>原任务</dt>
          <dd>{{ report.reproduction.runtime }} · {{ report.reproduction.task }}</dd>
          <dt>原任务预算</dt>
          <dd>
            {{ report.reproduction.cpuMillis }} 毫核 · {{ report.reproduction.memoryMiB }} MiB ·
            {{ report.reproduction.deadlineSeconds }} 秒
          </dd>
        </dl>
        <pre class="reproduction-command"><code>{{ report.reproduction.script }}</code></pre>
        <el-button @click="copyReproduction">复制复现命令</el-button>
      </el-card>

      <el-card v-if="report.diagnostics" shadow="never">
        <template #header><strong>运行诊断</strong></template>
        <template v-if="diagnostics">
          <dl>
            <dt>输出与扫描</dt>
            <dd>
              收到 {{ diagnostics.outputBytes }} 字节 · 已扫描 {{ diagnostics.scannedBytes }} 字节
            </dd>
            <template v-if="diagnostics.untrustedErrorCodes.length">
              <dt>输出中的错误代码</dt>
              <dd>{{ diagnostics.untrustedErrorCodes.join('、') }}</dd>
            </template>
            <template v-if="diagnostics.untrustedCategories.length">
              <dt>输出线索</dt>
              <dd>
                {{
                  diagnostics.untrustedCategories.map((item) => clueLabels[item] ?? item).join('、')
                }}
              </dd>
            </template>
            <template v-if="diagnostics.locations?.items.length">
              <dt>输出中的诊断位置</dt>
              <dd>
                <ul class="diagnostic-locations">
                  <li v-for="(location, index) in diagnostics.locations.items" :key="index">
                    {{ location.code }}
                    <code>{{ location.file }}:{{ location.line }}:{{ location.column }}</code>
                  </li>
                </ul>
              </dd>
            </template>
            <template v-if="diagnostics.stackFrames?.items.length">
              <dt>输出中的异常栈位置</dt>
              <dd>
                <ol class="diagnostic-locations">
                  <li
                    v-for="frame in diagnostics.stackFrames.items"
                    :key="`${frame.file}:${frame.line}:${frame.column}`"
                  >
                    <code
                      >{{ frame.file }}:{{ frame.line
                      }}{{ frame.column ? `:${frame.column}` : '' }}</code
                    >
                  </li>
                </ol>
              </dd>
            </template>
            <dt>资源采样次数</dt>
            <dd>{{ diagnostics.resourceSamples || '未知' }}</dd>
            <template v-for="(value, name) in diagnostics.resourceMaxima" :key="name">
              <dt>{{ resourceLabels[name] ?? name }}</dt>
              <dd>{{ value }}</dd>
            </template>
          </dl>
          <p v-if="diagnostics.scanLimited">
            达到扫描上限（{{ diagnostics.scanLimitBytes }} 字节）。
          </p>
          <p v-if="diagnostics.errorCodesLimited">错误代码列表已截断。</p>
          <p v-if="diagnostics.locations?.limited">诊断位置候选已截断。</p>
          <p v-if="diagnostics.stackFrames?.limited">异常栈位置候选已截断。</p>
          <WorkspaceResourceTrend
            v-if="diagnostics.resourceTimeline"
            :timeline="diagnostics.resourceTimeline"
          />
          <p v-if="report.outcome === 'TimedOut'">以上为超时前已采集的观测。</p>
        </template>
        <p v-else>没有可用的诊断观测。</p>
      </el-card>

      <el-card v-for="step in report.steps" :key="step.stepId" shadow="never">
        <template #header
          ><strong>{{ step.key }} · {{ label(step.outcome) }}</strong></template
        >
        <p v-if="!step.tests.length">此步骤没有测试工件。</p>
        <div v-for="test in step.tests" :key="test.artifactId" class="report-test">
          <el-tag effect="plain">{{ test.format }}</el-tag>
          <span>{{ label(test.integrity) }}</span>
          <span v-if="test.collection">{{ label(test.collection) }}</span>
          <span v-if="test.result">{{ label(test.result.state) }}</span>
          <p v-if="test.result?.counts">
            通过 {{ test.result.counts.passed }} · 失败 {{ test.result.counts.failed }} · 错误
            {{ test.result.counts.errors }} · 跳过 {{ test.result.counts.skipped }}
          </p>
          <p v-if="test.result?.coverage">
            行覆盖 {{ coverageLabel(test.result.coverage.lines) }} · 分支覆盖
            {{ coverageLabel(test.result.coverage.branches) }}
          </p>
        </div>
      </el-card>
    </template>
  </section>
</template>

<style scoped>
.workspace-report a {
  color: var(--el-color-primary);
}
.workspace-report a:hover {
  text-decoration: underline;
}
.workspace-report {
  display: grid;
  gap: 16px;
  overflow-wrap: anywhere;
}
.workspace-report h1 {
  margin: 10px 0 0;
}
.workspace-report header p,
.workspace-report dt {
  color: var(--el-text-color-secondary);
}
.workspace-report dl {
  display: grid;
  grid-template-columns: minmax(88px, max-content) minmax(0, 1fr);
  gap: 8px 16px;
}
.workspace-report dd {
  margin: 0;
}
.report-actions,
.report-test {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 10px;
}
.report-actions > .el-button {
  margin-left: 0;
}
.diagnostic-locations {
  margin: 0;
  padding-inline-start: 1em;
}
.reproduction-command {
  padding: 12px;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  background: var(--el-fill-color-light);
  border-radius: var(--el-border-radius-base);
}
.report-test p {
  flex-basis: 100%;
  margin: 4px 0 10px;
}
</style>
