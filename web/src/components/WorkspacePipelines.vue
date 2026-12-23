<script setup lang="ts">
import { ElCard } from 'element-plus'
import { computed, ref, watch } from 'vue'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import {
  developmentWorkspaces as api,
  workspaceError,
  type RunInput,
  type WorkspacePipeline,
  type WorkspacePipelineStep,
} from '@/services/developmentWorkspaces'

const props = defineProps<{
  workspaceId: string
  pipelineId?: string
  enabled: boolean
  tasks: Array<{ key: string; label: string; input: RunInput }>
}>()
const emit = defineEmits<{ denied: [failure: unknown] }>()
const pipelines = ref<WorkspacePipeline[]>([])
const steps = ref<Array<{ key: string; taskKey: string; dependsOn: string[] }>>([])
const isolatedParallel = ref(false)
const pending = ref<{
  key: string
  steps: WorkspacePipelineStep[]
  isolatedParallel: boolean
} | null>(null)
const submitting = ref(false)
const loading = ref(false)
const error = ref('')
const active = computed(() => pipelines.value.some((pipeline) => !pipeline.completedAtUtc))
const editable = computed(
  () => props.enabled && !active.value && !pending.value && !submitting.value,
)
const canSubmit = computed(
  () =>
    props.enabled &&
    !submitting.value &&
    (pending.value ||
      (!active.value &&
        steps.value.length > 0 &&
        steps.value.every((step) => props.tasks.some((task) => task.key === step.taskKey)))),
)
let lifetime: AbortController
let sequence = 0

watch(
  () => [props.workspaceId, props.pipelineId],
  (_, previous, onCleanup) => {
    const controller = new AbortController()
    lifetime = controller
    pipelines.value = []
    steps.value = []
    pending.value = null
    isolatedParallel.value = false
    submitting.value = loading.value = false
    error.value = ''
    sequence = 0
    const timer = window.setInterval(() => {
      if (active.value && document.visibilityState === 'visible') void refresh()
    }, 3500)
    onCleanup(() => {
      controller.abort()
      window.clearInterval(timer)
    })
    if (previous || props.workspaceId) void refresh()
  },
  { immediate: true },
)

const states = new Map([
  ['Queued', '排队中'],
  ['Running', '运行中'],
  ['Waiting', '待执行'],
  ['Succeeded', '成功'],
  ['Failed', '失败'],
  ['Canceled', '已取消'],
  ['Skipped', '已跳过'],
])
const reasons = new Map([
  ['Canceled', '流水线已取消'],
  ['DependencyFailed', '前置步骤未成功'],
  ['WorkspaceUnavailable', '空间状态或授权已变化'],
])

function addStep() {
  const previous = steps.value[steps.value.length - 1]
  steps.value.push({
    key: 'step-' + ++sequence,
    taskKey: props.tasks[0]?.key ?? '',
    dependsOn: previous && !isolatedParallel.value ? [previous.key] : [],
  })
}

function removeStep(key: string) {
  steps.value = steps.value
    .filter((step) => step.key !== key)
    .map((step) => ({
      ...step,
      dependsOn: step.dependsOn.filter((dependency) => dependency !== key),
    }))
}

function fail(failure: unknown, signal: AbortSignal) {
  if (signal.aborted) return
  if (failure instanceof ApiError && [401, 403, 404].includes(failure.status)) {
    pipelines.value = []
    if (props.pipelineId && failure.status === 404) {
      error.value = '找不到这条流水线，请返回运行记录查看。'
      return
    }
    emit('denied', failure)
  }
  error.value = workspaceError(failure)
}

async function refresh() {
  if (loading.value || submitting.value) return
  const signal = lifetime.signal
  loading.value = true
  try {
    const target = props.pipelineId
    const items = target
      ? [await api.pipeline(props.workspaceId, target, signal)]
      : await api.listPipelines(props.workspaceId, signal)
    if (signal.aborted) return
    if (
      items.some(
        (item) => item.workspaceId !== props.workspaceId || (target && item.pipelineId !== target),
      )
    ) {
      pipelines.value = []
      error.value = '流水线与当前页面不匹配，请刷新后重试。'
      return
    }
    pipelines.value = items
    error.value = ''
  } catch (failure) {
    fail(failure, signal)
  } finally {
    if (!signal.aborted) loading.value = false
  }
}

async function submit() {
  if (!canSubmit.value || loading.value) return
  const signal = lifetime.signal
  if (!pending.value) {
    const payload = steps.value.map((step) => {
      const task = props.tasks.find((item) => item.key === step.taskKey)!
      return { key: step.key, ...task.input, dependsOn: [...step.dependsOn] }
    })
    pending.value = {
      key: createIdempotencyKey(),
      steps: payload,
      isolatedParallel: isolatedParallel.value,
    }
  }
  const request = pending.value
  submitting.value = true
  error.value = ''
  try {
    const pipeline = await api.queuePipeline(
      props.workspaceId,
      request.steps,
      request.isolatedParallel,
      request.key,
      signal,
    )
    if (signal.aborted) return
    pipelines.value = [
      pipeline,
      ...pipelines.value.filter((item) => item.pipelineId !== pipeline.pipelineId),
    ]
    pending.value = null
    steps.value = []
    isolatedParallel.value = false
  } catch (failure) {
    if (
      !signal.aborted &&
      failure instanceof ApiError &&
      ([400, 401, 403, 404, 409].includes(failure.status) ||
        failure.problem.code === 'WORKSPACE_PIPELINE_PARALLEL_UNAVAILABLE')
    )
      pending.value = null
    fail(failure, signal)
  } finally {
    if (!signal.aborted) submitting.value = false
  }
}

async function cancel(pipeline: WorkspacePipeline) {
  if (
    !pipelines.value.includes(pipeline) ||
    pipeline.workspaceId !== props.workspaceId ||
    pipeline.completedAtUtc ||
    pipeline.cancellationRequested ||
    submitting.value ||
    loading.value
  )
    return
  const signal = lifetime.signal
  submitting.value = true
  try {
    const current = await api.cancelPipeline(props.workspaceId, pipeline.pipelineId, signal)
    if (!signal.aborted) {
      if (current.workspaceId !== props.workspaceId || current.pipelineId !== pipeline.pipelineId) {
        pipelines.value = []
        error.value = '无法确认取消结果，请刷新流水线。'
        return
      }
      pipelines.value = pipelines.value.map((item) =>
        item.pipelineId === current.pipelineId ? current : item,
      )
      error.value = ''
    }
  } catch (failure) {
    fail(failure, signal)
  } finally {
    if (!signal.aborted) submitting.value = false
  }
}
</script>

<template>
  <el-card shadow="never">
    <section aria-labelledby="workspace-pipelines-title">
      <header class="pipeline-actions">
        <h2 id="workspace-pipelines-title">{{ pipelineId ? '流水线详情' : '开发流水线' }}</h2>
        <el-button :loading="loading" @click="refresh">刷新流水线</el-button>
      </header>
      <el-alert v-if="error" :title="error" type="error" :closable="false" show-icon />
      <template v-if="!pipelineId && enabled && tasks.length">
        <el-checkbox
          v-model="isolatedParallel"
          :disabled="!editable"
          aria-describedby="pipeline-mode-help"
        >
          并行运行独立步骤
        </el-checkbox>
        <p v-if="isolatedParallel" id="pipeline-mode-help">
          同时运行最多两个步骤。每个步骤使用启动时的源码副本，前置依赖只决定执行顺序。
        </p>
        <ol v-if="steps.length" class="pipeline-steps">
          <li v-for="(step, index) in steps" :key="step.key">
            <span>步骤 {{ step.key.slice(5) }}</span>
            <el-select
              v-model="step.taskKey"
              :aria-label="'步骤 ' + step.key.slice(5) + ' 的任务'"
              :disabled="!editable"
            >
              <el-option
                v-for="task in tasks"
                :key="task.key"
                :label="task.label"
                :value="task.key"
              />
            </el-select>
            <el-select
              v-if="index > 0"
              v-model="step.dependsOn"
              multiple
              :aria-label="'步骤 ' + step.key.slice(5) + ' 的前置步骤'"
              placeholder="无前置步骤"
              :disabled="!editable"
            >
              <el-option
                v-for="earlier in steps.slice(0, index)"
                :key="earlier.key"
                :label="'步骤 ' + earlier.key.slice(5)"
                :value="earlier.key"
              />
            </el-select>
            <el-button :disabled="!editable" @click="removeStep(step.key)">移除</el-button>
          </li>
        </ol>
        <div class="pipeline-actions">
          <el-button :disabled="!editable || steps.length >= 16" @click="addStep"
            >添加步骤</el-button
          >
          <el-button
            type="primary"
            :disabled="!canSubmit || loading"
            :loading="submitting"
            @click="submit"
          >
            {{ pending ? '使用原请求重试' : '提交流水线' }}
          </el-button>
        </div>
      </template>
      <ul v-if="pipelines.length" class="pipeline-results">
        <li v-for="pipeline in pipelines" :key="pipeline.pipelineId">
          <header class="pipeline-actions">
            <RouterLink
              v-if="!pipelineId"
              :to="{
                name: 'development-workspace-pipeline',
                params: { workspaceId, pipelineId: pipeline.pipelineId },
              }"
              >查看详情</RouterLink
            >
            <code v-if="pipelineId">{{ pipeline.pipelineId }}</code>
            <span v-if="pipeline.isolatedParallel">隔离并行</span>
            <el-tag effect="plain">
              {{
                !pipeline.completedAtUtc && pipeline.cancellationRequested
                  ? '正在取消'
                  : states.get(pipeline.state)
              }}
            </el-tag>
            <time :datetime="pipeline.createdAtUtc"
              ><template v-if="pipelineId">提交于 </template
              >{{ new Date(pipeline.createdAtUtc).toLocaleString() }}</time
            >
            <time v-if="pipelineId && pipeline.completedAtUtc" :datetime="pipeline.completedAtUtc">
              结束于 {{ new Date(pipeline.completedAtUtc).toLocaleString() }}
            </time>
            <el-button
              v-if="!pipeline.completedAtUtc && !pipeline.cancellationRequested"
              type="danger"
              plain
              :disabled="submitting || loading"
              @click="cancel(pipeline)"
              >取消流水线</el-button
            >
          </header>
          <ol class="pipeline-steps">
            <li v-for="step in pipeline.steps" :key="step.key">
              <code v-if="pipelineId">{{ step.key }}</code>
              <RouterLink
                v-if="step.runId"
                :to="{
                  name: 'development-workspace-runs',
                  params: { workspaceId, runId: step.runId },
                }"
                >{{ step.runtime }} · {{ step.task }}</RouterLink
              >
              <span v-else>{{ step.runtime }} · {{ step.task }}</span>
              <el-tag effect="plain">{{ states.get(step.state) }}</el-tag>
              <span v-if="step.dependsOn.length"
                >{{ pipelineId ? '依赖' : step.key + ' 依赖' }}
                {{ step.dependsOn.join('、') }}</span
              >
              <span v-if="step.skipReason">{{ reasons.get(step.skipReason) }}</span>
              <span v-if="step.exitCode != null">退出码 {{ step.exitCode }}</span>
            </li>
          </ol>
        </li>
      </ul>
    </section>
  </el-card>
</template>

<style scoped>
.pipeline-actions,
.pipeline-steps li {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}
.pipeline-results code,
.pipeline-results span,
.pipeline-results time {
  overflow-wrap: anywhere;
}
.pipeline-actions h2 {
  margin: 0;
  margin-inline-end: auto;
  font-size: 16px;
}
.pipeline-steps,
.pipeline-results {
  display: grid;
  gap: 8px;
  padding-inline-start: 16px;
}
.pipeline-steps .el-select {
  width: min(180px, 100%);
}
</style>
