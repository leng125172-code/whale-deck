<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue'
import { apiRequest } from '@/services/apiClient'
import type { ManagedResource } from '@/services/contracts'

const props = defineProps<{ image: ManagedResource; pulling: boolean }>()
const emit = defineEmits<{ close: []; pull: [target: string] }>()
const tags = (props.image.attributes.tags || '').split(',').filter(Boolean)
const reference = ref(tags[0] || '')
const busy = ref(false)
const controller = new AbortController()
onBeforeUnmount(() => controller.abort())
const messages = {
  Current: '本地摘要与仓库一致。',
  Changed: '仓库中该标签的摘要已变化。本地镜像未更新。',
  NoBaseline: '本地没有这个仓库的摘要，无法比较。',
  LocalChanged: '本地镜像或标签已变化，请刷新列表。',
  Unsupported: '此标签不支持检查，请核对仓库和标签名称。',
  Unavailable: '未能获取仓库摘要，请检查网络和访问权限后重试。',
}
type Result = { status: keyof typeof messages; localDigests: string[]; remoteDigest: string | null }
const result = ref<Result | null>(null)
const pullTarget = computed(() => {
  if (props.image.isProtected || result.value?.status !== 'Changed') return ''
  const tag = reference.value
  const separator = tag.lastIndexOf(':')
  if (separator <= tag.lastIndexOf('/') || tag.includes('@')) return ''
  const target = tag.slice(0, separator) + '@' + result.value.remoteDigest
  return target.length <= 255 ? target : ''
})
async function check() {
  if (!reference.value || busy.value) return
  busy.value = true
  result.value = null
  try {
    const response = await apiRequest<Result>('images/check-update', {
      method: 'POST',
      timeoutMs: 30_000,
      signal: controller.signal,
      body: JSON.stringify({ resourceId: props.image.id, reference: reference.value }),
    })
    if (!Object.keys(messages).includes(response.status)) throw new Error()
    if (response.status === 'Current' || response.status === 'Changed') {
      const valid = (text: unknown) =>
        typeof text === 'string' && /^sha256:[0-9a-f]{64}$/.test(text)
      if (
        !response.remoteDigest ||
        !valid(response.remoteDigest) ||
        !Array.isArray(response.localDigests) ||
        !response.localDigests.length ||
        !response.localDigests.every(valid) ||
        response.localDigests.includes(response.remoteDigest) !== (response.status === 'Current')
      )
        throw new Error()
    }
    result.value = response
  } catch {
    result.value = { status: 'Unavailable', localDigests: [], remoteDigest: null }
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <el-dialog
    :model-value="true"
    title="检查镜像更新"
    width="min(620px, 92vw)"
    @close="emit('close')"
  >
    <el-select v-model="reference" aria-label="镜像标签" :disabled="busy" @change="result = null">
      <el-option v-for="tag in tags" :key="tag" :label="tag" :value="tag" />
    </el-select>
    <p>检查时会查询所选标签的仓库，不下载镜像。</p>
    <section v-if="result" aria-live="polite">
      <el-alert
        :title="messages[result.status]"
        :type="
          result.status === 'Current' ? 'success' : result.status === 'Changed' ? 'info' : 'warning'
        "
        :closable="false"
      />
      <template v-if="result.status === 'Changed' || result.status === 'Current'">
        <p>本地摘要</p>
        <code v-for="digest in result.localDigests" :key="digest">{{ digest }}</code>
        <p>仓库摘要</p>
        <code>{{ result.remoteDigest }}</code>
        <el-button v-if="pullTarget" :disabled="pulling" @click="emit('pull', pullTarget)"
          >按摘要拉取</el-button
        >
      </template>
    </section>
    <template #footer>
      <el-button @click="emit('close')">关闭</el-button>
      <el-button type="primary" :disabled="!reference" :loading="busy" @click="check">{{
        result ? '重新检查' : '开始检查'
      }}</el-button>
    </template>
  </el-dialog>
</template>
<style scoped>
code {
  display: block;
  overflow-wrap: anywhere;
}
</style>
