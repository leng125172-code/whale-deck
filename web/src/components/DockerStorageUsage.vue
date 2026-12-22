<script setup lang="ts">
import { onUnmounted, ref } from 'vue'
import { apiRequest } from '@/services/apiClient'
import type { ManagedResource } from '@/services/contracts'
import { formatBytes } from '@/services/displayUnits'

const request = new AbortController()
const rows = ref<ManagedResource[]>([])
const error = ref('')
const loading = ref(false)
let retry: number | undefined
let deadline = 0

async function read() {
  try {
    const result = await apiRequest<ManagedResource[]>('host/docker-usage', {
      cache: 'no-store',
      signal: request.signal,
    })
    if (request.signal.aborted) return
    if (result.some((row) => row.state === 'Running')) {
      if (Date.now() >= deadline) throw new Error('统计超时，请稍后再试。')
      retry = window.setTimeout(read, 2000)
      return
    }
    rows.value = result.filter((row) => row.name === 'images' || row.name === 'build-cache')
    if (!rows.value.length) throw new Error('未能读取 Docker 占用，请检查 Docker 服务或稍后重试。')
  } catch (reason) {
    error.value = reason instanceof Error ? reason.message : 'Docker 统计失败'
  }
  loading.value = false
}

function start() {
  if (loading.value) return
  loading.value = true
  error.value = ''
  rows.value = []
  deadline = Date.now() + 130000
  void read()
}

onUnmounted(() => {
  window.clearTimeout(retry)
  request.abort()
})
</script>

<template>
  <section class="panel docker-usage" aria-label="Docker 空间">
    <header>
      <h2>Docker 空间</h2>
      <el-button :loading="loading" @click="start">{{ loading ? '统计中' : '查看占用' }}</el-button>
    </header>
    <p v-if="loading">镜像较多时可能需要两分钟，离开页面后可重新查看。</p>
    <el-alert v-if="error" type="error" :title="error" :closable="false" />
    <article v-for="row in rows" :key="row.id">
      <strong>{{ row.name === 'images' ? '镜像' : '构建缓存' }}</strong>
      <template v-if="row.state === 'Complete'">
        <span>{{ formatBytes(row.attributes.sizeBytes) }}（{{ row.attributes.count }} 项）</span>
        <span v-if="row.attributes.activeCount">使用中 {{ row.attributes.activeCount }} 项</span>
        <span v-if="row.attributes.sharedBytes"
          >其中共享 {{ formatBytes(row.attributes.sharedBytes) }}</span
        >
        <span>预计可回收 {{ formatBytes(row.attributes.reclaimableBytes) }}</span>
      </template>
      <span v-else>未获取到统计</span>
    </article>
    <p>
      镜像和构建缓存可能共用存储层，两项不能直接相加。Docker 估算的可回收空间可能包含要保留的镜像。
    </p>
    <p v-if="rows[0]?.attributes.sampledAt">
      统计时间 {{ new Date(rows[0].attributes.sampledAt).toLocaleString() }}，结果保留 1 分钟。
    </p>
  </section>
</template>

<style scoped>
.docker-usage {
  min-width: 0;
  padding: 18px 20px;
  overflow-wrap: anywhere;
}
header,
article {
  display: flex;
  align-items: center;
  gap: 8px 18px;
  flex-wrap: wrap;
}
header {
  justify-content: space-between;
}
h2 {
  font-size: 16px;
  font-weight: 500;
  margin: 0;
}
article {
  font-size: 14px;
  border-top: 1px solid var(--el-border-color-lighter);
  padding-top: 12px;
  margin-top: 14px;
}
article strong {
  min-width: 70px;
}
p {
  font-size: 13px;
  line-height: 1.6;
  color: var(--el-text-color-regular);
  margin: 8px 0 0;
}
@media (max-width: 600px) {
  article {
    display: grid;
  }
}
</style>
