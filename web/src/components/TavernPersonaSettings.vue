<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { ElRadio, ElRadioGroup } from 'element-plus'
import type { TavernConversation } from '@/services/tavernConversations'
import TavernPersonaAvatar from '@/components/TavernPersonaAvatar.vue'
import TavernWorldBookBindings from '@/components/TavernWorldBookBindings.vue'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import {
  personaPositions,
  personaAvatarLimit,
  personaBackupLimit,
  tavernPersonas,
  type TavernPersonaSettings,
  type TavernPersonaSelection,
  type TavernPersonaWorldBookBinding,
} from '@/services/tavernPersonas'

const props = defineProps<{
  disabled: boolean
  canSync: boolean
  conversation?: TavernConversation | null
  characterId?: string | null
  characterName?: string
}>()
const emit = defineEmits<{
  saved: [selection: TavernPersonaSelection | null, avatars: string[], ready: boolean]
  changed: []
  error: [reason: unknown]
  sync: [selection: TavernPersonaSelection]
}>()
const open = ref(false)
const choices = ref<string[]>([])
const choice = ref('')
const entryPreferred = ref<string | null>(null)
const busy = ref(false)
const settings = ref<TavernPersonaSettings | null>(null)
const saved = ref<TavernPersonaSettings | null>(null)
const error = ref('')
const avatarInput = ref<HTMLInputElement | null>(null)
const avatarTarget = ref<string | null>(null)
const restoreFile = ref<HTMLInputElement | null>(null)
const pendingRestore = ref<{
  backup: unknown
  name: string
  count: number
  version: number
  expectedBindings: TavernPersonaWorldBookBinding[]
  worldBooks: boolean
} | null>(null)
const restoreConfirmed = ref(false)
const notice = ref('')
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
  saved.value && !choices.value.length
    ? { id: selected.value?.id ?? null, settingsVersion: saved.value.version }
    : null,
)
const preferred = computed(() => {
  const draft = saved.value?.draft
  if (!draft) return null
  if (props.conversation?.personaId) return props.conversation.personaId
  const links = (draft.characterConnections ?? []).filter(
    (item) => item.characterId === props.characterId,
  )
  if (links.length === 1) return links[0]!.personaId
  if (links.length > 1) return entryPreferred.value
  return draft.defaultId
})
const temporary = computed(
  () => !!selected.value && !!preferred.value && selected.value.id !== preferred.value,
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
  pendingRestore.value = null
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
      pendingRestore.value = null
      open.value = false
      emit('error', reason)
      return
    }
    error.value =
      reason instanceof ApiError && reason.problem.code === 'TAVERN_PERSONA_BACKUP_INVALID'
        ? '备份内容或版本不受支持，请使用有效的 Persona 配置备份。'
        : reason instanceof ApiError && reason.status === 409
          ? 'Persona 已在其他页面修改。草稿已保留，请核对后重新加载。'
          : 'Persona 操作未完成。草稿已保留，请检查输入或稍后重试。'
  } finally {
    busy.value = false
  }
}
function adopt(value: TavernPersonaSettings) {
  const result = clone(value)
  result.draft.characterConnections ??= []
  result.draft.allowMultipleCharacterConnections ??= false
  result.draft.autoLock ??= false
  saved.value = result
  settings.value = clone(result)
  emit('saved', selection.value, result.avatarIds ?? [], !choices.value.length)
}
function reload() {
  pendingRestore.value = null
  restoreConfirmed.value = false
  return run(async (signal) => {
    const result = await tavernPersonas.read(signal)
    if (signal.aborted) return
    if (props.conversation) {
      const entry = await tavernPersonas.enter(props.conversation.id, result.version, null, signal)
      if (signal.aborted) return
      choices.value = entry.choices
      choice.value = ''
      entryPreferred.value = entry.selectedId
      adopt(entry.settings)
      if (entry.choices.length) open.value = true
      if (entry.conversation.version !== props.conversation.version) emit('changed')
    } else {
      choices.value = []
      adopt(result)
    }
  })
}
function backup() {
  if (dirty.value || !saved.value) return
  return run(async (signal) => {
    const file = await tavernPersonas.backup(signal)
    if (signal.aborted) return
    const url = URL.createObjectURL(file)
    const link = document.createElement('a')
    link.href = url
    link.download = 'whaledeck-personas.json'
    link.click()
    window.setTimeout(() => URL.revokeObjectURL(url), 500)
  })
}
function prepareRestore(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || !saved.value || dirty.value) return
  pendingRestore.value = null
  restoreConfirmed.value = false
  const version = saved.value.version
  return run(async (signal) => {
    if (file.size > personaBackupLimit) {
      error.value = 'Persona 备份文件不能超过 272 KiB。'
      return
    }
    let backup: unknown
    try {
      backup = JSON.parse(await file.text())
    } catch {
      if (!signal.aborted) error.value = '无法读取备份，请选择有效的 JSON 文件。'
      return
    }
    if (signal.aborted) return
    if (
      typeof backup !== 'object' ||
      !backup ||
      !('format' in backup) ||
      backup.format !== 'whaledeck.personas' ||
      !('schemaVersion' in backup) ||
      (backup.schemaVersion !== 1 && backup.schemaVersion !== 2) ||
      !('draft' in backup) ||
      typeof backup.draft !== 'object' ||
      !backup.draft ||
      !('personas' in backup.draft) ||
      !Array.isArray(backup.draft.personas) ||
      backup.draft.personas.length > 64
    ) {
      error.value = '备份内容或版本不受支持，请使用有效的 Persona 配置备份。'
      return
    }
    const current = await tavernPersonas.read(signal)
    if (signal.aborted) return
    if (current.version !== version) {
      error.value = 'Persona 已在其他页面修改。草稿已保留，请核对后重新加载。'
      return
    }
    pendingRestore.value = {
      backup,
      name: file.name,
      count: backup.draft.personas.length,
      version,
      expectedBindings: current.worldBookBindings ?? [],
      worldBooks: backup.schemaVersion === 2,
    }
    restoreConfirmed.value = false
  })
}
function restore() {
  const pending = pendingRestore.value
  if (!pending || !restoreConfirmed.value || dirty.value) return
  return run(async (signal) => {
    const result = await tavernPersonas.restore(
      pending.version,
      pending.backup,
      pending.expectedBindings,
      signal,
    )
    if (signal.aborted) return
    // A successful replacement is definitive even if the subsequent chat-entry read fails.
    pendingRestore.value = null
    restoreConfirmed.value = false
    choices.value = []
    adopt(result.settings)
    emit('changed')
    notice.value = `已恢复 ${result.settings.draft.personas.length} 个 Persona；跳过 ${result.skippedCharacterConnections} 个不可用的角色连接、${result.skippedWorldBookConnections ?? 0} 个不可用的世界书连接。`
    if (props.conversation) {
      const entry = await tavernPersonas.enter(
        props.conversation.id,
        result.settings.version,
        null,
        signal,
      )
      if (signal.aborted) return
      choices.value = entry.choices
      choice.value = ''
      entryPreferred.value = entry.selectedId
      adopt(entry.settings)
      if (entry.conversation.version !== props.conversation.version) emit('changed')
    }
    open.value = choices.value.length > 0
  })
}
function choose() {
  if (
    !props.conversation ||
    !saved.value ||
    !choice.value ||
    dirty.value ||
    !choices.value.includes(choice.value)
  )
    return
  const id = choice.value
  return run(async (signal) => {
    const entry = await tavernPersonas.enter(
      props.conversation!.id,
      saved.value!.version,
      id,
      signal,
    )
    if (signal.aborted) return
    choices.value = entry.choices
    entryPreferred.value = entry.selectedId
    adopt(entry.settings)
    if (entry.conversation.version !== props.conversation!.version) emit('changed')
    open.value = false
  })
}
function save() {
  if (!settings.value) return
  const snapshot = clone(settings.value)
  return run(async (signal) => {
    const pendingChoice = choices.value.length > 0
    const result = await tavernPersonas.save(
      snapshot,
      signal,
      pendingChoice ? null : props.conversation,
    )
    if (signal.aborted) return
    if (pendingChoice && props.conversation) {
      const entry = await tavernPersonas.enter(props.conversation.id, result.version, null, signal)
      if (signal.aborted) return
      choices.value = entry.choices
      choice.value = ''
      entryPreferred.value = entry.selectedId
      adopt(entry.settings)
    } else {
      choices.value = []
      adopt(result)
    }
    emit('changed')
    open.value = choices.value.length > 0
  })
}
function bindChat() {
  const chat = props.conversation
  if (!chat || !selection.value?.id || !saved.value || dirty.value) return
  const id = chat.personaId === selection.value.id ? null : selection.value.id
  return run(async (signal) => {
    const entry = await tavernPersonas.bind(chat, saved.value!.version, id, signal)
    if (signal.aborted) return
    adopt(entry.settings)
    emit('changed')
  })
}
function bindCharacter() {
  const draft = settings.value?.draft
  const characterId = props.characterId
  const personaId = draft?.activeId ?? draft?.defaultId
  if (!draft || !characterId || !personaId) return
  const links = draft.characterConnections ?? []
  const linked = links.some(
    (item) => item.characterId === characterId && item.personaId === personaId,
  )
  draft.characterConnections = links.filter(
    (item) =>
      !(
        item.characterId === characterId &&
        (draft.allowMultipleCharacterConnections !== true || item.personaId === personaId)
      ),
  )
  if (!linked) draft.characterConnections.push({ characterId, personaId })
}
function removeConnection(index: number) {
  settings.value?.draft.characterConnections?.splice(index, 1)
}
function characterNameFor(id: string) {
  return (
    saved.value?.characterNames?.find((item) => item.id === id)?.name ||
    (id === props.characterId
      ? (props.characterName ?? props.conversation?.characterName)
      : null) ||
    '已不可用的角色'
  )
}
function personaName(id: string) {
  return settings.value?.draft.personas.find((item) => item.id === id)?.name || '已移除的 Persona'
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
    adopt(result)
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
  draft.characterConnections = (draft.characterConnections ?? []).filter(
    (item) => item.personaId !== id,
  )
  draft.personas = draft.personas.filter((item) => item.id !== id)
  if (draft.activeId === id) draft.activeId = null
  if (draft.defaultId === id) draft.defaultId = null
}
function show() {
  open.value = true
  if (!settings.value) void reload()
}
function bindingError(reason: unknown) {
  return run(async () => {
    throw reason
  })
}
</script>

<template>
  <el-button :disabled="disabled || busy" @click="show"
    >我的 Persona{{ choices.length ? '：请选择' : selected ? `：${selected.name}` : '' }}</el-button
  >
  <p v-if="notice" role="status">{{ notice }}</p>
  <el-dialog
    v-model="open"
    title="我的 Persona"
    width="min(48rem, 94vw)"
    :close-on-click-modal="false"
  >
    <p>Persona 是你在聊天中的角色，不改变登录账户。切换后，过去的发言仍保留原来的身份。</p>
    <section aria-label="Persona 配置备份与恢复">
      <p>
        备份包含名称、描述、偏好、角色和专属世界书连接。世界书正文、头像与聊天绑定不包含在文件中；文件含内部连接，请自行保管。
      </p>
      <el-button :disabled="busy || disabled || dirty || !saved" @click="backup"
        >下载 Persona 配置备份</el-button
      >
      <el-button :disabled="busy || disabled || dirty || !saved" @click="restoreFile?.click()"
        >选择 Persona 备份文件</el-button
      >
      <input
        ref="restoreFile"
        type="file"
        accept="application/json,.json"
        hidden
        aria-label="Persona 备份文件"
        @change="prepareRestore"
      />
      <section v-if="pendingRestore" aria-label="确认恢复 Persona 配置">
        <p>
          {{ pendingRestore.name }}：{{ pendingRestore.count }} 个
          Persona。恢复将替换全部已保存配置，无法使用的角色连接会跳过。
        </p>
        <p v-if="pendingRestore.worldBooks">
          同时替换专属世界书连接，无法使用的书籍会跳过；不会恢复世界书正文。
        </p>
        <p v-else>这是旧版备份：相同身份的现有世界书连接保持。</p>
        <p>保留相同身份的现有头像和聊天绑定；被移除身份的头像和绑定会清理，旧发言名称保持。</p>
        <el-checkbox v-model="restoreConfirmed" :disabled="busy || disabled"
          >我已核对，替换当前 Persona 配置</el-checkbox
        >
        <el-button
          type="danger"
          :disabled="busy || disabled || dirty || !restoreConfirmed"
          @click="restore"
          >确认恢复 Persona 配置</el-button
        >
        <el-button :disabled="busy || disabled" @click="pendingRestore = null"
          >取消恢复 Persona 配置</el-button
        >
      </section>
    </section>
    <p v-if="temporary" role="status">当前为临时 Persona，重新进入聊天时会恢复绑定或默认选择。</p>
    <section v-if="choices.length" aria-label="选择聊天 Persona">
      <p>此角色连接了多个 Persona，请选择本次聊天使用的身份。修改了设置时，请先保存或放弃修改。</p>
      <el-radio-group v-model="choice" aria-label="本次聊天的 Persona" :disabled="busy || disabled">
        <el-radio v-for="id in choices" :key="id" :value="id">{{ personaName(id) }}</el-radio>
      </el-radio-group>
      <el-button :disabled="busy || disabled || !choice || dirty" @click="choose"
        >使用所选 Persona</el-button
      >
    </section>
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
        进入聊天时依次使用聊天绑定、角色绑定、默认 Persona，再保留当前选择。
        手动切换可临时覆盖，重新进入聊天时恢复。管理标题不注入上下文；作者注描述只在存在作者注时生效。
      </p>
      <el-checkbox v-model="settings.draft.allowMultipleCharacterConnections"
        >允许一个角色连接多个 Persona</el-checkbox
      >
      <el-checkbox v-model="settings.draft.autoLock">自动把选择绑定到聊天</el-checkbox>
      <p>自动绑定后，重新进入聊天会保留该身份。关闭多连接前，请先移除多余的角色连接。</p>
      <div class="persona-entry__avatar">
        <el-button :disabled="!conversation || !selection?.id || dirty" @click="bindChat">{{
          conversation?.personaId === selection?.id && !!selection?.id
            ? '解除当前聊天绑定'
            : '绑定当前聊天到已保存 Persona'
        }}</el-button>
        <el-button
          :disabled="!characterId || !(settings.draft.activeId ?? settings.draft.defaultId)"
          @click="bindCharacter"
          >切换当前角色与所选 Persona 的连接</el-button
        >
      </div>
      <ul aria-label="角色与 Persona 连接">
        <li
          v-for="(link, index) in settings.draft.characterConnections"
          :key="link.characterId + link.personaId"
        >
          {{ characterNameFor(link.characterId) }} · {{ personaName(link.personaId) }}
          <el-button @click="removeConnection(index)">移除角色连接 {{ index + 1 }}</el-button>
        </li>
      </ul>
      <section
        v-for="(item, index) in settings.draft.personas"
        :key="item.id"
        class="persona-entry"
      >
        <h3>Persona {{ index + 1 }}</h3>
        <TavernWorldBookBindings
          v-if="saved?.draft.personas.some((persona) => persona.id === item.id)"
          scope="persona"
          :target-id="item.id"
          :disabled="busy || disabled || dirty"
          @error="bindingError"
        />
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
