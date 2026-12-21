<script setup lang="ts">
import { computed, onUnmounted, ref } from 'vue'
import { apiRequest } from '@/services/apiClient'
import type { ManagedResource } from '@/services/contracts'
import { formatBytes } from '@/services/displayUnits'

const request = new AbortController()
const rows = ref<ManagedResource[]>([])
const roots = computed(() =>
  rows.value
    .filter((item) => item.type === 'StorageRoot')
    .map((item) => ({
      ...item,
      children: rows.value.filter((child) => child.attributes.root === item.name),
    })),
)
const scanning = ref(false)
const error = ref('')
async function scan() {
  if (scanning.value) return
  scanning.value = true
  error.value = ''
  rows.value = []
  try {
    const result = await apiRequest<ManagedResource[]>('host/storage-directories', {
      signal: request.signal,
      cache: 'no-store',
    })
    if (!Array.isArray(result) || !result.some((item) => item.type === 'StorageRoot'))
      throw new Error('没有收到目录统计结果')
    rows.value = result
  } catch (reason) {
    error.value = reason instanceof Error ? reason.message : '目录检查失败'
  } finally {
    scanning.value = false
  }
}
onUnmounted(() => request.abort())
</script>

<template>
  <section class="panel usage" aria-label="日志与缓存">
    <header>
      <h2>日志与缓存</h2>
      <el-button :loading="scanning" @click="scan">{{
        scanning ? '检查中' : '检查占用'
      }}</el-button>
    </header>
    <p>
      只读检查 /var/log 和 /var/cache，不含临时目录、用户文件和容器数据卷。每处最多检查 2
      万项，列出占用最大的 8 个子目录。
    </p>
    <el-alert v-if="error" type="error" :closable="false" :title="error" />
    <article v-for="root in roots" :key="root.id">
      <div>
        <strong>{{ root.name }}</strong
        ><strong>{{ formatBytes(root.attributes.allocatedBytes) }}</strong>
      </div>
      <p v-if="root.state === 'Unavailable'">无法读取，或文件系统不支持统计。</p>
      <template v-else>
        <p>
          已检查 {{ root.attributes.entries }} 项，跳过 {{ root.attributes.skipped }} 项。<span
            v-if="root.state === 'Limited'"
            >已达到时间或数量上限，只显示已统计的部分。</span
          ><span v-else-if="root.state === 'Partial'"
            >有项目无法读取或不在检查范围内，占用可能偏低。</span
          >
        </p>
        <div v-for="child in root.children" :key="child.id">
          <span>{{ child.name }}</span
          ><span>{{ formatBytes(child.attributes.allocatedBytes) }}</span>
        </div>
        <p v-if="root.name === '/var/log'">日志占用较大时，先查看日志轮转和保留天数。</p>
        <p v-else-if="root.name === '/var/cache'">
          软件包缓存请通过对应的包管理器清理。离线安装可能还需要这些文件。
        </p>
      </template>
    </article>
  </section>
</template>

<style scoped>
.usage {
  min-width: 0;
  padding: 18px 20px;
  overflow-wrap: anywhere;
}
header,
article div {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
}
h2 {
  font-size: 16px;
  font-weight: 500;
  margin: 0;
}
p {
  font-size: 13px;
  line-height: 1.6;
  color: var(--el-text-color-regular);
  margin: 8px 0 0;
}
article {
  border-top: 1px solid var(--el-border-color-lighter);
  padding-top: 12px;
  margin-top: 14px;
}
article div {
  font-size: 14px;
  padding: 4px 0;
  flex-wrap: nowrap;
}
article div > :last-child {
  flex: none;
}
p span {
  color: var(--el-color-warning-dark-2);
}
</style>
