<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import {
  phases,
  restoreClient,
  validRestore,
  type Action,
  type Restore,
} from '@/services/workspaceRestores'

const props = defineProps<{
  workspaceId: string
  archiveId: string
  receipt: string
  epoch: number
  blocked: boolean
}>()
const emit = defineEmits<{ denied: [failure: ApiError] }>()
const actions: Record<Action, [string, string]> = {
  begin: ['开始试恢复', '将归档恢复到独立副本，原工作空间保持不变。清理副本后才会释放配额。'],
  recover: ['继续试恢复', '从中断处继续恢复这个副本。'],
  cancel: ['取消试恢复', '放弃本次恢复并清理未完成的副本。原归档保留。'],
  cleanup: ['清理试恢复副本', '删除这个副本并释放配额。原归档和工作空间保留。'],
  authorize: ['重新授权', '允许后台用当前账号的权限继续执行此任务。'],
}
const open = ref(false),
  busy = ref(false),
  error = ref(''),
  selected = ref<Action>(),
  task = ref<Restore | null>(null)
let controller: AbortController | undefined, key: string | undefined
const choices = computed<Action[]>(() => {
  if (busy.value || error.value || props.blocked) return []
  const t = task.value
  if (!t || t.phase === 'Released')
    return Number.isSafeInteger(props.epoch) && props.epoch >= 2 && props.epoch % 2 === 0
      ? ['begin']
      : []
  if (t.authorizationRequired) return ['authorize']
  if (t.phase === 'Interrupted') return ['recover', 'cancel']
  return t.phase === 'Succeeded' ? ['cleanup'] : []
})
function close() {
  controller?.abort()
  key = undefined
  open.value = busy.value = false
  error.value = ''
  selected.value = undefined
  task.value = null
}
watch(
  () => [props.workspaceId, props.archiveId, props.receipt, props.epoch, props.blocked],
  close,
  { flush: 'sync' },
)
onUnmounted(close)
async function request(action?: Action) {
  if (busy.value || (action && (selected.value !== action || !choices.value.includes(action))))
    return
  const previous = task.value
  const api = restoreClient(props.workspaceId, props.archiveId)
  controller = new AbortController()
  const { signal } = controller
  open.value = busy.value = true
  error.value = ''
  selected.value = undefined
  try {
    let reply: Restore | null | undefined
    if (!action) reply = await api.latest(signal)
    else if (action === 'begin') {
      key ??= createIdempotencyKey()
      reply = await api.begin(props.epoch, props.receipt, key, signal)
    } else if (previous) reply = await api.change(previous, action, signal)
    if (signal.aborted) return
    if (
      (action && !reply) ||
      (previous && !reply) ||
      (reply != null && !validRestore(reply, props.archiveId)) ||
      (previous && reply?.taskId === previous.taskId && reply.version < previous.version) ||
      (action &&
        action !== 'begin' &&
        (!previous ||
          !reply ||
          reply.taskId !== previous.taskId ||
          reply.version <= previous.version ||
          reply.requestSha256 !== previous.requestSha256))
    )
      throw new Error('Invalid restore response')
    task.value = reply ?? null
    if (reply && (action === 'begin' || reply.phase !== 'Released')) key = undefined
  } catch (failure) {
    if (signal.aborted) return
    if (failure instanceof ApiError && [401, 403, 404].includes(failure.status)) {
      close()
      emit('denied', failure)
      return
    }
    error.value =
      failure instanceof ApiError && failure.status === 409
        ? '工作空间或任务状态已变化，请刷新后再操作。'
        : action
          ? '暂时无法确认操作结果，请刷新任务。'
          : '无法读取试恢复任务，请刷新重试。'
  } finally {
    if (!signal.aborted) busy.value = false
  }
}
</script>

<template>
  <section aria-label="试恢复任务">
    <el-button link type="primary" :aria-expanded="open" @click="open ? close() : request()">{{
      open ? '收起试恢复任务' : '管理试恢复'
    }}</el-button>
    <template v-if="open">
      <el-button link :disabled="busy" @click="request()">刷新任务</el-button>
      <p v-if="busy" role="status">正在核对任务…</p>
      <p v-else-if="error" role="alert">{{ error }}</p>
      <template v-else>
        <template v-if="task">
          <p role="status">
            {{ task.authorizationRequired ? '需要重新授权' : phases[task.phase] }}
          </p>
          <code>{{ task.taskId }}</code>
          <details v-if="task.requestSha256">
            <summary>请求摘要</summary>
            <code>{{ task.requestSha256 }}</code>
          </details>
          <p v-if="task.errorCode && !task.authorizationRequired && task.phase !== 'Interrupted'">
            后台暂未完成操作，请稍后刷新任务。
          </p>
        </template>
        <p v-else>这份归档还没有试恢复记录。</p>
        <p v-if="blocked">请先处理进行中的归档或退役任务。</p>
        <template v-if="selected && choices.includes(selected)">
          <p>{{ actions[selected][1] }}</p>
          <el-button
            :type="selected === 'cleanup' || selected === 'cancel' ? 'danger' : 'primary'"
            @click="request(selected)"
            >确认{{ actions[selected][0] }}</el-button
          >
          <el-button @click="selected = undefined">返回</el-button>
        </template>
        <el-button
          v-for="action in selected ? [] : choices"
          :key="action"
          @click="selected = action"
          >{{ actions[action][0] }}</el-button
        >
      </template>
    </template>
  </section>
</template>
<style scoped>
section {
  overflow-wrap: anywhere;
  min-width: 0;
}
code {
  user-select: all;
}
p {
  margin: 6px 0;
}
summary {
  cursor: pointer;
  color: var(--el-color-primary);
}
</style>
