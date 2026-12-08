<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { ElMessageBox } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { tavernCharacters } from '@/services/tavernCharacters'
import type {
  TavernCharacter,
  TavernCharacterDraft,
  TavernCharacterPage,
} from '@/services/tavernCharacters'

const emptyDraft = (): TavernCharacterDraft => ({
  name: '',
  description: '',
  personality: '',
  scenario: '',
  greeting: '',
  alternateGreetings: [],
  exampleDialogue: '',
})
const fields = [
  { key: 'description', label: '人物描述', limit: 16000 },
  { key: 'personality', label: '性格摘要', limit: 8000 },
  { key: 'scenario', label: '场景设定', limit: 8000 },
  { key: 'greeting', label: '开场白', limit: 8000 },
  { key: 'exampleDialogue', label: '示例对话', limit: 16000 },
] as const
const access = ref<'checking' | 'allowed' | 'denied' | 'unavailable'>('checking')
const busy = ref(false)
const error = ref('')
const notice = ref('')
const searchInput = ref('')
const search = ref('')
const offset = ref(0)
const page = ref<TavernCharacterPage>({ items: [], nextOffset: null })
const selected = ref<TavernCharacter | null>(null)
const mode = ref<'new' | 'edit' | 'copy' | null>(null)
const draft = ref<TavernCharacterDraft>(emptyDraft())
const pendingId = ref('')
let controller = new AbortController()

function clearSelection() {
  selected.value = null
  draft.value = emptyDraft()
  mode.value = null
  pendingId.value = ''
}

async function run(action: (signal: AbortSignal) => Promise<void>) {
  if (busy.value) return
  const signal = controller.signal
  busy.value = true
  error.value = ''
  notice.value = ''
  try {
    await action(signal)
  } catch (reason) {
    if (signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      access.value = 'denied'
      page.value = { items: [], nextOffset: null }
      clearSelection()
    } else {
      if (access.value === 'checking') access.value = 'unavailable'
      error.value =
        reason instanceof ApiError && reason.status === 409
          ? '角色版本已变化或编号已登记，请重新读取角色后核对。'
          : '无法完成请求，请稍后重试。'
    }
  } finally {
    if (!signal.aborted) busy.value = false
  }
}

async function readList(targetOffset: number, query: string, signal: AbortSignal) {
  const value = await tavernCharacters.list(query, targetOffset, signal)
  if (signal.aborted) return
  page.value = value
  offset.value = targetOffset
  search.value = query
}

function refreshAccess() {
  return run(async (signal) => {
    access.value = 'checking'
    const result = await tavernCharacters.access(signal)
    if (signal.aborted) return
    if (!result.allowed) {
      access.value = 'denied'
      return
    }
    await readList(0, '', signal)
    if (!signal.aborted) access.value = 'allowed'
  })
}

watch(
  () => authSession.user.value?.subject,
  (subject) => {
    controller.abort()
    controller = new AbortController()
    busy.value = false
    searchInput.value = ''
    notice.value = ''
    page.value = { items: [], nextOffset: null }
    clearSelection()
    if (subject) void refreshAccess()
    else access.value = 'denied'
  },
  { immediate: true },
)
onBeforeUnmount(() => controller.abort())

function useCharacter(value: TavernCharacter) {
  selected.value = value
  draft.value = { ...value.draft, alternateGreetings: [...value.draft.alternateGreetings] }
  mode.value = 'edit'
  pendingId.value = ''
}

function loadCharacter(id: string) {
  return run(async (signal) => {
    const value = await tavernCharacters.get(id, signal)
    if (!signal.aborted) useCharacter(value)
  })
}

function startNew() {
  clearSelection()
  error.value = ''
  notice.value = ''
  pendingId.value = createIdempotencyKey()
  mode.value = 'new'
}

function startCopy() {
  if (!selected.value) return
  draft.value = emptyDraft()
  error.value = ''
  notice.value = ''
  pendingId.value = createIdempotencyKey()
  mode.value = 'copy'
}

function save() {
  return run(async (signal) => {
    const original = selected.value
    const id = pendingId.value
    const name = draft.value.name.trim()
    if (!name || !mode.value) return
    const value =
      mode.value === 'copy' && original
        ? await tavernCharacters.copy(original.id, id, original.version, name, signal)
        : await tavernCharacters.save(
            original?.id ?? id,
            original?.version ?? 0,
            draft.value,
            signal,
          )
    if (signal.aborted) return
    useCharacter(value)
    notice.value = '角色已保存。'
    await readList(0, search.value, signal)
  })
}

function remove() {
  return run(async (signal) => {
    const original = selected.value
    if (!original) return
    try {
      await ElMessageBox.confirm('删除后，角色内容将被清除。', '删除角色', {
        confirmButtonText: '删除',
        cancelButtonText: '取消',
        type: 'warning',
      })
    } catch {
      return
    }
    if (signal.aborted) return
    await tavernCharacters.remove(original.id, original.version, signal)
    if (signal.aborted) return
    clearSelection()
    notice.value = '角色已删除。'
    await readList(0, search.value, signal)
  })
}
</script>

<template>
  <div class="tavern-characters">
    <header class="page-heading">
      <h1>酒馆角色</h1>
      <el-button v-if="access === 'allowed'" type="primary" :disabled="busy" @click="startNew">
        新建角色
      </el-button>
    </header>
    <el-alert v-if="error" :title="error" type="error" :closable="false" />
    <p v-if="notice" class="tavern-characters__notice" role="status">{{ notice }}</p>
    <p v-if="access === 'checking'" role="status">正在核验酒馆权限</p>
    <el-empty v-else-if="access === 'denied'" description="当前账号没有酒馆使用权限" />
    <el-button v-else-if="access === 'unavailable'" @click="refreshAccess">重新检查</el-button>
    <div v-else class="tavern-characters__layout">
      <section class="panel tavern-characters__list" aria-label="角色列表">
        <el-form
          class="tavern-characters__search"
          @submit.prevent="run((signal) => readList(0, searchInput.trim(), signal))"
        >
          <el-input
            v-model="searchInput"
            aria-label="角色名称"
            maxlength="120"
            placeholder="搜索角色名称"
          />
          <el-button native-type="submit" :disabled="busy">搜索</el-button>
        </el-form>
        <p v-if="!page.items.length">暂无匹配角色</p>
        <ul v-else class="tavern-characters__items">
          <li v-for="item in page.items" :key="item.id">
            <el-button
              link
              :disabled="busy"
              :aria-current="selected?.id === item.id ? 'true' : undefined"
              @click="loadCharacter(item.id)"
            >
              {{ item.name }}
            </el-button>
          </li>
        </ul>
        <div v-if="offset || page.nextOffset !== null" class="tavern-characters__actions">
          <el-button
            :disabled="busy || offset === 0"
            @click="run((signal) => readList(Math.max(0, offset - 30), search, signal))"
          >
            上一页
          </el-button>
          <el-button
            :disabled="busy || page.nextOffset === null"
            @click="run((signal) => readList(page.nextOffset ?? offset, search, signal))"
          >
            下一页
          </el-button>
        </div>
      </section>
      <section v-if="mode" class="panel tavern-characters__editor" aria-label="角色编辑">
        <h2>{{ mode === 'new' ? '新建角色' : mode === 'copy' ? '复制角色' : '编辑角色' }}</h2>
        <el-form label-position="top" :disabled="busy" @submit.prevent="save">
          <el-form-item label="名称" required>
            <el-input v-model="draft.name" aria-label="名称" maxlength="120" />
          </el-form-item>
          <template v-if="mode !== 'copy'">
            <el-form-item v-for="field in fields" :key="field.key" :label="field.label">
              <el-input
                v-model="draft[field.key]"
                :aria-label="field.label"
                type="textarea"
                :maxlength="field.limit"
              />
            </el-form-item>
            <fieldset class="tavern-characters__greetings">
              <legend>备选开场白</legend>
              <div
                v-for="(_, index) in draft.alternateGreetings"
                :key="index"
                class="tavern-characters__alternate"
              >
                <el-input
                  v-model="draft.alternateGreetings[index]"
                  :aria-label="'备选开场白 ' + (index + 1)"
                  type="textarea"
                  maxlength="8000"
                />
                <el-button
                  :aria-label="'移除备选开场白 ' + (index + 1)"
                  @click="draft.alternateGreetings.splice(index, 1)"
                  >移除</el-button
                >
              </div>
              <el-button
                :disabled="draft.alternateGreetings.length >= 16"
                @click="draft.alternateGreetings.push('')"
                >添加备选开场白</el-button
              >
            </fieldset>
          </template>
          <div class="tavern-characters__actions">
            <el-button type="primary" native-type="submit" :disabled="!draft.name.trim()"
              >保存角色</el-button
            >
            <el-button v-if="mode === 'edit'" @click="startCopy">复制角色</el-button>
            <el-button v-if="mode === 'edit'" type="danger" plain @click="remove"
              >删除角色</el-button
            >
            <el-button
              v-if="error && (pendingId || selected)"
              @click="loadCharacter(pendingId || selected?.id || '')"
            >
              重新读取角色
            </el-button>
            <el-button @click="clearSelection">关闭编辑</el-button>
          </div>
        </el-form>
      </section>
    </div>
  </div>
</template>

<style scoped>
.tavern-characters {
  display: grid;
  gap: 16px;
}
.tavern-characters__notice {
  margin: 0;
  color: var(--el-text-color-regular);
}
.tavern-characters__layout {
  display: grid;
  align-items: start;
  grid-template-columns: minmax(0, 1fr) minmax(0, 2fr);
  gap: 16px;
}
.tavern-characters__list,
.tavern-characters__editor {
  min-width: 0;
  padding: 16px;
}
.tavern-characters__search {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  gap: 8px;
}
.tavern-characters__editor h2 {
  margin-top: 0;
}
.tavern-characters__items {
  display: grid;
  gap: 8px;
  padding: 0;
  list-style: none;
}
.tavern-characters__items .el-button {
  max-width: 100%;
  height: auto;
  text-align: start;
  white-space: normal;
  overflow-wrap: anywhere;
}
.tavern-characters__items .el-button[aria-current] {
  font-weight: 700;
}
.tavern-characters__actions,
.tavern-characters__alternate {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.tavern-characters__actions .el-button + .el-button {
  margin-left: 0;
}
.tavern-characters__greetings {
  min-width: 0;
  margin: 0 0 16px;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
.tavern-characters__alternate {
  margin-bottom: 8px;
}
@media (max-width: 760px) {
  .tavern-characters__layout {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
