<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { ApiError } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import type { TavernConversation } from '@/services/tavernConversations'
import type { TavernPersonaSelection } from '@/services/tavernPersonas'
import { tavernWorldScan, type TavernWorldKeywordScanResult } from '@/services/tavernWorldScan'
import TavernMacroTime from '@/components/TavernMacroTime.vue'
const props = defineProps<{
  conversation: TavernConversation
  personaSelection: TavernPersonaSelection | null
  disabled: boolean
  generationMode?: string
}>()
const emit = defineEmits<{ error: [reason: unknown] }>()
const result = ref<TavernWorldKeywordScanResult | null>(null),
  busy = ref(false),
  error = ref('')
const offset = ref(0)
let controller = new AbortController()
function clear() {
  result.value = null
  offset.value = 0
  error.value = ''
}
watch(
  [
    () => props.conversation.id,
    () => props.conversation.version,
    () => props.personaSelection?.id,
    () => props.personaSelection?.settingsVersion,
    () => props.generationMode,
    () => authSession.user.value?.subject,
    () => authSession.user.value?.canUseTavern,
  ],
  () => {
    controller.abort()
    controller = new AbortController()
    busy.value = false
    clear()
  },
)
onBeforeUnmount(() => {
  controller.abort()
  clear()
})
const statuses: Record<string, string> = {
  matched: '关键词命中',
  constant: '常驻标记',
  disabled: '条目已禁用',
  'no-keys': '没有主关键词',
  'no-match': '主关键词未命中',
  'secondary-miss': '辅助词条件未满足',
  'requires-macros': '需要宏展开，尚未判定',
  'invalid-options': '条目扫描选项无效，尚未判定',
  'regex-timeout': '正则达到时限，尚未判定',
  'generation-filtered': '当前生成场景不适用',
  'character-filtered': '当前角色不符合过滤条件',
  'tag-filtered': '当前角色标签不符合过滤条件',
  'requires-filter-mapping': '角色或标签引用需要明确映射，尚未判定',
  'invalid-filter': '条目过滤字段无效，尚未判定',
}
const scopes: Record<string, string> = {
  global: '全局',
  chat: '聊天',
  persona: 'Persona',
  character: '角色',
}
async function scan(page = 0) {
  if (busy.value || props.disabled || controller.signal.aborted) return
  const signal = controller.signal,
    snapshot = page ? (result.value?.snapshotHash ?? null) : null
  busy.value = true
  error.value = ''
  if (!page) result.value = null
  try {
    const value = await tavernWorldScan.inspect(
      props.conversation,
      props.personaSelection,
      page,
      snapshot,
      signal,
      props.generationMode ?? 'normal',
    )
    if (!signal.aborted) {
      result.value = value
      offset.value = page
    }
  } catch (reason) {
    if (signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      controller.abort()
      clear()
      emit('error', reason)
    } else {
      result.value = null
      error.value =
        reason instanceof ApiError && reason.status === 409
          ? '扫描来源或时间偏好已变化，或结果已过期，请重新检查全部条目。'
          : reason instanceof ApiError && reason.status === 413
            ? '扫描达到工作量上限，请减少连接条目或扫描深度后重新检查。'
            : '关键词检查未完成，请稍后重试。'
    }
  } finally {
    if (!signal.aborted) busy.value = false
  }
}
</script>
<template>
  <section aria-label="世界书关键词检查">
    <h4>世界书关键词检查</h4>
    <p>
      按本次生成场景检查角色、标签及已保存消息的初始关键词条件。递归、概率、组、时效及最终激活与注入尚未执行，不计入基础上下文
      token。
    </p>
    <el-button :disabled="busy || disabled" @click="scan()">检查已保存世界书关键词</el-button>
    <p v-if="error" role="alert">{{ error }}</p>
    <template v-if="result">
      <TavernMacroTime v-if="result.macroTime" :value="result.macroTime" />
      <p role="status">
        扫描配置版本 {{ result.settingsVersion }}；共 {{ result.entries }} 条，命中或常驻
        {{ result.matched }} 条，尚未判定 {{ result.unresolved }} 条。
      </p>
      <ol :start="offset + 1">
        <li v-for="item in result.items" :key="`${item.bookId}:${item.uid}`">
          {{ item.title || `条目 ${item.uid}` }} · 书籍版本 {{ item.bookVersion }} ·
          {{ statuses[item.status] ?? '尚未判定' }} · 扫描深度 {{ item.depth }}
          <span v-if="item.sourceScope"> · {{ scopes[item.sourceScope] ?? '未知' }}来源</span>
        </li>
      </ol>
      <el-button v-if="offset" :disabled="busy || disabled" @click="scan(Math.max(0, offset - 30))"
        >上一页扫描结果</el-button
      >
      <el-button
        v-if="result.nextOffset !== null"
        :disabled="busy || disabled"
        @click="scan(result.nextOffset)"
        >下一页扫描结果</el-button
      >
    </template>
  </section>
</template>
