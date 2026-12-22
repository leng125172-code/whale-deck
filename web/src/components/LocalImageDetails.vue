<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { apiRequest } from '@/services/apiClient'
import type { ManagedResource } from '@/services/contracts'
import { formatBytes } from '@/services/displayUnits'

interface Details {
  imageId: string
  architecture: string
  operatingSystem: string
  tags: string[]
  repoDigests: string[]
  containers: { id: string; name: string; state: string; isProtected: boolean }[]
}

const states: Record<string, string> = {
  created: '已创建',
  running: '运行中',
  exited: '已停止',
  paused: '已暂停',
  restarting: '重启中',
  removing: '删除中',
  dead: '异常退出',
}

const props = defineProps<{ image: ManagedResource }>()
const emit = defineEmits<{ close: []; push: [ManagedResource]; check: [ManagedResource] }>()
const data = ref<Details | null>(null)
const failed = ref(false)
const controller = new AbortController()
onBeforeUnmount(() => controller.abort())

onMounted(async () => {
  const id = props.image.id
  try {
    const result = await apiRequest<Details>(
      'images/details?resourceId=' + encodeURIComponent(id),
      {
        signal: controller.signal,
      },
    )
    if (
      'image:' + result.imageId !== id ||
      !Array.isArray(result.tags) ||
      !Array.isArray(result.repoDigests) ||
      !Array.isArray(result.containers)
    )
      throw new Error()
    data.value = result
  } catch {
    failed.value = true
  }
})

function useTags(action: 'push' | 'check') {
  if (!data.value?.tags.length) return
  const image = {
    ...props.image,
    attributes: { ...props.image.attributes, tags: data.value.tags.join(',') },
  }
  if (action === 'push') emit('push', image)
  else emit('check', image)
  emit('close')
}
</script>

<template>
  <el-dialog :model-value="true" title="镜像详情" width="min(720px, 94vw)" @close="emit('close')">
    <el-alert
      v-if="failed"
      type="error"
      :closable="false"
      title="无法读取这个镜像。请刷新列表，确认镜像仍在本机。"
    />
    <p v-else-if="!data" role="status">正在读取本地镜像…</p>
    <div v-else class="local-image">
      <p>
        {{ [data.operatingSystem, data.architecture].filter(Boolean).join('/') || '平台未知' }} ·
        {{ formatBytes(image.attributes.sizeBytes, '容量未知') }}
      </p>
      <h3>本地镜像 ID</h3>
      <code>{{ data.imageId }}</code>
      <h3>仓库摘要</h3>
      <p v-if="!data.repoDigests.length">本地没有记录仓库摘要。</p>
      <code v-for="digest in data.repoDigests" :key="digest">{{ digest }}</code>
      <h3>本地标签（{{ data.tags.length }}）</h3>
      <code v-for="tag in data.tags" :key="tag">{{ tag }}</code>
      <h3>引用容器（{{ data.containers.length }}）</h3>
      <p v-if="!data.containers.length">没有容器引用这个镜像。</p>
      <div v-for="item in data.containers" :key="item.id" class="reference">
        <strong>{{ item.name }}</strong> · {{ states[item.state] ?? item.state }}
        <el-tag v-if="item.isProtected" type="warning" size="small">受保护</el-tag>
        <code>{{ item.id }}</code>
      </div>
      <router-link
        v-if="data.containers.length"
        :to="{ path: '/containers', query: { resourceId: image.id } }"
        >查看关联容器</router-link
      >
    </div>
    <template #footer>
      <el-button @click="emit('close')">关闭</el-button>
      <el-button v-if="data?.tags.length" @click="useTags('check')">检查更新</el-button>
      <el-button
        v-if="
          data?.tags.length &&
          !image.isProtected &&
          !data.containers.some((item) => item.isProtected)
        "
        type="primary"
        @click="useTags('push')"
        >推送</el-button
      >
    </template>
  </el-dialog>
</template>
<style scoped>
.local-image {
  overflow-wrap: anywhere;
  max-height: 58vh;
  overflow: auto;
}
.local-image h3 {
  font-size: var(--el-font-size-base);
  margin: 16px 0 6px;
}
.local-image code {
  display: block;
  padding: 4px 0;
  color: var(--el-text-color-regular);
}
.reference {
  border-top: 1px solid var(--el-border-color-lighter);
  padding: 8px 0;
}
</style>
