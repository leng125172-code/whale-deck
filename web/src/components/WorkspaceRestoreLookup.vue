<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import { ApiError } from '@/services/apiClient'
import { validDirectoryId } from '@/services/containerDirectories'
import { workspaceArchives } from '@/services/workspaceArchives'

const props = defineProps<{ workspaceId: string; archiveId: string }>()
const emit = defineEmits<{ denied: [failure: ApiError] }>()
const labels = new Map([
  ['Pending', '等待执行'],
  ['Running', '正在恢复'],
  ['Interrupted', '恢复中断'],
  ['Succeeded', '试恢复成功'],
  ['Cleaning', '正在清理副本'],
  ['Cancelled', '试恢复已取消'],
  ['Cleaned', '副本已清理'],
])
const open = ref(false)
const task = ref('')
const hash = ref('')
const busy = ref(false)
const error = ref('')
const result = ref('')
const valid = computed(
  () =>
    validDirectoryId(task.value) &&
    task.value !== props.archiveId &&
    /^[a-f0-9]{64}$/.test(hash.value),
)
let current: AbortController | undefined

function reset() {
  current?.abort()
  busy.value = false
  result.value = error.value = ''
}
function close() {
  reset()
  open.value = false
  task.value = hash.value = ''
}
watch([task, hash], reset, { flush: 'sync' })
watch(() => [props.workspaceId, props.archiveId], close)
onUnmounted(close)

async function lookup() {
  if (!valid.value || busy.value) return
  reset()
  const request = new AbortController()
  current = request
  busy.value = true
  try {
    const reply = await workspaceArchives.observeRestore(
      props.workspaceId,
      props.archiveId,
      task.value,
      hash.value,
      request.signal,
    )
    if (request.signal.aborted) return
    const label = labels.get(reply.status)
    if (reply.archiveId !== props.archiveId || reply.taskId !== task.value || !label) {
      error.value = '无法确认返回的任务，请重新查询。'
      return
    }
    result.value = label
  } catch (failure) {
    if (request.signal.aborted) return
    if (failure instanceof ApiError && [401, 403, 404].includes(failure.status)) {
      close()
      emit('denied', failure)
      return
    }
    error.value = '查询失败，请核对试恢复回执后重试。'
  } finally {
    if (!request.signal.aborted) busy.value = false
  }
}
</script>

<template>
  <div>
    <el-button link type="primary" :aria-expanded="open" @click="open ? close() : (open = true)">
      {{ open ? '收起试恢复查询' : '查询试恢复进度' }}
    </el-button>
    <form v-if="open" aria-label="试恢复进度" autocomplete="off" @submit.prevent="lookup">
      <p>请填写试恢复提交回执中的任务编号和请求摘要。</p>
      <el-input v-model.trim="task" aria-label="试恢复任务编号" placeholder="任务编号（UUID）" />
      <el-input v-model.trim="hash" aria-label="试恢复请求摘要" placeholder="请求摘要（SHA-256）" />
      <el-button native-type="submit" :disabled="!valid" :loading="busy">查询进度</el-button>
      <span v-if="result" role="status">{{ result }}</span>
      <span v-if="error" role="alert">{{ error }}</span>
    </form>
  </div>
</template>

<style scoped>
form {
  display: grid;
  gap: 8px;
  grid-template-columns: minmax(0, 1fr);
  max-width: 38rem;
}
p {
  margin: 0;
  color: var(--el-text-color-regular);
}
.el-button {
  justify-self: start;
}
</style>
