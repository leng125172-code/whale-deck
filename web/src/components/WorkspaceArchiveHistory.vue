<script setup lang="ts">
import { onUnmounted, ref } from 'vue'
import {
  verifiedReceipt,
  workspaceArchives,
  type WorkspaceArchive,
} from '@/services/workspaceArchives'

const props = defineProps<{ workspaceId: string }>()
const open = ref(false)
const busy = ref(false)
const error = ref(false)
const rows = ref<WorkspaceArchive[]>([])
const next = ref<string | null>(null)
const pages = ref<(string | null)[]>([])
let current: AbortController | undefined

function close() {
  current?.abort()
  open.value = false
  rows.value = []
  next.value = null
  pages.value = []
}
onUnmounted(close)

async function load(path: (string | null)[]) {
  current?.abort()
  const request = new AbortController()
  current = request
  open.value = busy.value = true
  error.value = false
  rows.value = []
  next.value = null
  try {
    const data = await workspaceArchives.history(
      props.workspaceId,
      path[path.length - 1] ?? null,
      request.signal,
    )
    if (request.signal.aborted) return
    if (
      !Array.isArray(data.items) ||
      data.items.length > 10 ||
      new Set(data.items.map((row) => row.archiveId)).size !== data.items.length ||
      data.items.some(
        (row) =>
          row.workspaceId !== props.workspaceId ||
          !row.completedAtUtc ||
          !Number.isFinite(Date.parse(row.completedAtUtc)) ||
          path.includes(row.archiveId),
      ) ||
      (data.nextBefore != null && data.nextBefore !== data.items[data.items.length - 1]?.archiveId)
    )
      throw new Error('Invalid archive history')
    pages.value = path
    rows.value = data.items
    next.value = data.nextBefore
  } catch {
    if (!request.signal.aborted) error.value = true
  } finally {
    if (!request.signal.aborted) busy.value = false
  }
}
function summary(row: WorkspaceArchive) {
  if (row.state === 'Canceled') return '已取消'
  if (row.state !== 'Succeeded') return '未完成归档'
  const proof = verifiedReceipt(row)
  return proof
    ? '归档时已校验，' + proof.archiveBytes.toLocaleString() + ' 字节'
    : '回执不一致或缺失'
}
</script>

<template>
  <section aria-label="归档历史" class="history">
    <el-button v-if="!open" @click="load([null])">查看归档历史</el-button>
    <template v-else>
      <el-button @click="close">收起归档历史</el-button>
      <el-button :disabled="busy" @click="load([null])">刷新历史</el-button>
      <p v-if="busy" role="status">正在读取归档历史…</p>
      <p v-else-if="error" role="alert">无法读取归档历史，请刷新重试。</p>
      <p v-else-if="!rows.length">还没有已结束的归档任务。</p>
      <template v-else>
        <ol>
          <li v-for="row in rows" :key="row.archiveId">
            <strong>{{ summary(row) }}</strong>
            <time :datetime="row.completedAtUtc!">{{
              new Date(row.completedAtUtc!).toLocaleString()
            }}</time>
            <code>{{ row.archiveId }}</code>
          </li>
        </ol>
        <el-button v-if="pages.length > 1" @click="load(pages.slice(0, -1))">上一页</el-button>
        <el-button v-if="next" @click="load([...pages, next])">下一页</el-button>
      </template>
    </template>
  </section>
</template>
<style scoped>
.history {
  margin-top: 1rem;
}
ol {
  padding: 0;
  list-style: none;
}
li {
  display: grid;
  gap: 4px;
  padding: 10px 0;
  border-bottom: 1px solid var(--el-border-color-lighter);
  overflow-wrap: anywhere;
}
time,
code {
  color: var(--el-text-color-regular);
  font-size: 13px;
}
</style>
