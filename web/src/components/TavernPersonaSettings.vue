<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import TavernPersonaAvatar from '@/components/TavernPersonaAvatar.vue'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import {
  personaPositions,
  personaAvatarLimit,
  tavernPersonas,
  type TavernPersonaSettings,
  type TavernPersonaSelection,
} from '@/services/tavernPersonas'

defineProps<{ disabled: boolean; canSync: boolean }>()
const emit = defineEmits<{
  saved: [selection: TavernPersonaSelection | null, avatars: string[]]
  error: [reason: unknown]
  sync: [selection: TavernPersonaSelection]
}>()
const open = ref(false)
const busy = ref(false)
const settings = ref<TavernPersonaSettings | null>(null)
const saved = ref<TavernPersonaSettings | null>(null)
const error = ref('')
const avatarInput = ref<HTMLInputElement | null>(null)
const avatarTarget = ref<string | null>(null)
const dirty = computed(
  () =>
    !!settings.value &&
    !!saved.value &&
    JSON.stringify(settings.value.draft) !== JSON.stringify(saved.value.draft),
)
const scope = new AbortController()
const selected = computed(() =>
  saved.value?.draft.personas.find(
    (item) => item.id === (saved.value?.draft.activeId ?? saved.value?.draft.defaultId),
  ),
)
const selection = computed<TavernPersonaSelection | null>(() =>
  saved.value ? { id: selected.value?.id ?? null, settingsVersion: saved.value.version } : null,
)
const valid = computed(() =>
  settings.value?.draft.personas.every(
    (item) => item.name.trim() && item.name === item.name.trim() && Number.isInteger(item.depth),
  ),
)
const clone = (value: TavernPersonaSettings) =>
  JSON.parse(JSON.stringify(value)) as TavernPersonaSettings

onMounted(reload)
onBeforeUnmount(() => {
  scope.abort()
  settings.value = null
  saved.value = null
})

async function run(action: (signal: AbortSignal) => Promise<void>) {
  if (busy.value || scope.signal.aborted) return
  busy.value = true
  error.value = ''
  try {
    await action(scope.signal)
  } catch (reason) {
    if (scope.signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      scope.abort()
      settings.value = null
      saved.value = null
      open.value = false
      emit('error', reason)
      return
    }
    error.value =
      reason instanceof ApiError && reason.status === 409
        ? 'Persona 已在其他页面修改。草稿已保留，请核对后重新加载。'
        : 'Persona 操作未完成。草稿已保留，请检查输入或稍后重试。'
  } finally {
    busy.value = false
  }
}
function reload() {
  return run(async (signal) => {
    const result = await tavernPersonas.read(signal)
    if (signal.aborted) return
    settings.value = clone(result)
    saved.value = result
    emit('saved', selection.value, saved.value?.avatarIds ?? [])
  })
}
function save() {
  if (!settings.value) return
  const snapshot = clone(settings.value)
  return run(async (signal) => {
    const result = await tavernPersonas.save(snapshot, signal)
    if (signal.aborted) return
    saved.value = result
    settings.value = clone(result)
    emit('saved', selection.value, saved.value?.avatarIds ?? [])
    open.value = false
  })
}
function chooseAvatar(id: string) {
  if (dirty.value || !saved.value?.draft.personas.some((item) => item.id === id)) return
  avatarTarget.value = id
  avatarInput.value?.click()
}
function uploadAvatar(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  const id = avatarTarget.value
  avatarTarget.value = null
  if (!file || !id) return
  if (file.size > personaAvatarLimit) {
    error.value = 'Persona 头像须在 8 MiB 以内。'
    return
  }
  return changeAvatar(
    id,
    file.slice(0, file.size, file.type === 'image/apng' ? 'image/apng' : 'image/png'),
  )
}
function changeAvatar(id: string, image: Blob | null) {
  if (dirty.value || !saved.value) return
  const version = saved.value.version
  return run(async (signal) => {
    const result = await tavernPersonas.updateAvatar(id, version, image, signal)
    if (signal.aborted) return
    saved.value = result
    settings.value = clone(result)
    emit('saved', selection.value, result.avatarIds ?? [])
  })
}
function add() {
  if (!settings.value) return
  const id = createIdempotencyKey()
  settings.value.draft.personas.push({
    id,
    name: '新 Persona',
    title: '',
    description: '',
    position: 'prompt',
    depth: 2,
    role: 'system',
  })
  settings.value.draft.activeId ??= id
}
function remove(id: string) {
  const draft = settings.value?.draft
  if (!draft) return
  draft.personas = draft.personas.filter((item) => item.id !== id)
  if (draft.activeId === id) draft.activeId = null
  if (draft.defaultId === id) draft.defaultId = null
}
function show() {
  open.value = true
  if (!settings.value) void reload()
}
</script>

<template>
  <el-button :disabled="disabled || busy" @click="show"
    >我的 Persona{{ selected ? `：${selected.name}` : '' }}</el-button
  >
  <el-dialog
    v-model="open"
    title="我的 Persona"
    width="min(48rem, 94vw)"
    :close-on-click-modal="false"
  >
    <p>Persona 是你在聊天中的角色，不改变登录账户。切换后，过去的发言仍保留原来的身份。</p>
    <el-alert v-if="error" :title="error" type="error" :closable="false" />
    <input
      ref="avatarInput"
      type="file"
      accept="image/png,image/apng"
      hidden
      aria-label="Persona 头像文件"
      @change="uploadAvatar"
    />
    <p>头像支持 PNG / APNG，最多 8 MiB。请先保存文字与选择，再替换头像。</p>
    <el-form
      v-if="settings"
      :disabled="busy || disabled"
      label-position="top"
      @submit.prevent="save"
    >
      <el-form-item label="当前 Persona">
        <el-select
          v-model="settings.draft.activeId"
          aria-label="当前 Persona"
          clearable
          :value-on-clear="null"
        >
          <el-option
            v-for="item in settings.draft.personas"
            :key="item.id"
            :value="item.id"
            :label="item.name"
          />
        </el-select>
      </el-form-item>
      <el-form-item label="默认 Persona">
        <el-select
          v-model="settings.draft.defaultId"
          aria-label="默认 Persona"
          clearable
          :value-on-clear="null"
        >
          <el-option
            v-for="item in settings.draft.personas"
            :key="item.id"
            :value="item.id"
            :label="item.name"
          />
        </el-select>
      </el-form-item>
      <p>
        未选当前 Persona
        时使用默认项。管理标题仅供整理，不注入上下文。作者注顶部/底部只在聊天存在作者注时生效。
      </p>
      <section
        v-for="(item, index) in settings.draft.personas"
        :key="item.id"
        class="persona-entry"
      >
        <h3>Persona {{ index + 1 }}</h3>
        <div class="persona-entry__avatar">
          <TavernPersonaAvatar
            :id="item.id"
            :version="saved?.version ?? 0"
            :enabled="open && !!saved?.avatarIds?.includes(item.id)"
            :name="item.name"
            :alt="`Persona 头像 ${index + 1}`"
          />
          <el-button
            :disabled="dirty || !saved?.draft.personas.some((persona) => persona.id === item.id)"
            @click="chooseAvatar(item.id)"
            >替换 Persona 头像 {{ index + 1 }}</el-button
          >
          <el-button
            v-if="saved?.avatarIds?.includes(item.id)"
            :disabled="dirty"
            @click="changeAvatar(item.id, null)"
            >移除 Persona 头像 {{ index + 1 }}</el-button
          >
        </div>
        <el-form-item label="名称"
          ><el-input v-model="item.name" :aria-label="`Persona 名称 ${index + 1}`" maxlength="120"
        /></el-form-item>
        <el-form-item label="管理标题"
          ><el-input
            v-model="item.title"
            :aria-label="`Persona 管理标题 ${index + 1}`"
            maxlength="120"
        /></el-form-item>
        <el-form-item label="描述"
          ><el-input
            v-model="item.description"
            :aria-label="`Persona 描述 ${index + 1}`"
            type="textarea"
            :rows="3"
            maxlength="16000"
        /></el-form-item>
        <el-form-item label="描述位置"
          ><el-select v-model="item.position" :aria-label="`Persona 描述位置 ${index + 1}`"
            ><el-option
              v-for="[value, label] in personaPositions"
              :key="value"
              :value="value"
              :label="label" /></el-select
        ></el-form-item>
        <template v-if="item.position === 'history'">
          <el-form-item label="深度"
            ><el-input-number
              v-model="item.depth"
              :aria-label="`Persona 深度 ${index + 1}`"
              :min="0"
              :max="10000"
              :precision="0"
          /></el-form-item>
          <el-form-item label="消息角色"
            ><el-select v-model="item.role" :aria-label="`Persona 消息角色 ${index + 1}`"
              ><el-option
                v-for="role in ['system', 'user', 'assistant']"
                :key="role"
                :value="role"
                :label="role" /></el-select
          ></el-form-item>
        </template>
        <el-button type="danger" @click="remove(item.id)">移除此 Persona {{ index + 1 }}</el-button>
      </section>
      <el-button :disabled="settings.draft.personas.length >= 64" @click="add"
        >添加 Persona</el-button
      >
      <p>已保存版本 {{ settings.version }}。移除 Persona 不会清除旧消息中的名称。</p>
    </el-form>
    <template #footer>
      <el-button :disabled="busy || disabled" @click="reload">放弃修改并重新加载</el-button>
      <el-button :disabled="busy" @click="open = false">暂时关闭并保留草稿</el-button>
      <el-button type="primary" :disabled="busy || disabled || !valid" @click="save"
        >保存 Persona</el-button
      >
      <el-button
        :disabled="busy || disabled || !canSync || !selection?.id"
        @click="selection?.id && emit('sync', selection)"
        >将历史发言归属到已保存 Persona</el-button
      >
    </template>
  </el-dialog>
</template>

<style scoped>
.persona-entry__avatar {
  display: flex;
  gap: 0.5rem;
  align-items: center;
  flex-wrap: wrap;
  margin-block-end: 1rem;
}
.persona-entry {
  margin-block: 1rem;
  padding: 1rem;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
</style>
