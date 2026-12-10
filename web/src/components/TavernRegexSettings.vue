<script setup lang="ts">
import TavernMacroTime from '@/components/TavernMacroTime.vue'
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElCheckboxGroup, ElMessageBox } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import type { TavernConversation } from '@/services/tavernConversations'
import type { TavernPersonaSelection } from '@/services/tavernPersonas'
import {
  globalRegexTarget,
  tavernRegex,
  type TavernRegexInspection,
  type TavernRegexScript,
  type TavernRegexSettings,
  type RegexTestContext,
} from '@/services/tavernRegex'

const props = defineProps<{
  disabled: boolean
  characterId: string
  chat: TavernConversation | null
  persona: TavernPersonaSelection | null
}>()
const emit = defineEmits<{ error: [reason: unknown] }>()
const open = ref(false),
  busy = ref(false),
  error = ref(''),
  notice = ref(''),
  conflict = ref(false)
const savedGlobal = ref<TavernRegexSettings | null>(null),
  savedCharacter = ref<TavernRegexSettings | null>(null)
const target = ref(globalRegexTarget),
  draft = ref<TavernRegexSettings | null>(null),
  selectedId = ref('')
const fileInput = ref<HTMLInputElement | null>(null)
const selected = computed(() => draft.value?.scripts.find((rule) => rule.id === selectedId.value))
const original = computed(() =>
  target.value === globalRegexTarget ? savedGlobal.value : savedCharacter.value,
)
const dirty = computed(() => JSON.stringify(draft.value) !== JSON.stringify(original.value))
const counterpart = computed(() =>
  target.value === globalRegexTarget ? savedCharacter.value : savedGlobal.value,
)
const testText = ref(''),
  result = ref<TavernRegexInspection | null>(null),
  useDepth = ref(false),
  testDepth = ref(0)
const testContext = ref<RegexTestContext>({
  placement: 5,
  isMarkdown: false,
  isPrompt: true,
  isEdit: false,
  depth: null,
})
const placements = [
  [1, '用户输入'],
  [2, 'AI 输出'],
  [3, '斜杠命令'],
  [5, '世界书'],
  [6, '推理'],
  [0, '旧显示'],
] as const
const rulePlacements = [...placements, [4, '旧发送（不执行）']] as const
const operationErrors: Record<string, string> = {
  TAVERN_REGEX_INVALID: '规则字段、文件格式或捕获引用无效。草稿已保留。',
  TAVERN_CHARACTER_CARD_INVALID: '规则不能写入当前角色卡，请检查嵌套字段；草稿已保留。',
  TAVERN_CHARACTER_CARD_METADATA_TOO_LARGE: '角色卡资料与规则过大，请减少内容；草稿已保留。',
  TAVERN_CHARACTER_CARD_EXPORT_TOO_LARGE: '保存后角色卡将超过大小上限，请减少内容；草稿已保留。',
  TAVERN_REGEX_LIMIT: '规则或测试达到处理上限，请减少内容后重试。',
  TAVERN_REGEX_BUDGET: '个人规则存储预算已满，请先移除不再使用的规则。',
  TAVERN_REGEX_BUSY: '当前规则操作尚未结束，请稍后重试。',
  TAVERN_REGEX_REQUIRES_MACROS: '替换文本包含当前尚不能处理的宏，测试未完成。',
  TAVERN_REGEX_TIMEOUT: '表达式超过运行时间限制，测试已停止。',
}
const decisionLabels: Record<string, string> = {
  applied: '已处理',
  disabled: '规则已停用',
  'extension-disabled': '扩展已停用',
  'scope-not-allowed': '尚未允许角色规则',
  'mode-filtered': '不适用此处理阶段',
  'edit-filtered': '编辑时不运行',
  'depth-filtered': '不在深度范围内',
  'placement-filtered': '不适用此位置',
  'empty-input-or-pattern': '输入或表达式为空',
  'invalid-pattern': '表达式无效，已跳过',
}
function decisionName(scope: string, id: string) {
  const value = scope === 'global' ? savedGlobal.value : savedCharacter.value
  return (
    (scope === 'global' ? '我的全局' : '当前角色') +
    ' / ' +
    (value?.scripts.find((rule) => rule.id === id)?.scriptName ?? '规则')
  )
}
let controller = new AbortController()
function clone<T>(value: T): T {
  return JSON.parse(JSON.stringify(value)) as T
}
function clear() {
  controller.abort()
  controller = new AbortController()
  open.value = false
  busy.value = false
  savedGlobal.value = null
  savedCharacter.value = null
  draft.value = null
  selectedId.value = ''
  error.value = ''
  notice.value = ''
  conflict.value = false
  result.value = null
  testText.value = ''
  target.value = globalRegexTarget
}
watch(
  [
    () => authSession.user.value?.subject,
    () => authSession.user.value?.canUseTavern,
    () => props.characterId,
    () => props.chat?.id,
  ],
  clear,
)
onBeforeUnmount(() => {
  controller.abort()
  draft.value = null
  savedGlobal.value = null
  savedCharacter.value = null
  result.value = null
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
      clear()
      emit('error', reason)
      return
    }
    conflict.value = reason instanceof ApiError && reason.status === 409
    error.value = conflict.value
      ? '规则已被其他会话修改。草稿保留，请明确保留或放弃后重新读取。'
      : reason instanceof ApiError
        ? (operationErrors[reason.problem.code ?? ''] ?? reason.message)
        : '操作未完成。草稿已保留，请检查输入后重试。'
  } finally {
    if (!signal.aborted) busy.value = false
  }
}
function assign(value: TavernRegexSettings) {
  if (value.targetId === globalRegexTarget) savedGlobal.value = value
  else savedCharacter.value = value
  if (value.targetId === target.value) {
    draft.value = clone(value)
    if (!value.scripts.some((rule) => rule.id === selectedId.value))
      selectedId.value = value.scripts[0]?.id ?? ''
  }
  result.value = null
}
async function load(signal: AbortSignal) {
  const [global, character] = await Promise.all([
    tavernRegex.read(globalRegexTarget, signal),
    props.characterId ? tavernRegex.read(props.characterId, signal) : Promise.resolve(null),
  ])
  if (signal.aborted) return
  savedGlobal.value = global
  savedCharacter.value = character
  const value = target.value === globalRegexTarget ? global : character
  if (value) assign(value)
  conflict.value = false
}
function show() {
  open.value = true
  if (!draft.value) void run(load)
}
async function confirm(message: string) {
  try {
    await ElMessageBox.confirm(message, '确认操作', {
      confirmButtonText: '确认',
      cancelButtonText: '取消',
      type: 'warning',
    })
    return true
  } catch {
    return false
  }
}
function reload() {
  return run(async (signal) => {
    if (dirty.value && !(await confirm('放弃未保存的正则草稿并重新读取？'))) return
    await load(signal)
  })
}
function changeTarget(value: string) {
  value = value.toLowerCase()
  if (value === target.value) return
  return run(async (signal) => {
    if (dirty.value && !(await confirm('切换范围将放弃当前未保存草稿，是否继续？'))) return
    if (signal.aborted) return
    target.value = value
    conflict.value = false
    const current = value === globalRegexTarget ? savedGlobal.value : savedCharacter.value
    if (current) assign(current)
    else await load(signal)
  })
}
function save() {
  if (!draft.value) return
  const pending = clone(draft.value)
  return run(async (signal) => {
    const value = await tavernRegex.save(pending, signal)
    if (!signal.aborted) {
      assign(value)
      conflict.value = false
      notice.value = '正则规则已保存。'
    }
  })
}
function add(copy = false) {
  if (!draft.value || draft.value.scripts.length >= 64) return
  const rule: TavernRegexScript =
    copy && selected.value
      ? clone(selected.value)
      : {
          id: '',
          scriptName: '新规则',
          findRegex: '',
          replaceString: '',
          trimStrings: [],
          placement: [5],
          disabled: false,
          markdownOnly: false,
          promptOnly: true,
          runOnEdit: false,
          substituteRegex: 0,
          minDepth: null,
          maxDepth: null,
        }
  rule.id = createIdempotencyKey()
  if (copy) rule.scriptName = (rule.scriptName + ' 副本').slice(0, 120)
  draft.value.scripts.push(rule)
  selectedId.value = rule.id
  result.value = null
}
function remove() {
  if (!draft.value || !selected.value) return
  draft.value.scripts = draft.value.scripts.filter((rule) => rule.id !== selectedId.value)
  selectedId.value = draft.value.scripts[0]?.id ?? ''
  result.value = null
}
function reorder(delta: number) {
  if (!draft.value) return
  const index = draft.value.scripts.findIndex((rule) => rule.id === selectedId.value),
    next = index + delta
  if (index < 0 || next < 0 || next >= draft.value.scripts.length) return
  const [rule] = draft.value.scripts.splice(index, 1)
  if (rule) draft.value.scripts.splice(next, 0, rule)
}
function move() {
  if (dirty.value || !original.value || !counterpart.value || !selected.value) return
  const from = clone(original.value),
    to = clone(counterpart.value),
    id = selected.value.id
  return run(async (signal) => {
    if (!(await confirm('将此已保存规则移到另一范围？目标范围的执行开关保持原样。'))) return
    const values = await tavernRegex.move(from, to, id, signal)
    if (!signal.aborted) {
      assign(values.target)
      assign(values.source)
      notice.value = '规则已完整移动。'
    }
  })
}
function importFile(event: Event) {
  const input = event.target as HTMLInputElement,
    file = input.files?.[0]
  input.value = ''
  if (!file || !draft.value) return
  if (file.size > 1024 * 1024) {
    error.value = '文件不能超过 1 MiB。'
    return
  }
  const previous = clone(draft.value)
  return run(async (signal) => {
    if (
      !(await confirm(
        '使用文件替换当前范围的全部已保存规则？当前草稿将被替换，范围执行开关保持原样。',
      ))
    )
      return
    const value = await tavernRegex.importFile(previous, file, signal)
    if (!signal.aborted) {
      assign(value)
      notice.value = '规则已导入，执行开关保持原样。'
    }
  })
}
function exportFile() {
  if (!original.value) return
  const saved = clone(original.value)
  return run(async (signal) => {
    const blob = await tavernRegex.exportFile(saved, signal)
    if (signal.aborted) return
    const url = URL.createObjectURL(blob),
      link = document.createElement('a')
    try {
      link.href = url
      link.download = 'whaledeck-regex.json'
      link.click()
    } finally {
      URL.revokeObjectURL(url)
    }
    notice.value = '已下载已保存规则，未保存草稿不包含在文件中。'
  })
}
function inspect() {
  if (!props.chat || !savedGlobal.value || !savedCharacter.value || dirty.value) return
  const chat = props.chat,
    global = savedGlobal.value,
    character = savedCharacter.value
  const context = { ...testContext.value, depth: useDepth.value ? testDepth.value : null }
  return run(async (signal) => {
    const value = await tavernRegex.inspect(
      chat,
      global,
      character,
      testText.value,
      context,
      props.persona,
      signal,
    )
    if (!signal.aborted) result.value = value
  })
}
</script>

<template>
  <el-button :disabled="disabled" @click="show">正则规则</el-button>
  <el-dialog
    v-model="open"
    title="正则规则"
    width="min(1000px, calc(100vw - 24px))"
    :close-on-click-modal="false"
  >
    <el-alert
      title="当前可保存规则并对照测试，尚未作用于消息发送和生成。"
      type="info"
      :closable="false"
    />
    <el-alert v-if="error" :title="error" type="error" :closable="false" role="alert" />
    <el-alert v-if="notice" :title="notice" type="success" :closable="false" role="status" />
    <div class="regex-actions">
      <el-button
        :type="target === globalRegexTarget ? 'primary' : 'default'"
        :disabled="busy"
        @click="changeTarget(globalRegexTarget)"
        >我的全局规则</el-button
      >
      <el-button
        :type="target !== globalRegexTarget ? 'primary' : 'default'"
        :disabled="busy || !characterId"
        @click="changeTarget(characterId)"
        >当前角色规则</el-button
      >
      <el-button :disabled="busy" @click="reload">重新读取规则</el-button>
    </div>
    <div v-if="conflict" class="regex-actions">
      <el-button
        :disabled="busy"
        @click="notice = '当前草稿继续保留；放弃后重新读取才能使用最新版本。'"
        >保留正则草稿</el-button
      >
      <el-button :disabled="busy" @click="reload">放弃正则草稿并重载</el-button>
    </div>
    <template v-if="draft">
      <el-checkbox v-model="draft.enabled" :disabled="busy">{{
        target === globalRegexTarget ? '启用我的正则扩展' : '允许执行当前角色规则'
      }}</el-checkbox>
      <p>全局规则先执行，角色规则随后执行。导入和移动不会开启目标范围的执行开关。</p>
      <p>
        角色规则随角色卡导入、复制和导出；导入或替换卡片后，请重新核对并允许执行。保存角色规则后，其他页面的角色卡草稿需重新核对。
      </p>
      <div class="regex-actions">
        <el-button :disabled="busy || draft.scripts.length >= 64" @click="add()"
          >新增正则规则</el-button
        >
        <el-button :disabled="busy || !selected || draft.scripts.length >= 64" @click="add(true)"
          >复制当前规则</el-button
        >
        <el-button :disabled="busy || !selected" @click="remove">移除当前规则</el-button>
        <el-button :disabled="busy || !selected" @click="reorder(-1)">上移规则</el-button>
        <el-button :disabled="busy || !selected" @click="reorder(1)">下移规则</el-button>
      </div>
      <div class="regex-editor">
        <nav class="regex-list" aria-label="正则规则列表">
          <el-button
            v-for="rule in draft.scripts"
            :key="rule.id"
            :type="rule.id === selectedId ? 'primary' : 'default'"
            :disabled="busy"
            @click="selectedId = rule.id"
            >{{ rule.scriptName || '未命名规则' }}</el-button
          >
          <el-empty v-if="!draft.scripts.length" description="尚无规则" :image-size="60" />
        </nav>
        <el-form v-if="selected" label-position="top" class="regex-fields" :disabled="busy">
          <el-form-item label="规则名称"
            ><el-input v-model="selected.scriptName" aria-label="规则名称" :maxlength="120"
          /></el-form-item>
          <el-form-item label="查找表达式"
            ><el-input
              v-model="selected.findRegex"
              type="textarea"
              :rows="2"
              aria-label="查找表达式"
              :maxlength="1048576"
              placeholder="/pattern/flags"
          /></el-form-item>
          <el-form-item label="替换文本"
            ><el-input
              v-model="selected.replaceString"
              type="textarea"
              :rows="3"
              aria-label="替换文本"
              :maxlength="1048576"
          /></el-form-item>
          <el-checkbox v-model="selected.disabled">停用此规则</el-checkbox>
          <el-checkbox v-model="selected.markdownOnly">用于显示阶段</el-checkbox>
          <el-checkbox v-model="selected.promptOnly">用于出站提示词</el-checkbox>
          <el-checkbox v-model="selected.runOnEdit">编辑时运行</el-checkbox>
          <p>两个阶段均未选择时用于原文处理；两个均选择时分别生效。</p>
          <el-form-item label="应用位置"
            ><el-checkbox-group v-model="selected.placement" aria-label="应用位置"
              ><el-checkbox v-for="[value, label] in rulePlacements" :key="value" :value="value">{{
                label
              }}</el-checkbox></el-checkbox-group
            ></el-form-item
          >
          <el-form-item label="查找式宏替换"
            ><el-select v-model="selected.substituteRegex" aria-label="查找式宏替换"
              ><el-option :value="0" label="不替换" /><el-option
                :value="1"
                label="按原值替换" /><el-option :value="2" label="转义宏值后替换" /></el-select
          ></el-form-item>
          <div class="regex-actions">
            <el-checkbox
              :model-value="selected.minDepth !== null"
              @change="selected.minDepth = $event ? 0 : null"
              >限制最小深度</el-checkbox
            >
            <el-input-number
              v-if="selected.minDepth !== null"
              v-model="selected.minDepth"
              :min="-1"
              :max="10000"
              :step-strictly="true"
              aria-label="最小深度"
            />
            <el-checkbox
              :model-value="selected.maxDepth !== null"
              @change="selected.maxDepth = $event ? 0 : null"
              >限制最大深度</el-checkbox
            >
            <el-input-number
              v-if="selected.maxDepth !== null"
              v-model="selected.maxDepth"
              :min="-1"
              :max="10000"
              :step-strictly="true"
              aria-label="最大深度"
            />
          </div>
          <el-form-item label="从引用的匹配中移除的字面片段">
            <div class="regex-trims">
              <div v-for="(_, index) in selected.trimStrings" :key="index" class="regex-actions">
                <el-input
                  v-model="selected.trimStrings[index]"
                  type="textarea"
                  :aria-label="'移除片段 ' + (index + 1)"
                /><el-button @click="selected.trimStrings.splice(index, 1)">移除此片段</el-button>
              </div>
              <el-button
                :disabled="selected.trimStrings.length >= 64"
                @click="selected.trimStrings.push('')"
                >新增移除片段</el-button
              >
            </div>
          </el-form-item>
        </el-form>
      </div>
      <div class="regex-actions">
        <el-button type="primary" :loading="busy" :disabled="disabled" @click="save"
          >保存正则规则</el-button
        >
        <el-button :disabled="busy || dirty || !selected || !counterpart" @click="move"
          >移动到{{ target === globalRegexTarget ? '当前角色' : '我的全局' }}</el-button
        >
        <el-button :disabled="busy" @click="fileInput?.click()">导入并替换规则</el-button>
        <el-button :disabled="busy" @click="exportFile">导出已保存规则</el-button>
        <input
          ref="fileInput"
          type="file"
          accept="application/json,.json"
          aria-label="导入正则文件"
          hidden
          @change="importFile"
        />
      </div>
      <el-divider />
      <h3>输入与输出对照</h3>
      <p>
        测试只使用已保存规则及当前聊天身份，不保存测试文本，也不修改聊天。{{
          !chat ? '选择聊天后可测试。' : dirty ? '请先保存草稿再测试。' : ''
        }}
      </p>
      <el-input
        v-model="testText"
        type="textarea"
        :rows="3"
        :maxlength="65536"
        aria-label="正则测试输入"
      />
      <div class="regex-actions">
        <el-select v-model="testContext.placement" aria-label="测试应用位置"
          ><el-option
            v-for="[value, label] in placements"
            :key="value"
            :value="value"
            :label="label"
        /></el-select>
        <el-checkbox v-model="testContext.isMarkdown">测试显示阶段</el-checkbox
        ><el-checkbox v-model="testContext.isPrompt">测试出站提示词</el-checkbox
        ><el-checkbox v-model="testContext.isEdit">测试编辑</el-checkbox>
        <el-checkbox v-model="useDepth">测试包含深度</el-checkbox
        ><el-input-number
          v-if="useDepth"
          v-model="testDepth"
          :min="0"
          :max="10000"
          :step-strictly="true"
          aria-label="测试深度"
        />
        <el-button :disabled="busy || !chat || dirty || !savedCharacter" @click="inspect"
          >运行正则对照</el-button
        >
      </div>
      <template v-if="result"
        ><h4>测试输出</h4>
        <TavernMacroTime v-if="result.macroTime" :value="result.macroTime" />
        <pre class="regex-result" aria-label="正则测试输出">{{ result.result.text }}</pre>
        <ul>
          <li v-for="(decision, index) in result.result.decisions" :key="index">
            {{ decisionName(decision.scope, decision.id) }}：{{
              decisionLabels[decision.status] ?? '未处理'
            }}（{{ decision.matches }}）
          </li>
        </ul></template
      >
    </template>
  </el-dialog>
</template>

<style scoped>
.regex-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
  margin-block: 12px;
}
.regex-actions > .el-button + .el-button {
  margin-left: 0;
}
.regex-editor {
  display: grid;
  grid-template-columns: minmax(0, 200px) minmax(0, 1fr);
  gap: 16px;
}
.regex-list {
  display: flex;
  flex-direction: column;
  align-items: stretch;
  gap: 8px;
  min-width: 0;
}
.regex-list .el-button {
  margin-left: 0;
  height: auto;
  min-height: var(--el-component-size);
  white-space: normal;
}
.regex-list .el-button :deep(span) {
  min-width: 0;
  overflow-wrap: anywhere;
}
.regex-fields,
.regex-trims {
  min-width: 0;
  width: 100%;
}
.regex-result {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  max-height: 320px;
  overflow: auto;
  padding: 12px;
  background: var(--el-fill-color-light);
  border-radius: var(--el-border-radius-base);
}
@media (max-width: 640px) {
  .regex-editor {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
