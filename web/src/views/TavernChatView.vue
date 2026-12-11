<script setup lang="ts">
import TavernMacroTime from '@/components/TavernMacroTime.vue'
import TavernWorldKeywordScan from '@/components/TavernWorldKeywordScan.vue'
import { computed, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import { ElMessageBox, ElPagination } from 'element-plus'
import { useRoute, useRouter } from 'vue-router'
import TavernSafeMarkdown from '@/components/TavernSafeMarkdown.vue'
import TavernPromptSettings from '@/components/TavernPromptSettings.vue'
import TavernTemplateSettings from '@/components/TavernTemplateSettings.vue'
import TavernAuthorNotes from '@/components/TavernAuthorNotes.vue'
import TavernRegexSettings from '@/components/TavernRegexSettings.vue'
import TavernPersonaSettings from '@/components/TavernPersonaSettings.vue'
import TavernPersonaAvatar from '@/components/TavernPersonaAvatar.vue'
import TavernWorldBookBindings from '@/components/TavernWorldBookBindings.vue'
import type { TavernPersonaSelection } from '@/services/tavernPersonas'
import { promptModes } from '@/services/tavernPrompts'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { tavernCharacterPath, tavernCharacters } from '@/services/tavernCharacters'
import { tavernConversations, tavernMessageLimit } from '@/services/tavernConversations'
import type {
  TavernBranchKind,
  TavernChatMessage,
  TavernConversation,
  TavernConversationDetail,
  TavernChatImportFormat,
  TavernChatImportOptions,
  TavernContextInspection,
} from '@/services/tavernConversations'

const route = useRoute()
const router = useRouter()
const uuid = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i
const requestedChat = computed(() =>
  typeof route.params.conversationId === 'string' ? route.params.conversationId : '',
)
const roleId = computed(() => {
  const candidate = route.query.characterId
  return typeof candidate === 'string' && uuid.test(candidate) ? candidate : null
})
const personaAvatarIds = ref<string[]>([])
const personasReady = ref(false)
const personaSelection = ref<TavernPersonaSelection | null>(null)
const roleName = ref('')
const conversations = ref<TavernConversation[]>([])
const nextOffset = ref<number | null>(null)
const detail = ref<TavernConversationDetail | null>(null)
const archive = computed(() => detail.value?.conversation)
const context = shallowRef<TavernContextInspection | null>(null)
const contextOpen = ref(false)
const contextTokenizer = ref('cl100k_base')
const contextBudget = ref(8192)
const contextMode = ref('normal')
const contextPage = ref(1)
const contextKindLabels: Record<string, string> = {
  'character.name': '角色名称',
  'character.description': '人物描述',
  'character.personality': '性格',
  'character.scenario': '场景',
  'character.examples': '示例对话',
  'character.main-prompt': '角色主提示词覆盖',
  'character.post-history': '角色历史后指令覆盖',
  'prompt.main': '主提示词',
  'prompt.auxiliary': '辅助提示词',
  'prompt.post-history': '历史后指令',
  'prompt.module': '提示词模块',
  'persona.description': 'Persona 描述',
  'author-note': '作者注释',
  history: '聊天消息',
}
const worldBookScopeLabels: Record<string, string> = {
  global: '全局',
  character: '角色',
  persona: 'Persona',
  chat: '聊天',
}
const contextItems = computed(
  () => context.value?.items.slice((contextPage.value - 1) * 20, contextPage.value * 20) ?? [],
)
const access = ref<'loading' | 'allowed' | 'denied'>('loading')
const busy = ref(false)
const error = ref('')
const notice = ref('')
const newTitle = ref('')
const archiveInput = ref<HTMLInputElement | null>(null)
const importFormat = ref<TavernChatImportFormat>('jsonl')
const importHistory = ref(1)
const importRequest = shallowRef<{
  file: File
  id: string
  options: TavernChatImportOptions
} | null>(null)
const rename = ref<string | null>(null)
const branchDraft = ref<{
  messageId: string
  version: number
  title: string
  kind: TavernBranchKind
  request?: { id: string; title: string }
} | null>(null)
const createdCheckpoint = ref<TavernConversation | null>(null)
const draft = ref('')
const editor = ref<{ id: string; text: string } | null>(null)
const selected = ref<string[]>([])
const drafts = new Map<string, string>()
const copyRequests = new Map<string, string>()
let createRequest: { title: string; id: string } | null = null
let appendRequest: { text: string; id: string; persona: TavernPersonaSelection | null } | null =
  null
let scope = new AbortController()
let pendingPersonaRefresh = false

function chatLink(id?: string) {
  return {
    name: 'tavern-chat',
    params: { conversationId: id || '' },
    query: roleId.value ? { characterId: roleId.value } : {},
  }
}

function clearPrivateState() {
  pendingPersonaRefresh = false
  personaAvatarIds.value = []
  personaSelection.value = null
  personasReady.value = false
  context.value = null
  contextOpen.value = false
  importFormat.value = 'jsonl'
  importHistory.value = 1
  roleName.value = ''
  conversations.value = []
  detail.value = null
  nextOffset.value = null
  editor.value = null
  rename.value = null
  branchDraft.value = null
  createdCheckpoint.value = null
  selected.value = []
}

function personasSaved(selection: TavernPersonaSelection | null, avatars: string[], ready = true) {
  personaAvatarIds.value = avatars
  personaSelection.value = selection
  personasReady.value = ready
  context.value = null
}

async function syncPersona(selection: TavernPersonaSelection) {
  const chat = archive.value
  if (
    !chat ||
    !(await confirmAction(
      '将这个聊天中全部历史用户发言的身份改为已保存的 Persona？其他聊天和分支不会改变。',
      '同步历史身份',
      '同步身份',
    ))
  )
    return
  return run(async (signal) => {
    await tavernConversations.syncPersona(chat, selection, signal)
    if (signal.aborted) return
    context.value = null
    await refresh(signal)
    notice.value = '历史发言的身份已更新。'
  })
}

function personaChatChanged() {
  if (busy.value) {
    pendingPersonaRefresh = true
    return
  }
  void run(refresh)
}
watch(busy, (value) => {
  if (!value && pendingPersonaRefresh && access.value === 'allowed') {
    pendingPersonaRefresh = false
    void run(refresh)
  }
})

function promptsSaved() {
  context.value = null
  notice.value = '提示词设置已保存。'
}

function report(reason: unknown) {
  if (reason instanceof ApiError && reason.problem.code === 'TAVERN_PERSONA_CHANGED')
    appendRequest = null
  if (reason instanceof ApiError && [404, 409].includes(reason.status)) context.value = null
  if (reason instanceof ApiError && (reason.status === 401 || reason.status === 403)) {
    scope.abort()
    clearPrivateState()
    drafts.clear()
    copyRequests.clear()
    newTitle.value = ''
    draft.value = ''
    appendRequest = null
    createRequest = null
    importRequest.value = null
    access.value = 'denied'
    busy.value = false
    return
  }
  error.value =
    reason instanceof ApiError && reason.status === 429
      ? reason.message
      : reason instanceof ApiError && reason.problem.code === 'TAVERN_PERSONA_CHANGED'
        ? 'Persona 已在其他页面修改。请打开我的 Persona 重新加载，发言草稿已保留。'
        : reason instanceof ApiError && reason.problem.code === 'TAVERN_PROMPT_OVERRIDE_LIMIT'
          ? '角色提示词展开后超过 128 KiB。请减少重复的占位符或覆盖正文。'
          : reason instanceof ApiError && reason.problem.code === 'TAVERN_MACRO_LIMIT'
            ? '字段、历史、文本或选择宏展开达到大小或替换次数上限。请减少重复引用，原配置和发言保持。'
            : reason instanceof ApiError && reason.problem.code === 'TAVERN_MACRO_SEED_INVALID'
              ? '导入档案的固定选择种子无法读取。原档案和发言已保留，请核对 chat_metadata.chat_id_hash。'
              : reason instanceof ApiError && reason.problem.code === 'TAVERN_CONTEXT_LIMIT'
                ? '聊天内容超过本次上下文检查的大小上限。请先整理聊天或创建较早的分支。'
                : reason instanceof ApiError && reason.problem.code === 'TAVERN_CONTEXT_INVALID'
                  ? '上下文检查参数无效，请核对分词器和文本 token 上限。'
                  : reason instanceof ApiError && reason.status === 409
                    ? '聊天已在其他页面更新。请重新载入后再提交。'
                    : reason instanceof ApiError && reason.status === 404
                      ? '该聊天或角色已不可用。'
                      : reason instanceof ApiError && reason.status === 400
                        ? '文件或操作参数无效。请检查导入格式、历史序号及文件内容。'
                        : '操作未能确认，请重试。'
}

async function loadList(signal: AbortSignal, offset = 0) {
  const page = await tavernConversations.list(roleId.value, offset, signal)
  if (signal.aborted) return
  conversations.value =
    offset === 0
      ? page.items
      : [
          ...conversations.value,
          ...page.items.filter((item) => !conversations.value.some((old) => old.id === item.id)),
        ]
  nextOffset.value = page.nextOffset
}

async function loadChat(signal: AbortSignal, older = false) {
  const id = requestedChat.value
  if (!id) return
  if (!uuid.test(id)) throw new ApiError('聊天不存在', 404, {})
  const current = detail.value
  const prev =
    older && current?.before
      ? { before: current.before, version: current.conversation.version }
      : undefined
  const value = await tavernConversations.read(id, signal, prev)
  if (signal.aborted) return
  detail.value =
    prev && current ? { ...value, messages: [...value.messages, ...current.messages] } : value
}

async function initialize(signal: AbortSignal) {
  try {
    const page = await tavernCharacters.access(signal)
    if (signal.aborted) return
    if (!page.allowed) {
      report(new ApiError('酒馆未授权', 403, {}))
      return
    }
    access.value = 'allowed'
    await Promise.all([
      loadList(signal),
      loadChat(signal),
      roleId.value
        ? tavernCharacters
            .get(roleId.value, signal)
            .then((value) => {
              if (!signal.aborted) roleName.value = value.draft.name
            })
            .catch((reason: unknown) => {
              if (!(reason instanceof ApiError && reason.status === 404)) throw reason
            })
        : Promise.resolve(),
    ])
  } catch (reason) {
    if (!signal.aborted) report(reason)
  } finally {
    if (!signal.aborted) busy.value = false
  }
}

watch(
  () => [requestedChat.value, roleId.value, authSession.user.value?.subject] as const,
  ([id, , subject], previous) => {
    scope.abort()
    scope = new AbortController()
    if (previous?.[2] === subject) {
      const old = previous?.[0]
      if (old) {
        if (draft.value) drafts.set(old, draft.value)
        else drafts.delete(old)
      }
    } else {
      drafts.clear()
      copyRequests.clear()
    }
    clearPrivateState()
    access.value = 'loading'
    newTitle.value = ''
    draft.value = (id && drafts.get(id)) || ''
    appendRequest = null
    createRequest = null
    importRequest.value = null
    error.value = ''
    notice.value = ''
    if (!subject) return
    busy.value = true
    void initialize(scope.signal)
  },
  { immediate: true },
)
onBeforeUnmount(() => {
  scope.abort()
  drafts.clear()
  copyRequests.clear()
})

async function run(work: (signal: AbortSignal) => Promise<void>) {
  if (busy.value || access.value !== 'allowed') return
  const { signal } = scope
  busy.value = true
  error.value = ''
  notice.value = ''
  try {
    await work(signal)
  } catch (reason) {
    if (!signal.aborted) report(reason)
  } finally {
    if (!signal.aborted) busy.value = false
  }
}

async function refresh(signal: AbortSignal) {
  context.value = null
  selected.value = []
  await Promise.all([loadChat(signal), loadList(signal)])
}

watch([contextTokenizer, contextBudget, contextMode], () => {
  context.value = null
})

function inspectContext() {
  const chat = archive.value
  if (!chat || !personasReady.value) return
  contextOpen.value = true
  return run(async (signal) => {
    context.value = null
    const inspected = await tavernConversations.context(
      chat,
      contextTokenizer.value,
      contextBudget.value,
      signal,
      contextMode.value,
      personaSelection.value,
    )
    if (signal.aborted) return
    context.value = inspected
    contextPage.value = 1
  })
}

function createArchive() {
  const character = roleId.value
  const title = newTitle.value.trim()
  if (!character || !title) return
  if (createRequest?.title !== title) createRequest = { title, id: createIdempotencyKey() }
  const id = createRequest.id
  return run(async (signal) => {
    await tavernConversations.create(id, character, title, signal)
    if (!signal.aborted) await router.push(chatLink(id))
  })
}

function changeTitle() {
  const chat = archive.value
  const title = rename.value?.trim()
  if (!chat || !title) return
  return run(async (signal) => {
    await tavernConversations.rename(chat, title, signal)
    if (signal.aborted) return
    rename.value = null
    await refresh(signal)
  })
}

function downloadArchive(format: 'txt' | 'jsonl') {
  const chat = archive.value
  if (!chat) return
  return run(async (signal) => {
    const file =
      format === 'txt'
        ? await tavernConversations.exportText(chat, signal)
        : await tavernConversations.exportJsonl(chat, signal)
    if (signal.aborted) return
    const url = URL.createObjectURL(file)
    const link = document.createElement('a')
    link.href = url
    link.download = `tavern-chat-${chat.id}.${format}`
    link.click()
    window.setTimeout(() => URL.revokeObjectURL(url), 500)
  })
}

function importJsonl(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  const character = roleId.value
  if (!file || !character) return
  if (file.size > 16 * 1024 * 1024) {
    error.value = '聊天文件超过 16 MiB。'
    return
  }
  importRequest.value = {
    file,
    id: createIdempotencyKey(),
    options: {
      sourceFormat: importFormat.value,
      ...(importFormat.value === 'cai' ? { historyIndex: importHistory.value - 1 } : {}),
    },
  }
  return retryImport()
}

function retryImport() {
  const pending = importRequest.value
  const character = roleId.value
  if (!pending || !character) return
  return run(async (signal) => {
    const saved = await tavernConversations.importJsonl(
      pending.id,
      character,
      pending.file,
      signal,
      pending.options,
    )
    if (signal.aborted) return
    importRequest.value = null
    await router.push(chatLink(saved.id))
  })
}

function startBranch(message: TavernChatMessage, kind: TavernBranchKind) {
  const chat = archive.value
  if (!chat) return
  const suffix = kind === 'checkpoint' ? ' · 检查点' : ' · 分支'
  branchDraft.value = {
    messageId: message.id,
    version: chat.version,
    kind,
    title: chat.title.slice(0, 120 - suffix.length) + suffix,
  }
}

function createBranch() {
  const chat = archive.value
  const pending = branchDraft.value
  const title = pending?.title.trim()
  if (!chat || !pending || !title) return
  if (pending.request?.title !== title) pending.request = { id: createIdempotencyKey(), title }
  const id = pending.request.id
  return run(async (signal) => {
    const saved = await tavernConversations.branch(
      chat.id,
      id,
      {
        expectedVersion: pending.version,
        messageId: pending.messageId,
        title,
        kind: pending.kind,
      },
      signal,
    )
    if (signal.aborted) return
    branchDraft.value = null
    if (pending.kind === 'branch') {
      await router.push(chatLink(saved.id))
      return
    }
    createdCheckpoint.value = saved
    await loadList(signal)
  })
}

async function confirmAction(message: string, title = '确认删除', action = '删除') {
  const { signal } = scope
  try {
    await ElMessageBox.confirm(message, title, {
      type: 'warning',
      confirmButtonText: action,
      cancelButtonText: '取消',
    })
    return !signal.aborted
  } catch {
    return false
  }
}

async function deleteArchive() {
  const chat = archive.value
  if (!chat || !(await confirmAction('删除此聊天及其全部消息？已从它创建的档案会保留。'))) return
  return run(async (signal) => {
    await tavernConversations.delete(chat, signal)
    if (!signal.aborted) {
      drafts.delete(chat.id)
      draft.value = ''
      await router.push(chatLink())
    }
  })
}

function addMessage() {
  const chat = archive.value
  const text = draft.value
  if (!chat || !text.trim() || !personasReady.value) return
  if (appendRequest?.text !== text)
    appendRequest = { text, id: createIdempotencyKey(), persona: personaSelection.value }
  const { id, persona } = appendRequest
  return run(async (signal) => {
    await tavernConversations.append(chat, id, text, signal, persona)
    if (signal.aborted) return
    drafts.delete(chat.id)
    draft.value = ''
    appendRequest = null
    notice.value = '发言已保存。'
    await refresh(signal)
  })
}

function editMessage(message: TavernChatMessage, text: string, excluded: boolean) {
  const chat = archive.value
  if (!chat) return
  return run(async (signal) => {
    await tavernConversations.edit(chat, message.id, text, excluded, signal)
    if (signal.aborted) return
    editor.value = null
    await refresh(signal)
  })
}

function selectSwipe(message: TavernChatMessage, index: number) {
  const chat = archive.value
  if (!chat) return
  return run(async (signal) => {
    await tavernConversations.selectSwipe(chat, message.id, index, signal)
    if (!signal.aborted) await refresh(signal)
  })
}

function copyMessage(message: TavernChatMessage) {
  const chat = archive.value
  if (!chat) return
  const id = copyRequests.get(message.id) ?? createIdempotencyKey()
  copyRequests.set(message.id, id)
  return run(async (signal) => {
    await tavernConversations.copy(chat, message.id, id, signal)
    if (signal.aborted) return
    copyRequests.delete(message.id)
    await refresh(signal)
  })
}

function moveMessage(message: TavernChatMessage, direction: 'up' | 'down') {
  const chat = archive.value
  if (!chat) return
  return run(async (signal) => {
    await tavernConversations.move(chat, message.id, direction, signal)
    if (!signal.aborted) await refresh(signal)
  })
}

async function removeMessages(ids: string[]) {
  const chat = archive.value
  if (!chat || !ids.length || !(await confirmAction(`删除选中的 ${ids.length} 条消息？`))) return
  return run(async (signal) => {
    await tavernConversations.remove(chat, ids, signal)
    if (signal.aborted) return
    editor.value = null
    await refresh(signal)
  })
}
</script>

<template>
  <div class="tavern-chat">
    <header class="page-heading">
      <div><h1>酒馆聊天</h1></div>
      <TavernPersonaSettings
        v-if="access === 'allowed' && (!requestedChat || archive)"
        :key="requestedChat + (authSession.user.value?.subject || '')"
        :disabled="busy"
        :can-sync="!!archive"
        :conversation="archive"
        :character-id="archive?.characterId ?? roleId"
        :character-name="archive?.characterName ?? roleName"
        @changed="personaChatChanged"
        @error="report"
        @saved="personasSaved"
        @sync="syncPersona"
      />
      <TavernPromptSettings
        v-if="access === 'allowed'"
        :disabled="busy"
        @error="report"
        @saved="promptsSaved"
      />
      <TavernTemplateSettings
        v-if="access === 'allowed'"
        :key="authSession.user.value?.subject"
        :disabled="busy"
        @error="report"
        @saved="context = null"
      />
      <TavernAuthorNotes
        v-if="access === 'allowed' && (!requestedChat || archive)"
        :disabled="busy"
        :chat="archive ?? null"
        :character-id="archive?.characterId ?? roleId"
        @changed="personaChatChanged"
        @error="report"
        @saved="context = null"
      />
      <el-button tag="router-link" :to="tavernCharacterPath">角色库</el-button>
      <TavernRegexSettings
        v-if="access === 'allowed'"
        :disabled="busy"
        :character-id="archive?.characterId ?? roleId ?? ''"
        :chat="archive ?? null"
        :persona="personaSelection"
        @error="report"
      />
      <TavernWorldBookBindings
        v-if="access === 'allowed' && archive"
        :key="archive.id"
        scope="chat"
        :target-id="archive.id"
        :disabled="busy"
        @error="report"
      />
    </header>
    <el-alert
      v-if="access === 'denied'"
      title="当前账号没有酒馆使用权限"
      type="warning"
      :closable="false"
    />
    <template v-else>
      <el-alert v-if="error" :title="error" type="error" :closable="false" />
      <p v-if="notice" role="status">{{ notice }}</p>
      <div v-if="access === 'allowed'" class="tavern-chat__layout">
        <section class="panel tavern-chat__panel" aria-label="聊天档案">
          <div class="tavern-chat__actions">
            <h2>聊天档案</h2>
            <el-button v-if="roleId" tag="router-link" :to="{ name: 'tavern-chat' }"
              >全部档案</el-button
            >
          </div>
          <el-form
            v-if="roleName"
            label-position="top"
            :disabled="busy"
            @submit.prevent="createArchive"
          >
            <el-form-item :label="`${roleName}的新聊天`">
              <el-input v-model="newTitle" aria-label="新聊天标题" maxlength="120" />
            </el-form-item>
            <el-button type="primary" native-type="submit" :disabled="!newTitle.trim()"
              >新建聊天</el-button
            >
          </el-form>
          <template v-if="roleName">
            <el-form :disabled="busy" label-position="top">
              <el-form-item label="聊天导入格式">
                <el-select v-model="importFormat" aria-label="聊天导入格式">
                  <el-option label="SillyTavern / Whale Deck JSONL" value="jsonl" />
                  <el-option label="Oobabooga JSON" value="ooba" />
                  <el-option label="Agnai JSON" value="agnai" />
                  <el-option label="RisuAI JSON" value="risu" />
                  <el-option label="KoboldAI Lite JSON" value="kobold" />
                  <el-option label="Character.AI · CAI Tools JSON" value="cai" />
                </el-select>
              </el-form-item>
              <template v-if="importFormat === 'cai'">
                <el-form-item label="要导入的历史序号">
                  <el-input-number
                    v-model="importHistory"
                    aria-label="要导入的历史序号"
                    :min="1"
                    :max="10000"
                    :precision="0"
                    :value-on-clear="1"
                  />
                </el-form-item>
                <p>
                  请使用 CAI Tools 导出的文件。每次导入一段历史，序号从 1
                  开始；其他历史可再次选择导入。
                </p>
              </template>
            </el-form>
            <input
              ref="archiveInput"
              type="file"
              :accept="
                importFormat === 'jsonl' ? '.jsonl,application/x-ndjson' : '.json,application/json'
              "
              :aria-label="importFormat === 'jsonl' ? '选择聊天 JSONL 文件' : '选择聊天 JSON 文件'"
              hidden
              @change="importJsonl"
            />
            <el-button :disabled="busy" @click="archiveInput?.click()">{{
              importFormat === 'jsonl' ? '导入聊天 JSONL' : '导入聊天 JSON'
            }}</el-button>
            <el-button v-if="error && importRequest" :disabled="busy" @click="retryImport"
              >重试导入</el-button
            >
          </template>
          <el-button v-else tag="router-link" :to="tavernCharacterPath">选择角色新建聊天</el-button>
          <p v-if="!conversations.length && !busy">暂无聊天档案。</p>
          <ul v-else class="tavern-chat__archives">
            <li v-for="chat in conversations" :key="chat.id">
              <router-link
                :to="chatLink(chat.id)"
                :aria-current="archive?.id === chat.id ? 'page' : undefined"
              >
                {{ chat.title }}
                <small>
                  {{ chat.characterName }}
                  <template v-if="chat.origin">
                    · {{ chat.origin.kind === 'checkpoint' ? '检查点' : '分支' }}</template
                  >
                </small>
              </router-link>
            </li>
          </ul>
          <el-button
            v-if="nextOffset !== null"
            :disabled="busy"
            @click="() => run((signal) => loadList(signal, nextOffset ?? 0))"
          >
            更多档案
          </el-button>
        </section>
        <section v-if="archive && detail" class="panel tavern-chat__panel" aria-label="聊天记录">
          <div class="tavern-chat__actions">
            <h2>{{ archive.title }}</h2>
            <small>{{ archive.characterName }}</small>
            <el-tag v-if="archive.origin" type="info">{{
              archive.origin.kind === 'checkpoint' ? '检查点' : '分支'
            }}</el-tag>
            <template v-if="archive.origin">
              <el-button
                v-if="detail.parentAvailable"
                tag="router-link"
                :to="chatLink(archive.origin.parentId)"
              >
                返回父聊天
              </el-button>
              <small v-else>父聊天已删除</small>
            </template>
            <el-button :disabled="busy" @click="rename = archive.title">重命名</el-button>
            <el-button :disabled="busy" @click="downloadArchive('txt')">下载纯文本</el-button>
            <el-button :disabled="busy" @click="downloadArchive('jsonl')">下载 JSONL</el-button>
            <el-button :disabled="busy || !personasReady" @click="inspectContext"
              >检查基础上下文</el-button
            >
            <el-button :disabled="busy" @click="() => run(refresh)">重新载入</el-button>
            <el-button :disabled="busy" type="danger" text @click="deleteArchive"
              >删除聊天</el-button
            >
          </div>
          <section v-if="contextOpen" class="tavern-chat__context" aria-label="基础上下文检查">
            <div class="tavern-chat__actions">
              <h3>基础上下文</h3>
              <el-button :disabled="busy" text @click="contextOpen = false">收起上下文</el-button>
            </div>
            <p>检查提示词、当前角色资料和已纳入的聊天正文，此检查不会发送模型请求。</p>
            <p v-if="context?.macroProfile">
              已替换用户名、角色和 Persona
              基础字段宏及已保存聊天的末条发言、消息编号和候选编号宏；历史消息保留原文。
              显式引用历史宏会读取整段聊天，包括已排除的发言，不受当前分页影响。
              变量、生成状态及脚本宏尚未执行。
            </p>
            <p v-if="context?.macroProfile === 'identity-history-text-time-choice-v1'">
              支持换行 <code v-pre>{{ newline }}</code
              >、相邻换行裁剪 <code v-pre>{{ trim }}</code
              >、空操作 <code v-pre>{{ noop }}</code
              >、文本反转 <code v-pre>{{reverse:文本}}</code> 和注释 <code v-pre>{{//注释}}</code
              >。 这些语法按固定顺序处理，引用历史后不会重新执行较早的身份、换行和裁剪替换。
            </p>
            <p v-if="context?.macroProfile === 'identity-history-text-time-choice-v1'">
              随机选择 <code v-pre>{{random:甲,乙}}</code> 每次检查可变化；固定选择
              <code v-pre>{{pick:甲,乙}}</code>
              按聊天种子、原始正文和宏位置决定，改名和分支保留种子。
              双冒号列表保留选项空白，逗号列表会裁剪；导出档案携带种子。
            </p>
            <p v-if="context?.macroProfile === 'identity-history-text-time-choice-v1'">
              日期、时间、星期、自定义时间格式、UTC 偏移、时间差及 idle_duration
              使用服务端捕获的同一时间，默认语言和时区来自浏览器。历史消息正文保留原文。
            </p>
            <TavernMacroTime v-if="context?.macroTime" :value="context.macroTime" />
            <section v-if="context?.authorNote" aria-label="作者注释状态">
              <p v-if="context.authorNote.characterSettingsVersion">
                角色专属注释{{
                  context.authorNote.characterEnabled ? '已启用' : '未启用'
                }}，配置版本 {{ context.authorNote.characterSettingsVersion }}。
              </p>
              <p>
                作者注释：{{
                  context.authorNote.counterDisabled
                    ? '当前未启用'
                    : context.authorNote.messagesUntilInsertion === 0
                      ? '本次插入'
                      : '本次未插入'
                }}。 已读取
                {{ context.authorNote.userMessages }} 条用户发言，包含已排除和系统标记的用户发言。
              </p>
              <p v-if="!context.authorNote.counterDisabled">
                插入频率 {{ context.authorNote.interval }}，频率计数
                {{ context.authorNote.messagesUntilInsertion }}。
                {{
                  context.authorNote.allowWorldScan
                    ? '允许世界书扫描到期的注释正文。'
                    : '不扫描注释正文。'
                }}
              </p>
            </section>
            <el-alert
              v-if="context?.unresolvedMacroItems"
              type="warning"
              :closable="false"
              :title="`${context.unresolvedMacroItems} 个配置项目仍含未处理的宏，当前结果不是完整模型提示词。`"
            />
            <el-form :disabled="busy" label-position="top" @submit.prevent="inspectContext">
              <el-form-item label="生成场景">
                <el-select v-model="contextMode" aria-label="上下文生成场景">
                  <el-option
                    v-for="[value, label] in promptModes"
                    :key="value"
                    :value="value"
                    :label="label"
                  />
                </el-select>
              </el-form-item>
              <el-form-item label="上下文分词器">
                <el-select v-model="contextTokenizer" aria-label="上下文分词器">
                  <el-option label="cl100k_base" value="cl100k_base" />
                  <el-option label="o200k_base" value="o200k_base" />
                </el-select>
              </el-form-item>
              <el-form-item label="本次文本 token 上限">
                <!-- Keep the component's mount-only aria-disabled in sync with its native disabled state. -->
                <el-input-number
                  :key="busy ? 'context-busy' : 'context-ready'"
                  v-model="contextBudget"
                  aria-label="本次文本 token 上限"
                  :min="1"
                  :max="1000000"
                  :precision="0"
                  :value-on-clear="8192"
                />
              </el-form-item>
              <el-button native-type="submit" :disabled="busy || !personasReady"
                >重新检查上下文</el-button
              >
            </el-form>
            <template v-if="context">
              <p role="status">
                文本 token {{ context.textTokens }} / {{ context.maximumTextTokens }}，已排除
                {{ context.excludedMessages }} 条消息。
              </p>
              <p>
                使用 {{ context.tokenizer }}，聊天版本 {{ context.conversationVersion }}，角色版本
                {{ context.characterVersion }}，提示词版本
                {{ context.promptVersion ?? 0 }}。计数不含模型协议开销及回复额度。
              </p>
              <section v-if="context.worldBooks" aria-label="世界书来源快照">
                <h4>世界书来源</h4>
                <p v-if="!context.worldBooksApplied">
                  以下世界书已固定来源版本，尚未扫描关键词或注入提示词，不计入上方文本 token。
                </p>
                <p v-if="context.worldBooks.length === 0">本次没有连接的世界书。</p>
                <ul v-else>
                  <li v-for="book in context.worldBooks" :key="book.id">
                    {{ book.name }} · 版本 {{ book.version }} · {{ book.entries }} 条 ·
                    {{
                      book.scopes.map((scope) => worldBookScopeLabels[scope] ?? scope).join('、')
                    }}
                    {{ book.characterPrimary ? '· 角色主世界书' : '' }}
                  </li>
                </ul>
              </section>
              <TavernWorldKeywordScan
                v-if="archive"
                :conversation="archive"
                :persona-selection="personaSelection"
                :generation-mode="context.generationMode"
                :disabled="busy"
                @error="report"
              />
              <el-alert
                v-if="!context.fitsTextBudget"
                title="文本 token 已超过本次检查上限。"
                type="warning"
                :closable="false"
              />
              <ol class="tavern-chat__context-items">
                <li v-for="(item, index) in contextItems" :key="index">
                  <strong
                    >{{ contextKindLabels[item.kind] ?? item.kind }} · {{ item.role }} ·
                    {{ item.textTokens }} token {{ item.name ?? '' }}</strong
                  >
                  <pre>{{ item.content }}</pre>
                </li>
              </ol>
              <el-pagination
                v-if="context.items.length > 20"
                v-model:current-page="contextPage"
                :page-size="20"
                :total="context.items.length"
                layout="prev, pager, next"
                aria-label="上下文内容分页"
              />
            </template>
          </section>
          <p v-if="createdCheckpoint" role="status">
            检查点已保存。
            <router-link :to="chatLink(createdCheckpoint.id)">{{
              createdCheckpoint.title
            }}</router-link>
          </p>
          <el-form v-if="rename !== null" :disabled="busy" @submit.prevent="changeTitle">
            <el-input v-model="rename" aria-label="聊天标题" maxlength="120" />
            <el-button native-type="submit" :disabled="!rename.trim()">保存标题</el-button>
            <el-button @click="rename = null">取消</el-button>
          </el-form>
          <div class="tavern-chat__actions">
            <el-button
              v-if="detail.before !== null"
              :disabled="busy"
              @click="() => run((signal) => loadChat(signal, true))"
            >
              加载更早消息
            </el-button>
            <el-button
              v-if="selected.length"
              type="danger"
              text
              :disabled="busy"
              @click="removeMessages([...selected])"
            >
              删除选中消息（{{ selected.length }}）
            </el-button>
          </div>
          <p v-if="!detail.messages.length">暂无消息。</p>
          <ol class="tavern-chat__messages">
            <li
              v-for="(message, index) in detail.messages"
              :key="message.id"
              class="tavern-chat__message"
            >
              <div class="tavern-chat__actions">
                <TavernPersonaAvatar
                  v-if="message.identity?.id && personaAvatarIds.includes(message.identity.id)"
                  :id="message.identity.id"
                  :version="personaSelection?.settingsVersion ?? 0"
                  :enabled="true"
                  :name="message.identity.name"
                  :alt="`发言头像 ${message.identity.name}`"
                />
                <strong>{{
                  message.speaker === 'user'
                    ? message.identity?.name || '我'
                    : archive.characterName
                }}</strong>
                <el-tag v-if="message.excluded" type="info">已排除出上下文</el-tag>
                <label>
                  <input
                    v-model="selected"
                    type="checkbox"
                    :value="message.id"
                    :disabled="busy || (selected.length >= 100 && !selected.includes(message.id))"
                  />
                  选择消息 {{ message.position }}
                </label>
              </div>
              <el-form
                v-if="editor?.id === message.id"
                :disabled="busy"
                @submit.prevent="editMessage(message, editor.text, message.excluded)"
              >
                <el-input
                  v-model="editor.text"
                  aria-label="编辑消息正文"
                  type="textarea"
                  :maxlength="tavernMessageLimit"
                  :rows="4"
                />
                <el-button native-type="submit">保存消息</el-button>
                <el-button @click="editor = null">取消</el-button>
              </el-form>
              <template v-else>
                <TavernSafeMarkdown label="消息正文" :source="message.text" />
                <div
                  v-if="message.swipes && message.swipes.count > 1"
                  class="tavern-chat__actions"
                  role="group"
                  aria-label="候选回复"
                >
                  <el-button
                    size="small"
                    :disabled="busy || message.swipes.selected === 0"
                    @click="selectSwipe(message, message.swipes.selected - 1)"
                    >上一个候选</el-button
                  >
                  <span role="status"
                    >候选 {{ message.swipes.selected + 1 }} / {{ message.swipes.count }}</span
                  >
                  <el-button
                    size="small"
                    :disabled="busy || message.swipes.selected + 1 >= message.swipes.count"
                    @click="selectSwipe(message, message.swipes.selected + 1)"
                    >下一个候选</el-button
                  >
                </div>
                <div class="tavern-chat__actions">
                  <el-button
                    size="small"
                    :disabled="busy"
                    @click="editor = { id: message.id, text: message.text }"
                    >编辑</el-button
                  >
                  <el-button size="small" :disabled="busy" @click="copyMessage(message)"
                    >复制</el-button
                  >
                  <el-button size="small" :disabled="busy" @click="startBranch(message, 'branch')"
                    >从此分支</el-button
                  >
                  <el-button
                    size="small"
                    :disabled="busy"
                    @click="startBranch(message, 'checkpoint')"
                    >保存检查点</el-button
                  >
                  <el-button
                    size="small"
                    :disabled="busy || (!index && detail.before === null)"
                    @click="moveMessage(message, 'up')"
                    >上移</el-button
                  >
                  <el-button
                    size="small"
                    :disabled="busy || index === detail.messages.length - 1"
                    @click="moveMessage(message, 'down')"
                    >下移</el-button
                  >
                  <el-button
                    size="small"
                    :disabled="busy"
                    @click="editMessage(message, message.text, !message.excluded)"
                  >
                    {{ message.excluded ? '纳入上下文' : '排除出上下文' }}
                  </el-button>
                  <el-button
                    size="small"
                    type="danger"
                    text
                    :disabled="busy"
                    @click="removeMessages([message.id])"
                    >删除</el-button
                  >
                </div>
              </template>
              <el-form
                v-if="branchDraft?.messageId === message.id"
                label-position="top"
                :disabled="busy"
                @submit.prevent="createBranch"
              >
                <el-form-item
                  :label="branchDraft.kind === 'checkpoint' ? '检查点名称' : '分支名称'"
                >
                  <el-input v-model="branchDraft.title" aria-label="新档案名称" maxlength="120" />
                </el-form-item>
                <el-button
                  type="primary"
                  native-type="submit"
                  :disabled="!branchDraft.title.trim()"
                >
                  {{ branchDraft.kind === 'checkpoint' ? '创建检查点' : '创建并打开分支' }}
                </el-button>
                <el-button @click="branchDraft = null">取消</el-button>
              </el-form>
            </li>
          </ol>
          <el-form
            class="tavern-chat__composer"
            label-position="top"
            :disabled="busy"
            @submit.prevent="addMessage"
          >
            <el-form-item label="发言">
              <el-input
                v-model="draft"
                aria-label="发言"
                type="textarea"
                :rows="3"
                :maxlength="tavernMessageLimit"
              />
            </el-form-item>
            <el-button
              type="primary"
              native-type="submit"
              :disabled="!draft.trim() || !personasReady"
              >保存发言</el-button
            >
          </el-form>
        </section>
      </div>
    </template>
  </div>
</template>

<style scoped>
.tavern-chat__layout {
  display: grid;
  grid-template-columns: minmax(14rem, 22rem) minmax(0, 1fr);
  align-items: start;
  gap: 1rem;
}

.tavern-chat__panel {
  padding: 1rem;
  min-width: 0;
}
.tavern-chat__panel h2 {
  margin: 0;
  overflow-wrap: anywhere;
}
.tavern-chat__actions {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 0.5rem;
  margin-bottom: 0.5rem;
}
.tavern-chat__actions :deep(.el-button + .el-button) {
  margin-left: 0;
}
.tavern-chat__archives,
.tavern-chat__messages {
  list-style: none;
  padding: 0;
  margin: 0.75rem 0;
}
.tavern-chat__archives a {
  display: block;
  padding: 0.5rem;
  overflow-wrap: anywhere;
  color: var(--el-text-color-primary);
}
.tavern-chat__archives a[aria-current='page'] {
  background: var(--el-color-primary-light-9);
}
.tavern-chat__archives small {
  display: block;
  color: var(--el-text-color-secondary);
}
.tavern-chat__message {
  margin: 0 0 0.75rem;
  padding: 0.75rem;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
.tavern-chat__message section {
  margin-bottom: 0.5rem;
  overflow-wrap: anywhere;
}
.tavern-chat__composer {
  margin-top: 0.75rem;
}
.tavern-chat__context {
  margin: 1rem 0;
  padding: 1rem;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
.tavern-chat__context-items {
  padding-left: 1.5rem;
}
.tavern-chat__context pre {
  max-height: 24rem;
  overflow: auto;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

@media (max-width: 860px) {
  .tavern-chat__layout {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
