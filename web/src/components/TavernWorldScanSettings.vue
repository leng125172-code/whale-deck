<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { ApiError } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { tavernWorldScan, type TavernWorldScanSettings } from '@/services/tavernWorldScan'

defineProps<{ disabled: boolean }>()
const emit = defineEmits<{ error: [reason: unknown] }>()
const open = ref(false),
  busy = ref(false),
  error = ref(''),
  notice = ref('')
const draft = ref<TavernWorldScanSettings | null>(null)
let controller = new AbortController()
function clear() {
  draft.value = null
  error.value = ''
  notice.value = ''
  open.value = false
}
watch([() => authSession.user.value?.subject, () => authSession.user.value?.canUseTavern], () => {
  controller.abort()
  controller = new AbortController()
  busy.value = false
  clear()
})
onBeforeUnmount(() => {
  controller.abort()
  clear()
})
async function run(action: (signal: AbortSignal) => Promise<void>) {
  if (busy.value || controller.signal.aborted) return
  const signal = controller.signal
  busy.value = true
  error.value = ''
  notice.value = ''
  try {
    await action(signal)
  } catch (reason) {
    if (signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      controller.abort()
      clear()
      emit('error', reason)
    } else
      error.value =
        reason instanceof ApiError && reason.status === 409
          ? '扫描设置已变化。草稿保留，请重新读取后核对。'
          : '扫描设置操作未完成。草稿已保留。'
  } finally {
    if (!signal.aborted) busy.value = false
  }
}
function reload() {
  return run(async (signal) => {
    const result = await tavernWorldScan.read(signal)
    if (!signal.aborted) draft.value = result
  })
}
function show() {
  open.value = true
  if (!draft.value) void reload()
}
function save() {
  if (!draft.value) return
  const pending = JSON.parse(JSON.stringify(draft.value)) as TavernWorldScanSettings
  return run(async (signal) => {
    const result = await tavernWorldScan.save(pending, signal)
    if (!signal.aborted) {
      draft.value = result
      notice.value = '世界书扫描设置已保存。'
    }
  })
}
</script>

<template>
  <el-button :disabled="disabled || busy" @click="show">世界书扫描设置</el-button>
  <el-dialog
    v-model="open"
    title="世界书扫描设置"
    width="min(34rem, 94vw)"
    :close-on-click-modal="false"
  >
    <p>
      用于你自己的已保存聊天；条目可单独覆盖。这里只设置初始关键词扫描，命中不代表最终激活或提示词注入。
    </p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="notice" role="status">{{ notice }}</p>
    <el-form v-if="draft" label-position="top" :disabled="busy || disabled" @submit.prevent="save">
      <el-form-item label="消息扫描深度">
        <el-input-number
          :key="busy ? 'busy' : 'ready'"
          v-model="draft.draft.depth"
          aria-label="消息扫描深度"
          :min="0"
          :max="1000"
          :precision="0"
          :value-on-clear="2"
        />
      </el-form-item>
      <el-checkbox v-model="draft.draft.includeNames">扫描发言者名称</el-checkbox>
      <el-checkbox v-model="draft.draft.caseSensitive">区分关键词大小写</el-checkbox>
      <el-checkbox v-model="draft.draft.wholeWords">匹配完整词</el-checkbox>
      <el-form-item label="角色与全局世界书优先策略">
        <el-select
          :model-value="draft.draft.insertionStrategy ?? 'character-first'"
          aria-label="角色与全局世界书优先策略"
          @update:model-value="draft.draft.insertionStrategy = $event"
        >
          <el-option label="角色优先" value="character-first" />
          <el-option label="全局优先" value="global-first" />
          <el-option label="统一按插入顺序" value="evenly" />
        </el-select>
      </el-form-item>
      <p>
        聊天专属、Persona 专属条目先排，随后使用所选角色与全局策略；各来源按插入顺序从高到低检查。
        同一本书只检查一次，重复绑定时依次归入全局、聊天、Persona、角色来源。
      </p>
      <p>
        深度 0
        不读取消息和附加来源；常驻标记单独列出。正则关键词使用自己的标志，覆盖大小写和完整词设置。
      </p>
      <p>已读取版本 {{ draft.version }}；关闭保留本地草稿，重新读取会放弃草稿。</p>
      <el-button native-type="submit" type="primary" :disabled="busy || disabled"
        >保存扫描设置</el-button
      >
    </el-form>
    <el-button :disabled="busy || disabled" @click="reload">重新读取并放弃扫描草稿</el-button>
    <template #footer><el-button :disabled="busy" @click="open = false">关闭</el-button></template>
  </el-dialog>
</template>
