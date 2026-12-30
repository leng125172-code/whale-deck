<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import WorkspaceRestoreTask from './WorkspaceRestoreTask.vue'
import WorkspaceRestoreLookup from './WorkspaceRestoreLookup.vue'
import { ApiError } from '@/services/apiClient'
import { validDirectoryId } from '@/services/containerDirectories'
import {
  verifiedReceipt,
  workspaceArchives,
  type WorkspaceArchive,
} from '@/services/workspaceArchives'

const props = defineProps<{
  workspaceId: string
  allowRestoreLookup?: boolean
  epoch?: number
  blocked?: boolean
}>()
const emit = defineEmits<{ denied: [failure: ApiError] }>()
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
watch(() => props.workspaceId, close)
onUnmounted(close)

function denied(failure: ApiError) {
  close()
  emit('denied', failure)
}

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
          !validDirectoryId(row.archiveId) ||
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
  } catch (failure) {
    if (request.signal.aborted) return
    if (failure instanceof ApiError && [401, 403, 404].includes(failure.status)) {
      denied(failure)
      return
    }
    error.value = true
  } finally {
    if (!request.signal.aborted) busy.value = false
  }
}
const records = computed(() =>
  rows.value.map((row) => ({
    id: row.archiveId,
    finished: row.completedAtUtc!,
    canceled: row.state === 'Canceled',
    succeeded: row.state === 'Succeeded',
    proof: verifiedReceipt(row),
  })),
)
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
          <li v-for="row in records" :key="row.id">
            <strong v-if="row.proof"
              >归档时已校验，{{ row.proof.archiveBytes.toLocaleString() }} 字节</strong
            >
            <strong v-else-if="row.succeeded">回执不一致或缺失</strong>
            <strong v-else>{{ row.canceled ? '已取消' : '未完成归档' }}</strong>
            <time :datetime="row.finished">{{ new Date(row.finished).toLocaleString() }}</time>
            <code>{{ row.id }}</code>
            <details v-if="row.proof">
              <summary>查看归档校验值</summary>
              <p>以下 SHA-256 记录于归档时，未重新读取磁盘。</p>
              <dl>
                <dt>归档文件</dt>
                <dd>
                  <code>{{ row.proof.archiveSha256 }}</code>
                </dd>
                <dt>文件索引</dt>
                <dd>
                  <code>{{ row.proof.archiveIndexSha256 }}</code>
                </dd>
                <dt>校验回执</dt>
                <dd>
                  <code>{{ row.proof.receiptSha256 }}</code>
                </dd>
              </dl>
            </details>
            <WorkspaceRestoreTask
              v-if="allowRestoreLookup && row.proof && epoch !== undefined"
              :workspace-id="workspaceId"
              :archive-id="row.id"
              :epoch="epoch"
              :blocked="!!blocked"
              :receipt="row.proof.receiptSha256"
              @denied="denied"
            />
            <WorkspaceRestoreLookup
              v-if="allowRestoreLookup && row.proof"
              :workspace-id="workspaceId"
              :archive-id="row.id"
              @denied="denied"
            />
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
summary {
  cursor: pointer;
  color: var(--el-color-primary);
}
dd {
  margin: 0 0 8px;
}
code {
  user-select: all;
}
time,
code {
  color: var(--el-text-color-regular);
  font-size: 13px;
}
</style>
