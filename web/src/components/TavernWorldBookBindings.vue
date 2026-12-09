<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ApiError } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import {
  tavernWorldBooks,
  type TavernWorldBookBinding,
  type WorldBookScope,
} from '@/services/tavernWorldBooks'

const props = defineProps<{ scope: WorldBookScope; targetId: string; disabled: boolean }>()
const emit = defineEmits<{ error: [reason: unknown] }>()
const open = ref(false),
  busy = ref(false),
  error = ref(''),
  notice = ref('')
const saved = ref<TavernWorldBookBinding | null>(null),
  ids = ref<string[]>([])
const primaryBookId = ref<string | null>(null)
watch(
  ids,
  (values) => {
    if (primaryBookId.value && !values.includes(primaryBookId.value)) primaryBookId.value = null
  },
  { deep: true },
)
const labels = {
  global: '全局世界书',
  character: '角色世界书',
  persona: 'Persona 世界书',
  chat: '聊天世界书',
}
const title = computed(() => labels[props.scope])
const multiple = computed(() => props.scope === 'global' || props.scope === 'character')
let controller = new AbortController()

function clear() {
  saved.value = null
  ids.value = []
  primaryBookId.value = null
  error.value = ''
  notice.value = ''
  open.value = false
}
watch(
  [
    () => props.scope,
    () => props.targetId,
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
async function run(action: (signal: AbortSignal) => Promise<void>) {
  if (busy.value || props.disabled || controller.signal.aborted) return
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
          ? '绑定或目标已变化。选择草稿已保留，请重新读取后核对。'
          : reason instanceof ApiError && reason.status === 404
            ? '世界书或绑定目标已不可用。选择草稿已保留。'
            : '世界书绑定未能确认。选择草稿已保留，请稍后核对。'
  } finally {
    if (!signal.aborted) busy.value = false
  }
}
function adopt(value: TavernWorldBookBinding) {
  saved.value = value
  ids.value = [...value.bookIds]
  primaryBookId.value = value.primaryBookId ?? null
}
function reload() {
  return run(async (signal) => {
    const value = await tavernWorldBooks.binding(props.scope, props.targetId, signal)
    if (!signal.aborted) adopt(value)
  })
}
function show() {
  open.value = true
  if (!saved.value) void reload()
}
function save() {
  const previous = saved.value
  if (!previous) return
  const selection = [...ids.value]
  const primary = primaryBookId.value
  return run(async (signal) => {
    const value = await tavernWorldBooks.bind(previous, selection, primary, signal)
    if (signal.aborted) return
    adopt(value)
    notice.value = '世界书绑定已保存。'
  })
}
function move(index: number, direction: number) {
  if (busy.value || props.disabled) return
  const target = index + direction
  if (target < 0 || target >= ids.value.length) return
  const item = ids.value.splice(index, 1)[0]!
  ids.value.splice(target, 0, item)
}
</script>

<template>
  <el-button :disabled="disabled || busy" @click="show">{{ title }}</el-button>
  <el-dialog
    v-model="open"
    :title="title"
    width="min(36rem, 94vw)"
    append-to-body
    :close-on-click-modal="false"
  >
    <p v-if="scope === 'global'">这些世界书用于你自己的全部聊天。</p>
    <p v-else-if="scope === 'character'">
      可指定一本主世界书，其余连接作为附加世界书；移除主书不会自动提升其他连接。
    </p>
    <p v-else-if="scope === 'persona'">为这个 Persona 连接一本世界书；清空选择后解除连接。</p>
    <p v-else>为当前聊天连接一本世界书；分支和检查点保留创建时的连接。</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="notice" role="status">{{ notice }}</p>
    <el-form v-if="saved" :disabled="busy || disabled" label-position="top" @submit.prevent="save">
      <el-form-item label="连接的世界书">
        <el-select
          v-model="ids"
          multiple
          :multiple-limit="multiple ? 64 : 1"
          aria-label="连接的世界书"
        >
          <el-option
            v-for="book in saved.availableBooks"
            :key="book.id"
            :value="book.id"
            :label="book.name"
          />
        </el-select>
      </el-form-item>
      <el-form-item v-if="scope === 'character'" label="主世界书">
        <el-select
          v-model="primaryBookId"
          clearable
          aria-label="主世界书"
          @clear="primaryBookId = null"
        >
          <el-option
            v-for="book in saved.availableBooks.filter((item) => ids.includes(item.id))"
            :key="book.id"
            :value="book.id"
            :label="book.name"
          />
        </el-select>
      </el-form-item>
      <ol aria-label="世界书连接顺序">
        <li v-for="(id, index) in ids" :key="id">
          {{ saved.availableBooks.find((book) => book.id === id)?.name ?? '已不可用的世界书' }}
          <template v-if="multiple">
            <el-button
              :disabled="busy || disabled || index === 0"
              :aria-label="`上移世界书连接 ${index + 1}`"
              @click="move(index, -1)"
              >上移</el-button
            >
            <el-button
              :disabled="busy || disabled || index === ids.length - 1"
              :aria-label="`下移世界书连接 ${index + 1}`"
              @click="move(index, 1)"
              >下移</el-button
            >
          </template>
        </li>
      </ol>
      <el-button native-type="submit" type="primary" :disabled="busy || disabled"
        >保存世界书绑定</el-button
      >
    </el-form>
    <el-button :disabled="busy || disabled" @click="reload">重新读取并放弃选择草稿</el-button>
    <template #footer><el-button :disabled="busy" @click="open = false">关闭</el-button></template>
  </el-dialog>
</template>
