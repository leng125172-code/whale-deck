<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue'
import { ApiError } from '@/services/apiClient'
import { validDirectoryId } from '@/services/containerDirectories'
import { developmentWorkspaces, type LifecycleEntry } from '@/services/developmentWorkspaces'

const props = defineProps<{ workspaceId: string }>()
const emit = defineEmits<{ denied: [failure: ApiError] }>()
const labels = { Queued: '排队中', Running: '处理中', Succeeded: '已完成' }
const rows = ref<LifecycleEntry[]>([])
const cursors = ref<string[]>([])
const next = ref<string | null>(null)
const open = ref(false)
const busy = ref(false)
const failed = ref(false)
let pending: AbortController | undefined

function close() {
  pending?.abort()
  rows.value = []
  cursors.value = []
  next.value = null
  open.value = false
  busy.value = false
}
onBeforeUnmount(close)

async function load(path: string[]) {
  pending?.abort()
  const request = new AbortController()
  pending = request
  open.value = busy.value = true
  rows.value = []
  next.value = null
  failed.value = false
  try {
    const data = await developmentWorkspaces.lifecycleHistory(
      props.workspaceId,
      path[path.length - 1] ?? null,
      request.signal,
    )
    if (request.signal.aborted) return
    const items = data.items
    if (
      data.workspaceId !== props.workspaceId ||
      !Array.isArray(items) ||
      items.length > 10 ||
      new Set(items.map((row) => row.operationId)).size !== items.length ||
      items.some(
        (row) =>
          !validDirectoryId(row.operationId) ||
          path.includes(row.operationId) ||
          !['stop', 'resume'].includes(row.action) ||
          !Object.keys(labels).includes(row.state) ||
          !Number.isFinite(Date.parse(row.createdAtUtc)) ||
          (row.state === 'Succeeded'
            ? !row.completedAtUtc || !Number.isFinite(Date.parse(row.completedAtUtc))
            : !!row.completedAtUtc),
      ) ||
      (data.nextBefore != null &&
        (items.length !== 10 || data.nextBefore !== items[items.length - 1]?.operationId))
    )
      throw new Error('Invalid lifecycle history')
    rows.value = items
    cursors.value = path
    next.value = data.nextBefore
  } catch (failure) {
    if (request.signal.aborted) return
    if (failure instanceof ApiError && [401, 403, 404].includes(failure.status)) {
      close()
      emit('denied', failure)
      return
    }
    failed.value = true
  } finally {
    if (!request.signal.aborted) busy.value = false
  }
}
</script>
<template>
  <section aria-label="启停记录">
    <el-button text @click="open ? close() : load([])">{{
      open ? '收起启停记录' : '查看启停记录'
    }}</el-button>
    <template v-if="open">
      <p v-if="busy" role="status">正在读取启停记录…</p>
      <p v-else-if="failed" role="alert">无法读取启停记录，请刷新后重试。</p>
      <p v-else-if="!rows.length">暂无启停记录。</p>
      <ol v-else>
        <li v-for="row in rows" :key="row.operationId">
          <strong>{{ row.action === 'stop' ? '停用' : '恢复' }} · {{ labels[row.state] }}</strong>
          <div>提交于 {{ new Date(row.createdAtUtc).toLocaleString() }}</div>
          <div v-if="row.completedAtUtc">
            完成于 {{ new Date(row.completedAtUtc).toLocaleString() }}
          </div>
          <code>{{ row.operationId }}</code>
        </li>
      </ol>
      <div class="history-actions">
        <el-button :disabled="busy" @click="load([])">刷新记录</el-button>
        <el-button v-if="cursors.length" :disabled="busy" @click="load(cursors.slice(0, -1))"
          >上一页</el-button
        >
        <el-button v-if="next" :disabled="busy" @click="load([...cursors, next])">下一页</el-button>
      </div>
    </template>
  </section>
</template>
<style scoped>
ol {
  padding-inline-start: 1.5rem;
}
li {
  padding-block: 0.5rem;
  border-top: 1px solid var(--el-border-color-lighter);
  overflow-wrap: anywhere;
}
.history-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 0.5rem;
}
.history-actions :deep(.el-button + .el-button) {
  margin-left: 0;
}
</style>
