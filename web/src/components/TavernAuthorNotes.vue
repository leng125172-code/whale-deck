<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElMessageBox } from 'element-plus'
import { ApiError } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { tavernConversations, type TavernConversation } from '@/services/tavernConversations'
import {
  tavernAuthorNotes,
  type TavernAuthorNoteSettings,
  type TavernChatAuthorNote,
  type TavernCharacterAuthorNoteSettings,
} from '@/services/tavernAuthorNotes'

const props = defineProps<{
  disabled: boolean
  chat: TavernConversation | null
  characterId: string | null
}>()
const emit = defineEmits<{ error: [reason: unknown]; changed: []; saved: [] }>()
const open = ref(false)
const busy = ref(false)
const error = ref('')
const notice = ref('')
const target = ref<'chat' | 'defaults' | 'character'>('defaults')
const defaults = ref<TavernAuthorNoteSettings | null>(null)
const chatNote = ref<TavernChatAuthorNote | null>(null)
const characterNote = ref<TavernCharacterAuthorNoteSettings | null>(null)
const saved = { defaults: '', chat: '', character: '' }
let scope = new AbortController()
const current = computed(() =>
  target.value === 'character'
    ? characterNote.value
    : target.value === 'chat'
      ? chatNote.value
      : defaults.value,
)
const normalDraft = computed(() =>
  target.value === 'character'
    ? null
    : target.value === 'chat'
      ? chatNote.value?.draft
      : defaults.value?.draft,
)
const dirty = computed(
  () => !!current.value && JSON.stringify(current.value) !== saved[target.value],
)
const valid = computed(() => {
  if (target.value === 'character') {
    const draft = characterNote.value?.draft
    return (
      !!draft &&
      new TextEncoder().encode(draft.content).byteLength <= 65536 &&
      Number.isInteger(draft.position) &&
      draft.position >= 0 &&
      draft.position <= 2 &&
      typeof draft.enabled === 'boolean'
    )
  }
  const draft = normalDraft.value
  return (
    !!draft &&
    new TextEncoder().encode(draft.content).byteLength <= 65536 &&
    [draft.interval, draft.position, draft.depth, draft.role].every(Number.isInteger) &&
    draft.interval >= 0 &&
    draft.interval <= 10000 &&
    draft.position >= 0 &&
    draft.position <= 2 &&
    draft.depth >= 0 &&
    draft.depth <= 10000 &&
    draft.role >= 0 &&
    draft.role <= 2
  )
})

function clear() {
  scope.abort()
  scope = new AbortController()
  open.value = false
  busy.value = false
  defaults.value = null
  chatNote.value = null
  characterNote.value = null
  saved.defaults = saved.chat = saved.character = ''
  error.value = notice.value = ''
  target.value = props.chat ? 'chat' : 'defaults'
}
watch(
  [
    () => props.chat?.id,
    () => props.characterId,
    () => authSession.user.value?.subject,
    () => authSession.user.value?.canUseTavern,
  ],
  clear,
)
onBeforeUnmount(() => {
  scope.abort()
  defaults.value = null
  chatNote.value = null
  characterNote.value = null
  saved.defaults = saved.chat = saved.character = ''
})

async function run(action: (signal: AbortSignal) => Promise<void>) {
  if (busy.value || props.disabled) return
  const signal = scope.signal
  busy.value = true
  error.value = notice.value = ''
  try {
    await action(signal)
  } catch (reason) {
    if (signal.aborted) return
    if (reason instanceof ApiError && [401, 403, 404].includes(reason.status)) {
      clear()
      emit('error', reason)
      return
    }
    error.value =
      reason instanceof ApiError && reason.problem.code === 'TAVERN_AUTHOR_NOTE_BUDGET'
        ? '角色注释预算已满，请清空不再使用的角色注释后重试。'
        : reason instanceof ApiError && reason.status === 409
          ? '作者注释、角色或聊天已在其他页面更新。草稿已保留，请核对后重新加载，避免覆盖其他修改。'
          : reason instanceof ApiError && reason.status === 429
            ? reason.message
            : '作者注释操作未完成。草稿已保留，请核对输入或稍后重试。'
  } finally {
    if (!signal.aborted) busy.value = false
  }
}

async function load(signal: AbortSignal) {
  if (target.value === 'character' && props.characterId) {
    const result = await tavernAuthorNotes.readCharacter(props.characterId, signal)
    if (signal.aborted) return
    characterNote.value = result
    saved.character = JSON.stringify(result)
  } else if (target.value === 'defaults') {
    const result = await tavernAuthorNotes.readDefaults(signal)
    if (signal.aborted) return
    defaults.value = result
    saved.defaults = JSON.stringify(result)
  } else if (props.chat) {
    // A conflict may have advanced the chat. Only this explicit reload discards the draft.
    const latest = await tavernConversations.read(props.chat.id, signal)
    if (signal.aborted) return
    const result = await tavernAuthorNotes.readChat(
      latest.conversation.id,
      latest.conversation.version,
      signal,
    )
    if (signal.aborted) return
    chatNote.value = result
    saved.chat = JSON.stringify(result)
    if (latest.conversation.version !== props.chat.version) emit('changed')
  }
}

function show() {
  open.value = true
  if (!chatNote.value && !defaults.value && !characterNote.value)
    target.value = props.chat ? 'chat' : 'defaults'
  if (!current.value) return run(load)
}
watch(target, () => {
  error.value = notice.value = ''
  if (open.value && !current.value) void run(load)
})
async function reload() {
  if (busy.value || props.disabled) return
  const signal = scope.signal
  if (dirty.value) {
    const confirmed = await ElMessageBox.confirm(
      '放弃这个范围的作者注释草稿，并读取最新保存版本？',
      '重新加载作者注释',
      {
        confirmButtonText: '放弃并重新加载',
        cancelButtonText: '保留草稿',
        type: 'warning',
      },
    ).then(
      () => true,
      () => false,
    )
    if (!confirmed || signal.aborted) return
  }
  return run(load)
}
function save() {
  if (!current.value || !valid.value) return
  const snapshot = JSON.parse(JSON.stringify(current.value)) as
    TavernAuthorNoteSettings | TavernChatAuthorNote | TavernCharacterAuthorNoteSettings
  const destination = target.value
  return run(async (signal) => {
    if (destination === 'character') {
      const result = await tavernAuthorNotes.saveCharacter(
        snapshot as TavernCharacterAuthorNoteSettings,
        signal,
      )
      if (signal.aborted) return
      characterNote.value = result
      saved.character = JSON.stringify(result)
    } else if (destination === 'chat') {
      const result = await tavernAuthorNotes.saveChat(snapshot as TavernChatAuthorNote, signal)
      if (signal.aborted) return
      chatNote.value = result
      saved.chat = JSON.stringify(result)
      emit('changed')
    } else {
      const result = await tavernAuthorNotes.saveDefaults(
        snapshot as TavernAuthorNoteSettings,
        signal,
      )
      if (signal.aborted) return
      defaults.value = result
      saved.defaults = JSON.stringify(result)
    }
    notice.value = '作者注释已保存。'
    emit('saved')
  })
}
</script>

<template>
  <el-button :disabled="disabled || busy" @click="show">作者注释</el-button>
  <el-dialog
    v-model="open"
    title="我的作者注释"
    width="min(40rem, 94vw)"
    :close-on-click-modal="false"
  >
    <el-radio-group v-model="target" aria-label="作者注释范围" :disabled="busy || disabled">
      <el-radio-button v-if="props.chat" value="chat">当前聊天</el-radio-button>
      <el-radio-button v-if="props.characterId" value="character">当前角色</el-radio-button>
      <el-radio-button value="defaults">新聊天默认值</el-radio-button>
    </el-radio-group>
    <p v-if="target === 'defaults'">
      正文、频率和插入位置只作为新建或导入聊天的默认值，已有聊天保留自己的设置。
    </p>
    <p v-else-if="target === 'chat'">
      仅修改当前聊天的作者注释。空正文和频率 0 会明确保留，不会恢复为默认值。
    </p>
    <p v-else>
      应用于这个角色的所有聊天，仍按各聊天的频率触发。关闭时保留正文；改名不丢设置，复制成新角色不会自动启用。
    </p>
    <el-alert
      title="保存后可在上下文与关键词检查中核对作者注释；这些检查不会发送模型请求。"
      type="info"
      :closable="false"
    />
    <el-alert v-if="error" :title="error" type="error" :closable="false" />
    <p v-if="notice" role="status">{{ notice }}</p>
    <el-form
      v-if="current"
      :disabled="busy || disabled"
      label-position="top"
      @submit.prevent="save"
    >
      <el-form-item label="作者注释正文">
        <el-input
          v-model="current.draft.content"
          aria-label="作者注释正文"
          type="textarea"
          :rows="5"
          maxlength="65536"
        />
      </el-form-item>
      <p>正文最多 64 KiB。宏按原文保存。</p>
      <el-checkbox
        v-if="target === 'character' && characterNote"
        v-model="characterNote.draft.enabled"
        >启用当前角色作者注释</el-checkbox
      >
      <template v-if="normalDraft">
        <el-form-item label="插入频率（用户发言数）">
          <el-input-number
            :key="`${target}-${busy}-interval`"
            v-model="normalDraft.interval"
            aria-label="作者注释插入频率"
            :min="0"
            :max="10000"
            :precision="0"
            :value-on-clear="1"
          />
        </el-form-item>
        <p>0 表示停用，1 表示每次插入；更大的数按用户发言计数，包括已排除的发言。</p>
      </template>
      <el-form-item :label="target === 'character' ? '组合方式' : '插入位置'">
        <el-select
          v-model="current.draft.position"
          :aria-label="target === 'character' ? '角色注释组合方式' : '作者注释插入位置'"
        >
          <template v-if="target === 'character'">
            <el-option :value="0" label="替换聊天注释" /><el-option
              :value="1"
              label="放在聊天注释之前"
            /><el-option :value="2" label="放在聊天注释之后" />
          </template>
          <template v-else>
            <el-option :value="0" label="场景之后" /><el-option
              :value="1"
              label="聊天历史中"
            /><el-option :value="2" label="场景之前" />
          </template>
        </el-select>
      </el-form-item>
      <template v-if="normalDraft">
        <el-form-item label="历史深度">
          <el-input-number
            :key="`${target}-${busy}-depth`"
            v-model="normalDraft.depth"
            aria-label="作者注释历史深度"
            :min="0"
            :max="10000"
            :precision="0"
            :value-on-clear="4"
          />
        </el-form-item>
        <el-form-item label="消息角色">
          <el-select v-model="normalDraft.role" aria-label="作者注释消息角色">
            <el-option :value="0" label="系统" /><el-option :value="1" label="用户" /><el-option
              :value="2"
              label="助手"
            />
          </el-select>
        </el-form-item>
      </template>
      <el-checkbox v-if="target === 'defaults' && defaults" v-model="defaults.allowWorldScan"
        >允许世界书扫描作者注释（影响我的所有聊天）</el-checkbox
      >
      <p>
        已保存版本
        {{
          target === 'character'
            ? characterNote?.version
            : target === 'chat'
              ? chatNote?.conversationVersion
              : defaults?.version
        }}{{ dirty ? '，有未保存草稿。' : '。' }}
      </p>
    </el-form>
    <template #footer>
      <el-button :disabled="busy || disabled" @click="reload">放弃修改并重新加载</el-button>
      <el-button :disabled="busy" @click="open = false">暂时关闭并保留草稿</el-button>
      <el-button type="primary" :disabled="busy || disabled || !valid" @click="save"
        >保存作者注释</el-button
      >
    </template>
  </el-dialog>
</template>
