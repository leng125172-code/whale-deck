<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref } from 'vue'
import { ElDivider } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import {
  instructFlags,
  instructTextFields,
  readTemplateFile,
  tavernTemplates,
  type TavernTemplateCatalog,
  type TavernTemplateKind,
  type TavernTemplateSettings,
} from '@/services/tavernTemplates'

defineProps<{ disabled: boolean }>()
const emit = defineEmits<{ saved: []; error: [reason: unknown] }>()
const open = ref(false),
  busy = ref(false),
  error = ref('')
const current = ref<TavernTemplateSettings | null>(null)
const tab = ref<TavernTemplateKind>('context')
const choice = ref(''),
  presetName = ref(''),
  file = ref<HTMLInputElement | null>(null)
const scope = new AbortController()
const loadedDraft = ref('')
const dirty = computed(
  () => !!current.value && JSON.stringify(current.value.draft) !== loadedDraft.value,
)
const upstreamFile = ref<HTMLInputElement | null>(null)
const builtinCatalog = ref<TavernTemplateCatalog | null>(null)
const builtinChoice = ref('')
const migrationName = ref('')
const legacySystemPrompt = computed(() => {
  if (tab.value !== 'instruct') return null
  const source = current.value?.draft.instructPresets.find(
    (item) => item.id === choice.value,
  )?.source
  if (!source) return null
  try {
    const value: unknown = JSON.parse(source)
    if (
      value &&
      typeof value === 'object' &&
      'system_prompt' in value &&
      typeof value.system_prompt === 'string' &&
      value.system_prompt.length > 0
    )
      return value.system_prompt
  } catch {
    /* Imported source is validated again by the server. */
  }
  return null
})
const builtins = computed(
  () => builtinCatalog.value?.entries.filter((item) => item.kind === tab.value) ?? [],
)
const builtinExists = computed(
  () => catalog.value?.some((item) => item.id === builtinChoice.value) ?? false,
)
function loadBuiltins() {
  return run(async (signal) => {
    const value = await tavernTemplates.catalog(signal)
    if (!signal.aborted) builtinCatalog.value = value
  })
}
function importBuiltin(replace: boolean) {
  if (
    !current.value ||
    dirty.value ||
    !builtins.value.some((item) => item.id === builtinChoice.value)
  )
    return
  const id = builtinChoice.value,
    kind = tab.value,
    version = current.value.version
  return run(async (signal) => {
    const value = await tavernTemplates.importBuiltin(id, version, replace, signal)
    if (signal.aborted) return
    accept(value)
    tab.value = kind
    choice.value = id
    select()
    emit('saved')
  })
}
let transfer: { kind: TavernTemplateKind; id: string; replace: boolean } | null = null
function accept(value: TavernTemplateSettings) {
  current.value = value
  loadedDraft.value = JSON.stringify(value.draft)
}
function presetsFor(value: TavernTemplateSettings, kind: TavernTemplateKind) {
  return kind === 'context'
    ? value.draft.contextPresets
    : kind === 'instruct'
      ? value.draft.instructPresets
      : value.draft.systemPromptPresets
}
const catalog = computed(() => (current.value ? presetsFor(current.value, tab.value) : []))
onBeforeUnmount(() => {
  scope.abort()
  current.value = null
  loadedDraft.value = ''
  builtinCatalog.value = null
  builtinChoice.value = ''
  migrationName.value = ''
  transfer = null
})
const clone = <T,>(value: T): T => JSON.parse(JSON.stringify(value)) as T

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
      current.value = null
      loadedDraft.value = ''
      builtinCatalog.value = null
      builtinChoice.value = ''
      migrationName.value = ''
      transfer = null
      open.value = false
      emit('error', reason)
      return
    }
    error.value =
      reason instanceof ApiError && reason.status === 409
        ? '模板已在另一个会话更新。当前草稿已保留，核对后可重新加载。'
        : reason instanceof ApiError && reason.status === 413
          ? '模板或预设超出预算，请减少内容或数量后重试。当前草稿已保留。'
          : '操作未完成。请检查模板语法、预设名称、输入范围或文件格式，当前草稿已保留。'
  } finally {
    busy.value = false
  }
}
function resetChoice() {
  choice.value = ''
  presetName.value = ''
  builtinChoice.value = ''
  migrationName.value = ''
}
function show() {
  open.value = true
  if (!current.value) return reload()
}
function reload() {
  return run(async (signal) => {
    const value = await tavernTemplates.read(signal)
    if (!signal.aborted) {
      accept(value)
      resetChoice()
    }
  })
}
function save() {
  if (!current.value) return
  const pending = clone(current.value)
  return run(async (signal) => {
    const value = await tavernTemplates.save(pending, signal)
    if (!signal.aborted) {
      accept(value)
      emit('saved')
      open.value = false
    }
  })
}
function select() {
  presetName.value = catalog.value?.find((item) => item.id === choice.value)?.name ?? ''
  migrationName.value = presetName.value
}
function migrateSystemPrompt() {
  if (
    !current.value ||
    dirty.value ||
    legacySystemPrompt.value === null ||
    !migrationName.value.trim()
  )
    return
  const source = choice.value,
    id = createIdempotencyKey(),
    name = migrationName.value,
    version = current.value.version
  return run(async (signal) => {
    const value = await tavernTemplates.migrateSystemPrompt(source, id, name, version, signal)
    if (signal.aborted) return
    accept(value)
    tab.value = 'sysprompt'
    await nextTick()
    if (signal.aborted) return
    choice.value = id
    select()
    emit('saved')
  })
}
function loadPreset() {
  if (!current.value) return
  const draft = current.value.draft
  if (tab.value === 'context') {
    const preset = draft.contextPresets.find((item) => item.id === choice.value)
    if (preset) {
      draft.context = clone(preset.definition)
      draft.contextPresetId = preset.id
    }
  } else if (tab.value === 'instruct') {
    const preset = draft.instructPresets.find((item) => item.id === choice.value)
    if (preset) {
      draft.instruct = clone(preset.definition)
      draft.instructPresetId = preset.id
    }
  } else {
    const preset = draft.systemPromptPresets.find((item) => item.id === choice.value)
    if (preset) {
      draft.systemPrompt = clone(preset.definition)
      draft.systemPromptPresetId = preset.id
      draft.systemPromptEnabled = true
    }
  }
}
function putPreset(replace: boolean) {
  if (!current.value || !presetName.value.trim()) return
  const draft = current.value.draft
  if (
    !replace &&
    draft.contextPresets.length + draft.instructPresets.length + draft.systemPromptPresets.length >=
      64
  ) {
    error.value = '最多保留 64 个预设，请先删除不再使用的预设。'
    return
  }
  const id = replace ? choice.value : createIdempotencyKey()
  if (!id) return
  if (tab.value === 'context') {
    const existing = draft.contextPresets.findIndex((item) => item.id === id)
    const preset = {
      ...(existing >= 0 ? draft.contextPresets[existing] : {}),
      source:
        draft.contextPresets.find((item) => item.id === (replace ? id : draft.contextPresetId))
          ?.source ?? null,
      id,
      name: presetName.value,
      definition: clone(draft.context),
    }
    if (existing >= 0) draft.contextPresets.splice(existing, 1, preset)
    else draft.contextPresets.push(preset)
    draft.contextPresetId = id
  } else if (tab.value === 'instruct') {
    const existing = draft.instructPresets.findIndex((item) => item.id === id)
    const preset = {
      ...(existing >= 0 ? draft.instructPresets[existing] : {}),
      source:
        draft.instructPresets.find((item) => item.id === (replace ? id : draft.instructPresetId))
          ?.source ?? null,
      id,
      name: presetName.value,
      definition: clone(draft.instruct),
    }
    if (existing >= 0) draft.instructPresets.splice(existing, 1, preset)
    else draft.instructPresets.push(preset)
    draft.instructPresetId = id
  } else {
    const existing = draft.systemPromptPresets.findIndex((item) => item.id === id)
    const preset = {
      ...(existing >= 0 ? draft.systemPromptPresets[existing] : {}),
      source:
        draft.systemPromptPresets.find(
          (item) => item.id === (replace ? id : draft.systemPromptPresetId),
        )?.source ?? null,
      id,
      name: presetName.value,
      definition: clone(draft.systemPrompt),
    }
    if (existing >= 0) draft.systemPromptPresets.splice(existing, 1, preset)
    else draft.systemPromptPresets.push(preset)
    draft.systemPromptPresetId = id
  }
  choice.value = id
}
function removePreset() {
  if (!current.value) return
  const draft = current.value.draft
  if (tab.value === 'context') {
    draft.contextPresets = draft.contextPresets.filter((item) => item.id !== choice.value)
    if (draft.contextPresetId === choice.value) draft.contextPresetId = null
  } else if (tab.value === 'instruct') {
    draft.instructPresets = draft.instructPresets.filter((item) => item.id !== choice.value)
    if (draft.instructPresetId === choice.value) draft.instructPresetId = null
  } else {
    draft.systemPromptPresets = draft.systemPromptPresets.filter((item) => item.id !== choice.value)
    if (draft.systemPromptPresetId === choice.value) draft.systemPromptPresetId = null
  }
  resetChoice()
}
function exportFile() {
  if (!current.value) return
  const url = URL.createObjectURL(
    new Blob(
      [JSON.stringify({ format: 'whaledeck.templates.v1', draft: current.value.draft }, null, 2)],
      { type: 'application/json' },
    ),
  )
  const link = document.createElement('a')
  link.href = url
  link.download = 'whaledeck-templates.json'
  link.click()
  URL.revokeObjectURL(url)
}
function importFile(event: Event) {
  const input = event.target as HTMLInputElement,
    selected = input.files?.[0]
  input.value = ''
  if (!selected) return
  return run(async (signal) => {
    if (selected.size > 2 * 1024 * 1024) throw new Error('TEMPLATE_FILE_LIMIT')
    const draft = readTemplateFile(await selected.text())
    if (!signal.aborted && current.value) {
      current.value.draft = draft
      resetChoice()
    }
  })
}
function chooseUpstream(replace: boolean) {
  if (dirty.value || busy.value || !current.value || (replace && !choice.value)) return
  transfer = { kind: tab.value, id: replace ? choice.value : createIdempotencyKey(), replace }
  upstreamFile.value?.click()
}
function importUpstream(event: Event) {
  const input = event.target as HTMLInputElement,
    selected = input.files?.[0],
    request = transfer
  input.value = ''
  transfer = null
  if (!selected || !request || !current.value || dirty.value) return
  const version = current.value.version
  return run(async (signal) => {
    if (selected.size > 128 * 1024) throw new Error('TEMPLATE_FILE_LIMIT')
    const value = await tavernTemplates.importPreset(
      request.kind,
      request.id,
      version,
      request.replace,
      selected,
      signal,
    )
    if (signal.aborted) return
    accept(value)
    tab.value = request.kind
    choice.value = request.id
    presetName.value =
      presetsFor(value, request.kind).find((item) => item.id === request.id)?.name ?? ''
    emit('saved')
  })
}
function exportUpstream() {
  if (!current.value || dirty.value || !choice.value) return
  const kind = tab.value,
    id = choice.value,
    version = current.value.version
  return run(async (signal) => {
    const blob = await tavernTemplates.exportPreset(kind, id, version, signal)
    if (signal.aborted) return
    const url = URL.createObjectURL(blob),
      link = document.createElement('a')
    link.href = url
    link.download = `tavern-${kind}.json`
    link.click()
    URL.revokeObjectURL(url)
  })
}
</script>

<template>
  <el-button :disabled="disabled" @click="show">上下文模板</el-button>
  <el-dialog
    v-model="open"
    title="私有上下文与 Instruct 模板"
    width="min(920px, 96vw)"
    :close-on-click-modal="false"
  >
    <p>设置和预设仅属于当前账号。当前支持保存与恢复配置；完整聊天生成尚未接通。</p>
    <el-alert v-if="error" :title="error" type="error" :closable="false" role="alert" />
    <el-form v-if="current" :disabled="busy" label-position="top">
      <el-tabs v-model="tab" @tab-change="resetChoice">
        <el-tab-pane label="Context / Story" name="context">
          <el-form-item label="Story String 模板"
            ><el-input v-model="current.draft.context.storyString" type="textarea" :rows="10"
          /></el-form-item>
          <div class="template-grid">
            <el-form-item label="新聊天起始串"
              ><el-input v-model="current.draft.context.chatStart" type="textarea"
            /></el-form-item>
            <el-form-item label="示例对话分隔串"
              ><el-input v-model="current.draft.context.exampleSeparator" type="textarea"
            /></el-form-item>
            <el-form-item label="Story 插入位置"
              ><el-select v-model="current.draft.context.storyStringPosition"
                ><el-option :value="-1" label="不注入" /><el-option
                  :value="0"
                  label="主提示词" /><el-option :value="1" label="聊天历史" /><el-option
                  :value="2"
                  label="提示词之前" /></el-select
            ></el-form-item>
            <el-form-item label="历史插入角色"
              ><el-select v-model="current.draft.context.storyStringRole"
                ><el-option value="system" label="系统" /><el-option
                  value="user"
                  label="用户" /><el-option value="assistant" label="助手" /></el-select
            ></el-form-item>
            <el-form-item label="历史插入深度"
              ><el-input-number
                v-model="current.draft.context.storyStringDepth"
                :min="0"
                :max="10000"
                :precision="0"
            /></el-form-item>
          </div>
          <el-checkbox v-model="current.draft.context.useStopStrings"
            >使用 Context 分隔串作为停止字符串</el-checkbox
          >
          <el-checkbox v-model="current.draft.context.namesAsStopStrings"
            >使用名字作为停止字符串</el-checkbox
          >
        </el-tab-pane>
        <el-tab-pane label="Instruct" name="instruct">
          <div>
            <el-checkbox
              v-for="[key, label] in instructFlags"
              :key="key"
              v-model="current.draft.instruct[key]"
              >{{ label }}</el-checkbox
            >
          </div>
          <el-form-item label="名字策略"
            ><el-select v-model="current.draft.instruct.namesBehavior"
              ><el-option value="none" label="不添加名字" /><el-option
                value="force"
                label="按群聊和头像条件添加" /><el-option
                value="always"
                label="始终添加" /></el-select
          ></el-form-item>
          <div class="template-grid">
            <el-form-item v-for="[key, label] in instructTextFields" :key="key" :label="label"
              ><el-input v-model="current.draft.instruct[key]" type="textarea"
            /></el-form-item>
          </div>
        </el-tab-pane>
        <el-tab-pane label="系统提示词 / Text" name="sysprompt">
          <p>
            Text Completion 的系统提示词，与 Chat Completion
            的主提示词配置分别保存。完整生成尚未接通。
          </p>
          <el-checkbox v-model="current.draft.systemPromptEnabled"
            >启用 Text 系统提示词</el-checkbox
          >
          <el-form-item label="Text 系统提示词正文"
            ><el-input v-model="current.draft.systemPrompt.content" type="textarea" :rows="8"
          /></el-form-item>
          <el-form-item label="Text 历史后指令"
            ><el-input v-model="current.draft.systemPrompt.postHistory" type="textarea" :rows="5"
          /></el-form-item>
          <p>
            加入预设库不会启用。点击“载入所选预设”会启用并替换本页草稿，保存设置后持久生效；角色覆盖偏好沿用提示词设置。
          </p>
        </el-tab-pane>
      </el-tabs>
      <el-divider>当前分类的私有预设</el-divider>
      <el-form-item label="选择预设（载入会替换上方当前模板草稿）"
        ><el-select v-model="choice" clearable @change="select"
          ><el-option
            v-for="preset in catalog"
            :key="preset.id"
            :value="preset.id"
            :label="preset.name" /></el-select
      ></el-form-item>
      <el-form-item label="预设名称"
        ><el-input v-model="presetName" :maxlength="120"
      /></el-form-item>
      <div class="template-actions">
        <el-button :disabled="!choice || busy" @click="loadPreset">载入所选预设</el-button>
        <el-button :disabled="!presetName.trim() || busy" @click="putPreset(false)"
          >保存为新预设</el-button
        >
        <el-button :disabled="!choice || !presetName.trim() || busy" @click="putPreset(true)"
          >更新所选预设与名称</el-button
        >
        <el-button :disabled="!choice || busy" @click="removePreset">删除所选预设</el-button>
      </div>
      <p>预设操作和导入只修改当前草稿，点击“保存设置”后生效。重新加载会丢弃当前草稿。</p>
      <template v-if="legacySystemPrompt !== null">
        <el-divider>旧系统提示词</el-divider>
        <p>
          所选预设包含旧系统提示词。迁移会立即保存一个独立的系统预设，保留原
          Instruct，不会载入或启用。请先保存或重新加载当前草稿。
        </p>
        <el-form-item label="旧系统提示词预览">
          <el-input :model-value="legacySystemPrompt" type="textarea" :rows="4" readonly />
        </el-form-item>
        <el-form-item label="迁移后的系统预设名称">
          <el-input v-model="migrationName" :maxlength="120" />
        </el-form-item>
        <el-button :disabled="busy || dirty || !migrationName.trim()" @click="migrateSystemPrompt"
          >迁移为新系统预设</el-button
        >
      </template>
      <input
        ref="file"
        aria-label="WhaleDeck 模板草稿文件"
        type="file"
        accept="application/json,.json"
        hidden
        :disabled="busy"
        @change="importFile"
      />
      <el-button :disabled="busy" @click="file?.click()">导入 WhaleDeck 模板草稿</el-button>
      <el-button :disabled="busy" @click="exportFile">导出模板草稿</el-button>
      <el-divider>SillyTavern 预设</el-divider>
      <p>
        内置完整 Context / Instruct /
        系统提示词目录。加入后仅保存为当前账号的私有预设，不自动载入或激活。
      </p>
      <el-button :disabled="busy" @click="loadBuiltins">读取内置预设目录</el-button>
      <template v-if="builtinCatalog">
        <p>
          固定来源版本：{{ builtinCatalog.revision }}；目录共
          {{ builtinCatalog.entries.length }} 份。
        </p>
        <el-form-item label="当前分类的内置预设">
          <el-select v-model="builtinChoice" filterable clearable>
            <el-option
              v-for="preset in builtins"
              :key="preset.id"
              :value="preset.id"
              :label="preset.name"
            />
          </el-select>
        </el-form-item>
        <div class="template-actions">
          <el-button
            :disabled="busy || dirty || !builtinChoice || builtinExists"
            @click="importBuiltin(false)"
            >加入私有预设库</el-button
          >
          <el-button
            :disabled="busy || dirty || !builtinChoice || !builtinExists"
            @click="importBuiltin(true)"
            >用内置版本替换已有私有副本</el-button
          >
        </div>
      </template>
      <p>
        导入会立即保存到当前分类的预设库，不会激活模板。替换仅影响所选预设；请先保存或重新加载上方草稿，再进行操作。文件上限
        128KiB。
      </p>
      <input
        ref="upstreamFile"
        type="file"
        accept="application/json,.json"
        hidden
        :disabled="busy || dirty"
        aria-label="SillyTavern 预设文件"
        @change="importUpstream"
      />
      <div class="template-actions">
        <el-button :disabled="busy || dirty" @click="chooseUpstream(false)">导入为新预设</el-button>
        <el-button :disabled="busy || dirty || !choice" @click="chooseUpstream(true)"
          >替换已保存的所选预设</el-button
        >
        <el-button :disabled="busy || dirty || !choice" @click="exportUpstream"
          >导出已保存的所选预设</el-button
        >
      </div>
    </el-form>
    <template #footer
      ><div class="template-actions">
        <el-button :disabled="busy" @click="reload">重新加载模板</el-button
        ><el-button :disabled="busy" @click="open = false">关闭</el-button
        ><el-button type="primary" :loading="busy" :disabled="!current" @click="save"
          >保存设置</el-button
        >
      </div></template
    >
  </el-dialog>
</template>

<style scoped>
.template-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 0 18px;
}
.template-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.template-actions .el-button {
  margin-left: 0;
}
@media (max-width: 640px) {
  .template-grid {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
