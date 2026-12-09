<script setup lang="ts">
import { onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import {
  tavernCharacterWorldBooks,
  type EmbeddedWorldBookPreview,
  type ExtractCharacterWorldBook,
} from '@/services/tavernCharacterWorldBooks'
import { tavernWorldBooks } from '@/services/tavernWorldBooks'

const props = defineProps<{ characterId: string; disabled: boolean }>()
const emit = defineEmits<{ error: [reason: unknown] }>()
const open = ref(false),
  busy = ref(false),
  error = ref(''),
  notice = ref('')
const preview = shallowRef<EmbeddedWorldBookPreview | null>(null)
const pending = shallowRef<ExtractCharacterWorldBook | null>(null)
const name = ref(''),
  confirmed = ref(false)
let controller = new AbortController()
function clear() {
  open.value = false
  preview.value = null
  pending.value = null
  name.value = ''
  confirmed.value = false
  error.value = ''
  notice.value = ''
}
watch(
  [
    () => props.characterId,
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
        reason instanceof ApiError && reason.problem.code === 'TAVERN_WORLDBOOK_BUDGET'
          ? '世界书数量已达到上限。请先整理自己的世界书和角色连接。'
          : reason instanceof ApiError && reason.status === 409
            ? '角色、连接或世界书已变化。提取请求已保留，请先读取结果或重新预览。'
            : reason instanceof ApiError && reason.status === 400
              ? '内嵌世界书超出限制或格式不支持。原角色卡仍保留，请检查后再试。'
              : '未能确认提取结果。请求已保留，请读取当前结果后再决定是否重新预览。'
  } finally {
    if (!signal.aborted) busy.value = false
  }
}
async function load(signal: AbortSignal) {
  const value = await tavernCharacterWorldBooks.preview(props.characterId, signal)
  if (signal.aborted) return
  preview.value = value
  name.value = value.name
  confirmed.value = false
}
function show() {
  open.value = true
  if (!preview.value) void run(load)
}
function reload() {
  return run(async (signal) => {
    await load(signal)
    if (!signal.aborted) pending.value = null
  })
}
function extract() {
  const saved = preview.value
  if (!saved?.hasEmbeddedBook || !confirmed.value || !name.value.trim() || pending.value) return
  const command: ExtractCharacterWorldBook = {
    characterVersion: saved.characterVersion,
    bindingVersion: saved.bindingVersion,
    bookId: createIdempotencyKey(),
    name: name.value.trim(),
  }
  return run(async (signal) => {
    pending.value = command
    const result = await tavernCharacterWorldBooks.extract(props.characterId, command, signal)
    if (signal.aborted) return
    pending.value = null
    confirmed.value = false
    preview.value = {
      ...saved,
      bindingVersion: result.bindingVersion,
      primaryBookId: result.bookId,
    }
    notice.value = '世界书已新建并设为角色主书。原角色文字和附加连接已保留。'
  })
}
function readResult() {
  const command = pending.value
  if (!command) return
  return run(async (signal) => {
    const [book, binding] = await Promise.all([
      tavernWorldBooks.read(command.bookId, signal),
      tavernWorldBooks.binding('character', props.characterId, signal),
    ])
    if (signal.aborted) return
    if (binding.primaryBookId !== book.id || !binding.bookIds.includes(book.id)) {
      error.value = '已找到该世界书，但当前角色主书与本次请求不同。请核对角色连接；未覆盖当前状态。'
      return
    }
    pending.value = null
    confirmed.value = false
    if (preview.value)
      preview.value = { ...preview.value, bindingVersion: binding.version, primaryBookId: book.id }
    notice.value = '已读取当前状态：本次世界书存在且已连接为角色主书。'
  })
}
</script>

<template>
  <el-button :disabled="busy || disabled" @click="show">提取内嵌世界书</el-button>
  <el-dialog
    v-model="open"
    title="提取内嵌世界书"
    width="min(36rem, 94vw)"
    append-to-body
    :close-on-click-modal="false"
    :close-on-press-escape="!busy"
    :show-close="!busy"
  >
    <p>
      从已保存的角色卡新建一本私有世界书，并设为角色主书。原主书会保留在库和附加连接中，同名世界书不会被覆盖。
    </p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="notice" role="status">{{ notice }}</p>
    <template v-if="preview">
      <p v-if="!preview.hasEmbeddedBook">已保存的角色卡没有内嵌世界书。</p>
      <el-form
        v-else
        :disabled="busy || disabled || !!pending"
        label-position="top"
        @submit.prevent="extract"
      >
        <p>内嵌世界书共 {{ preview.entries }} 条。只提取已保存的卡片，不使用角色编辑草稿。</p>
        <el-form-item label="提取后的世界书名称">
          <el-input v-model="name" aria-label="提取后的世界书名称" maxlength="120" />
        </el-form-item>
        <el-checkbox v-model="confirmed">确认新建世界书并设为主书</el-checkbox>
        <el-button
          native-type="submit"
          :disabled="busy || disabled || !!pending || !confirmed || !name.trim()"
          >确认提取世界书</el-button
        >
      </el-form>
    </template>
    <p v-if="pending">
      请求尚未确认，名称和请求标识已保留。重新预览会放弃本地请求记录，已保存的书不会被删除。
    </p>
    <div>
      <el-button v-if="pending" :disabled="busy || disabled" @click="readResult"
        >读取提取结果</el-button
      >
      <el-button :disabled="busy || disabled" @click="reload">{{
        pending ? '放弃本次并重新预览' : '重新预览'
      }}</el-button>
      <el-button :disabled="busy" @click="open = false">关闭</el-button>
    </div>
  </el-dialog>
</template>
