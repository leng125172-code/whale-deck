<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElInputTag, ElMessageBox } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { tavernCharacters } from '@/services/tavernCharacters'
import TavernWorldBookBindings from '@/components/TavernWorldBookBindings.vue'
import TavernWorldScanSettings from '@/components/TavernWorldScanSettings.vue'
import TavernWorldEntryScanOptions from '@/components/TavernWorldEntryScanOptions.vue'
import TavernWorldEntryFilters from '@/components/TavernWorldEntryFilters.vue'
import TavernWorldEntryActivationOptions from '@/components/TavernWorldEntryActivationOptions.vue'
import {
  tavernWorldBooks,
  worldBookByteLimit,
  globalWorldBookTarget,
  type TavernWorldBook,
  type TavernWorldBookDraft,
  type TavernWorldBookPage,
  type TavernWorldEntry,
} from '@/services/tavernWorldBooks'

const access = ref<'checking' | 'allowed' | 'denied' | 'unavailable'>('checking')
const busy = ref(false)
const error = ref('')
const notice = ref('')
const search = ref('')
const appliedSearch = ref('')
const page = ref<TavernWorldBookPage>({ items: [], nextOffset: null })
const selected = ref<TavernWorldBook | null>(null)
const draft = ref<TavernWorldBookDraft | null>(null)
const pendingId = ref('')
const importInput = ref<HTMLInputElement | null>(null)
const importReplacing = ref(false)
const pendingImport = ref<{
  id: string
  version: number
  name: string
  count: number
  file: File
  replace: boolean
} | null>(null)
const importConfirmed = ref(false)
let controller = new AbortController()
const dirty = computed(
  () =>
    !!draft.value &&
    (!selected.value || JSON.stringify(draft.value) !== JSON.stringify(selected.value.draft)),
)
const valid = computed(
  () =>
    !!draft.value?.name.trim() &&
    draft.value.entries.every(
      (entry) => Number.isInteger(entry.order) && Number.isInteger(entry.depth),
    ),
)
const clone = <T,>(value: T): T => JSON.parse(JSON.stringify(value)) as T

function clearPrivate() {
  page.value = { items: [], nextOffset: null }
  selected.value = null
  draft.value = null
  pendingId.value = ''
  pendingImport.value = null
  importConfirmed.value = false
  notice.value = ''
}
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
      clearPrivate()
      access.value = 'denied'
    } else if (
      reason instanceof ApiError &&
      reason.problem.code?.startsWith('TAVERN_WORLD_FILTER_')
    ) {
      error.value =
        reason.status === 413
          ? '过滤引用达到上限，请使用已有标签或减少本次选择。草稿保留。'
          : '角色或标签引用无效或已变化。草稿保留，请重新读取候选并核对选择。'
    } else if (reason instanceof ApiError && reason.status === 409) {
      error.value =
        reason.problem.code === 'TAVERN_WORLDBOOK_BUDGET'
          ? '最多保存 64 本世界书，请先导出并移除不再使用的世界书。'
          : '世界书已变化。草稿和文件保留，请核对已保存结果后重试。'
    } else if (reason instanceof ApiError && [400, 413].includes(reason.status)) {
      error.value = '世界书内容或大小不符合要求。请检查名称、条目、字段及文件大小。'
    } else {
      if (access.value === 'checking') access.value = 'unavailable'
      error.value = '世界书操作未完成。草稿和文件保留，请稍后重试。'
    }
  } finally {
    if (!signal.aborted) busy.value = false
  }
}
async function readList(offset: number, query: string, signal: AbortSignal) {
  const result = await tavernWorldBooks.list(query, offset, signal)
  if (signal.aborted) return
  page.value = offset
    ? { items: [...page.value.items, ...result.items], nextOffset: result.nextOffset }
    : result
  appliedSearch.value = query
}
function refresh() {
  return run(async (signal) => {
    if (access.value !== 'allowed') {
      const result = await tavernCharacters.access(signal)
      if (signal.aborted) return
      access.value = result.allowed ? 'allowed' : 'denied'
      if (!result.allowed) return
    }
    await readList(0, search.value, signal)
  })
}
function bindingError(reason: unknown) {
  return run(async () => {
    throw reason
  })
}
function closeEditor() {
  if (busy.value) return
  draft.value = null
  selected.value = null
  pendingId.value = ''
}
function adopt(book: TavernWorldBook) {
  selected.value = book
  draft.value = clone(book.draft)
  pendingId.value = book.id
}
function load(id: string) {
  return run(async (signal) => {
    if (!(await confirmDiscard(signal))) return
    const value = await tavernWorldBooks.read(id, signal)
    if (!signal.aborted) adopt(value)
  })
}
function startNew() {
  return run(async (signal) => {
    if (!(await confirmDiscard(signal))) return
    selected.value = null
    pendingId.value = createIdempotencyKey()
    draft.value = { name: '', description: '', entries: [] }
  })
}
async function confirmDiscard(signal: AbortSignal) {
  if (dirty.value) {
    try {
      await ElMessageBox.confirm('尚未保存的世界书修改将丢失。是否继续？', '放弃世界书草稿', {
        confirmButtonText: '放弃修改',
        cancelButtonText: '保留草稿',
        type: 'warning',
      })
    } catch {
      return false
    }
  }
  return !signal.aborted
}
function save() {
  if (!draft.value || !pendingId.value || !valid.value) return
  const id = pendingId.value,
    version = selected.value?.version ?? 0,
    snapshot = clone(draft.value)
  snapshot.name = snapshot.name.trim()
  return run(async (signal) => {
    const value = await tavernWorldBooks.save(id, version, snapshot, signal)
    if (signal.aborted) return
    adopt(value)
    notice.value = '世界书已保存。'
    await readList(0, appliedSearch.value, signal)
  })
}
function addEntry(copy?: TavernWorldEntry) {
  if (busy.value || !draft.value || draft.value.entries.length >= 2048) return
  const ids = new Set(draft.value.entries.map((item) => item.uid))
  let uid = 0
  while (ids.has(uid)) uid++
  draft.value.entries.push(
    copy
      ? { ...clone(copy), uid }
      : {
          uid,
          keys: [],
          secondaryKeys: [],
          title: '',
          content: '',
          enabled: true,
          constant: false,
          selective: true,
          selectiveLogic: 0,
          order: 100,
          position: 0,
          depth: 4,
          role: 0,
        },
  )
}
function moveEntry(index: number, direction: number) {
  if (busy.value) return
  const entries = draft.value?.entries,
    target = index + direction
  if (!entries || target < 0 || target >= entries.length) return
  const item = entries.splice(index, 1)[0]!
  entries.splice(target, 0, item)
}
function download() {
  const book = selected.value
  if (!book || dirty.value) return
  return run(async (signal) => {
    const file = await tavernWorldBooks.export(book.id, book.version, signal)
    if (signal.aborted) return
    const url = URL.createObjectURL(file),
      link = document.createElement('a')
    link.href = url
    link.download = `whaledeck-worldbook-${book.id}.json`
    link.click()
    window.setTimeout(() => URL.revokeObjectURL(url), 500)
  })
}
function remove() {
  const book = selected.value
  if (!book) return
  return run(async (signal) => {
    try {
      await ElMessageBox.confirm('删除后将清除世界书正文。请先下载需要保留的内容。', '删除世界书', {
        confirmButtonText: '删除',
        cancelButtonText: '取消',
        type: 'warning',
      })
    } catch {
      return
    }
    if (signal.aborted) return
    await tavernWorldBooks.remove(book.id, book.version, signal)
    if (signal.aborted) return
    selected.value = null
    draft.value = null
    pendingId.value = ''
    notice.value = '世界书已删除。'
    await readList(0, appliedSearch.value, signal)
  })
}
function chooseImport(replace: boolean) {
  if (busy.value) return
  importReplacing.value = replace
  importInput.value?.click()
}
function prepareImport(event: Event) {
  const input = event.target as HTMLInputElement,
    file = input.files?.[0]
  input.value = ''
  if (!file) return
  const current = importReplacing.value ? selected.value : null
  if (importReplacing.value && !current) return
  return run(async (signal) => {
    if (file.size > worldBookByteLimit) {
      error.value = '世界书文件不能超过 1 MiB。'
      return
    }
    let source: unknown
    try {
      source = JSON.parse((await file.text()).replace(/^\uFEFF/, ''))
    } catch {
      if (!signal.aborted) error.value = '请选择有效的 JSON 世界书文件。'
      return
    }
    if (signal.aborted) return
    if (
      !source ||
      typeof source !== 'object' ||
      !('entries' in source) ||
      !source.entries ||
      typeof source.entries !== 'object' ||
      Array.isArray(source.entries)
    ) {
      error.value = '请选择包含 entries 对象的世界书文件。'
      return
    }
    pendingImport.value = {
      id: current?.id ?? createIdempotencyKey(),
      version: current?.version ?? 0,
      name:
        current?.draft.name ??
        (typeof ('name' in source && source.name) === 'string'
          ? String('name' in source && source.name)
          : file.name.replace(/\.json$/i, '')
        ).slice(0, 120),
      count: Object.keys(source.entries).length,
      file,
      replace: !!current,
    }
    importConfirmed.value = false
  })
}
function confirmImport() {
  const pending = pendingImport.value
  if (!pending || !importConfirmed.value || !pending.name.trim()) return
  return run(async (signal) => {
    const value = await tavernWorldBooks.import(
      pending.id,
      pending.version,
      pending.name.trim(),
      pending.file,
      signal,
    )
    if (signal.aborted) return
    adopt(value)
    pendingImport.value = null
    notice.value = '世界书已导入。'
    await readList(0, appliedSearch.value, signal)
  })
}
function readImportResult() {
  const pending = pendingImport.value
  if (!pending) return
  return run(async (signal) => {
    const value = await tavernWorldBooks.read(pending.id, signal)
    if (!signal.aborted) {
      adopt(value)
      pendingImport.value = null
    }
  })
}
watch(
  [() => authSession.user.value?.subject, () => authSession.user.value?.canUseTavern],
  ([subject]) => {
    controller.abort()
    controller = new AbortController()
    busy.value = false
    clearPrivate()
    search.value = ''
    appliedSearch.value = ''
    error.value = ''
    if (!subject) {
      access.value = 'denied'
      return
    }
    access.value = 'checking'
    void run(async (signal) => {
      const result = await tavernCharacters.access(signal)
      if (signal.aborted) return
      if (!result.allowed) {
        access.value = 'denied'
        return
      }
      access.value = 'allowed'
      await readList(0, '', signal)
    })
  },
  { immediate: true },
)
onBeforeUnmount(() => {
  controller.abort()
  clearPrivate()
})
</script>

<template>
  <div class="worldbooks">
    <header class="page-heading">
      <h1>世界书</h1>
      <div v-if="access === 'allowed'" class="worldbooks-actions">
        <TavernWorldBookBindings
          scope="global"
          :target-id="globalWorldBookTarget"
          :disabled="busy"
          @error="bindingError"
        />
        <TavernWorldScanSettings :disabled="busy" @error="bindingError" />
        <el-button :disabled="busy" @click="chooseImport(false)">导入世界书</el-button
        ><el-button type="primary" :disabled="busy" @click="startNew">新建世界书</el-button>
      </div>
    </header>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="notice" role="status">{{ notice }}</p>
    <p v-if="access === 'checking'">正在检查酒馆权限…</p>
    <p v-else-if="access === 'denied'">当前账号没有酒馆使用权限</p>
    <el-button v-else-if="access === 'unavailable'" :disabled="busy" @click="refresh"
      >重试读取世界书</el-button
    >
    <template v-else>
      <input
        ref="importInput"
        type="file"
        hidden
        accept=".json,application/json"
        aria-label="世界书 JSON 文件"
        @change="prepareImport"
      />
      <div class="worldbooks-layout">
        <section class="panel" aria-label="世界书列表">
          <el-form @submit.prevent="refresh"
            ><el-form-item label="搜索世界书"
              ><el-input v-model="search" aria-label="搜索世界书" maxlength="120"
            /></el-form-item>
            <el-button native-type="submit" :disabled="busy">搜索</el-button></el-form
          >
          <ul>
            <li v-for="book in page.items" :key="book.id">
              <el-button class="worldbook-name" :disabled="busy" @click="load(book.id)">{{
                book.name
              }}</el-button>
              <span>{{ book.entries }} 条</span>
            </li>
          </ul>
          <p v-if="!page.items.length">还没有匹配的世界书。</p>
          <el-button
            v-if="page.nextOffset !== null"
            :disabled="busy"
            @click="run((signal) => readList(page.nextOffset!, appliedSearch, signal))"
            >更多世界书</el-button
          >
        </section>
        <section v-if="draft" class="panel" aria-label="世界书编辑器">
          <h2>{{ selected ? '编辑世界书' : '新建世界书' }}</h2>
          <el-form label-position="top" :disabled="busy" @submit.prevent="save">
            <el-form-item label="世界书名称"
              ><el-input v-model="draft.name" aria-label="世界书名称" maxlength="120"
            /></el-form-item>
            <el-form-item label="世界书说明"
              ><el-input
                v-model="draft.description"
                aria-label="世界书说明"
                type="textarea"
                maxlength="8000"
            /></el-form-item>
            <p>条目按当前列表顺序导出。导入文件的其他字段会保留在导出文件中。</p>
            <section
              v-for="(entry, index) in draft.entries"
              :key="entry.uid"
              class="worldbook-entry"
              :aria-label="`世界书条目 ${index + 1}`"
            >
              <h3>条目 {{ index + 1 }} · UID {{ entry.uid }}</h3>
              <el-checkbox v-model="entry.enabled">启用条目 {{ index + 1 }}</el-checkbox>
              <el-form-item label="标题"
                ><el-input
                  v-model="entry.title"
                  :aria-label="`条目标题 ${index + 1}`"
                  maxlength="100"
              /></el-form-item>
              <el-form-item label="内容"
                ><el-input
                  v-model="entry.content"
                  :aria-label="`条目内容 ${index + 1}`"
                  type="textarea"
                  :rows="4"
                  maxlength="16000"
              /></el-form-item>
              <el-form-item label="关键词"
                ><ElInputTag
                  v-model="entry.keys"
                  :aria-label="`条目关键词 ${index + 1}`"
                  :max="128"
                  :maxlength="1024"
              /></el-form-item>
              <el-form-item label="辅助关键词"
                ><ElInputTag
                  v-model="entry.secondaryKeys"
                  :aria-label="`条目辅助关键词 ${index + 1}`"
                  :max="128"
                  :maxlength="1024"
              /></el-form-item>
              <el-checkbox v-model="entry.constant">常驻条目 {{ index + 1 }}</el-checkbox
              ><el-checkbox v-model="entry.selective">使用辅助匹配 {{ index + 1 }}</el-checkbox>
              <el-form-item label="辅助匹配逻辑"
                ><el-select v-model="entry.selectiveLogic" :aria-label="`辅助匹配逻辑 ${index + 1}`"
                  ><el-option
                    v-for="(label, value) in ['AND ANY', 'NOT ALL', 'NOT ANY', 'AND ALL']"
                    :key="value"
                    :value="value"
                    :label="label" /></el-select
              ></el-form-item>
              <el-form-item label="插入顺序"
                ><el-input-number
                  v-model="entry.order"
                  :aria-label="`插入顺序 ${index + 1}`"
                  :min="-1000000"
                  :max="1000000"
                  :precision="0"
              /></el-form-item>
              <el-form-item label="插入位置"
                ><el-select v-model="entry.position" :aria-label="`插入位置 ${index + 1}`"
                  ><el-option
                    v-for="(label, value) in [
                      '设定前',
                      '设定后',
                      '作者注顶部',
                      '作者注底部',
                      '历史指定深度',
                      '示例对话前',
                      '示例对话后',
                      '命名插槽',
                    ]"
                    :key="value"
                    :value="value"
                    :label="label" /></el-select
              ></el-form-item>
              <template v-if="entry.position === 4"
                ><el-form-item label="深度"
                  ><el-input-number
                    v-model="entry.depth"
                    :aria-label="`条目深度 ${index + 1}`"
                    :min="0"
                    :max="1000"
                    :precision="0"
                /></el-form-item>
                <el-form-item label="消息角色"
                  ><el-select v-model="entry.role" :aria-label="`条目消息角色 ${index + 1}`"
                    ><el-option
                      v-for="(label, value) in ['system', 'user', 'assistant']"
                      :key="value"
                      :value="value"
                      :label="label" /></el-select></el-form-item
              ></template>
              <TavernWorldEntryActivationOptions
                :key="`${selected?.id || pendingId}:${entry.uid}`"
                v-model:source="entry.source"
                :index="index + 1"
                :position="entry.position"
                :disabled="busy"
              />
              <TavernWorldEntryScanOptions
                v-model:source="entry.source"
                :index="index + 1"
                :disabled="busy"
              />
              <TavernWorldEntryFilters
                v-model:source="entry.source"
                v-model:selection="entry.filterSelection"
                :index="index + 1"
                :disabled="busy"
                @error="bindingError"
              />
              <div class="worldbooks-actions">
                <el-button :disabled="busy || index === 0" @click="moveEntry(index, -1)"
                  >上移条目 {{ index + 1 }}</el-button
                ><el-button
                  :disabled="busy || index === draft.entries.length - 1"
                  @click="moveEntry(index, 1)"
                  >下移条目 {{ index + 1 }}</el-button
                >
                <el-button :disabled="busy || draft.entries.length >= 2048" @click="addEntry(entry)"
                  >复制条目 {{ index + 1 }}</el-button
                ><el-button type="danger" :disabled="busy" @click="draft.entries.splice(index, 1)"
                  >移除条目 {{ index + 1 }}</el-button
                >
              </div>
            </section>
            <el-button :disabled="busy || draft.entries.length >= 2048" @click="addEntry()"
              >添加世界书条目</el-button
            >
            <p v-if="selected">
              已保存版本 {{ selected.version }}{{ dirty ? '，有未保存修改' : '' }}。
            </p>
            <div class="worldbooks-actions">
              <el-button type="primary" native-type="submit" :disabled="busy || !valid"
                >保存世界书</el-button
              >
              <el-button v-if="selected" :disabled="busy || dirty" @click="download"
                >下载世界书 JSON</el-button
              ><el-button v-if="selected" :disabled="busy" @click="chooseImport(true)"
                >用文件替换世界书</el-button
              >
              <el-button
                v-if="selected || error"
                :disabled="busy"
                @click="load(selected?.id || pendingId)"
                >重新读取（放弃草稿）</el-button
              ><el-button v-if="selected" type="danger" :disabled="busy" @click="remove"
                >删除世界书</el-button
              >
              <el-button :disabled="busy" @click="closeEditor">关闭世界书</el-button>
            </div>
          </el-form>
        </section>
      </div>
      <el-dialog
        :model-value="!!pendingImport"
        title="导入世界书"
        :close-on-click-modal="false"
        :close-on-press-escape="!busy"
        :show-close="!busy"
        width="min(36rem, 94vw)"
        @close="pendingImport = null"
      >
        <template v-if="pendingImport"
          ><p>
            {{ pendingImport.file.name }} · {{ pendingImport.count }} 个条目。{{
              pendingImport.replace ? '将替换当前已保存世界书及其条目。' : '将创建新的私有世界书。'
            }}
          </p>
          <el-form-item label="导入后的名称"
            ><el-input
              v-model="pendingImport.name"
              aria-label="导入后的名称"
              maxlength="120"
              :disabled="busy"
          /></el-form-item>
          <el-checkbox v-model="importConfirmed" :disabled="busy"
            >我已核对，确认导入{{ pendingImport.replace ? '并替换当前世界书' : '' }}</el-checkbox
          >
          <p v-if="error" role="alert">{{ error }}</p></template
        >
        <template #footer
          ><el-button :disabled="busy" @click="readImportResult">读取导入结果</el-button
          ><el-button :disabled="busy" @click="pendingImport = null">取消导入</el-button>
          <el-button
            type="primary"
            :disabled="busy || !importConfirmed || !pendingImport?.name.trim()"
            @click="confirmImport"
            >确认导入世界书</el-button
          ></template
        >
      </el-dialog>
    </template>
  </div>
</template>

<style scoped>
.worldbooks {
  display: grid;
  gap: 1rem;
}
.worldbooks-layout {
  display: grid;
  grid-template-columns: minmax(14rem, 20rem) minmax(0, 1fr);
  gap: 1rem;
  align-items: start;
}
.worldbooks-layout > section {
  min-width: 0;
}
.worldbooks-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 0.5rem;
}
.worldbook-name {
  max-width: 100%;
  min-height: var(--el-component-size);
  height: auto;
  white-space: normal;
  text-align: start;
}
.worldbook-name :deep(span) {
  min-width: 0;
  overflow-wrap: anywhere;
}
.worldbook-entry {
  margin-block: 1rem;
  padding: 1rem;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
@media (max-width: 860px) {
  .worldbooks-layout {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
