<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue'
import { ElCheckboxGroup } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { promptModes, tavernPrompts, type TavernPromptSettings } from '@/services/tavernPrompts'

defineProps<{ disabled: boolean }>()
const emit = defineEmits<{ saved: []; error: [reason: unknown] }>()
const open = ref(false)
const busy = ref(false)
const settings = ref<TavernPromptSettings | null>(null)
const error = ref('')
const valid = computed(
  () =>
    !!settings.value &&
    settings.value.draft.modules.every(
      (module) =>
        module.name.trim().length > 0 &&
        module.triggers.length > 0 &&
        Number.isInteger(module.depth),
    ),
)
const scope = new AbortController()

onBeforeUnmount(() => {
  scope.abort()
  settings.value = null
})

async function run(action: (signal: AbortSignal) => Promise<void>) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  const signal = scope.signal
  try {
    await action(signal)
  } catch (reason) {
    if (signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      scope.abort()
      settings.value = null
      open.value = false
      emit('error', reason)
      return
    }
    error.value =
      reason instanceof ApiError && reason.status === 409
        ? '提示词已被另一个会话修改。当前草稿已保留，请核对后决定是否重新加载。'
        : reason instanceof ApiError && reason.status === 429
          ? reason.message
          : '提示词操作未完成。当前草稿已保留，请检查输入或稍后重试。'
  } finally {
    busy.value = false
  }
}

function show() {
  open.value = true
  if (!settings.value) return reload()
}
function reload() {
  return run(async (signal) => {
    const result = await tavernPrompts.read(signal)
    if (!signal.aborted) settings.value = result
  })
}
function save() {
  if (!settings.value) return
  const snapshot = JSON.parse(JSON.stringify(settings.value)) as TavernPromptSettings
  return run(async (signal) => {
    const result = await tavernPrompts.save(snapshot, signal)
    if (signal.aborted) return
    settings.value = result
    emit('saved')
    open.value = false
  })
}
function add() {
  settings.value?.draft.modules.push({
    id: createIdempotencyKey(),
    name: '新模块',
    content: '',
    role: 'system',
    depth: 0,
    enabled: true,
    triggers: ['normal'],
  })
}
function move(index: number, direction: number) {
  const modules = settings.value?.draft.modules
  const target = index + direction
  if (!modules || target < 0 || target >= modules.length) return
  const [item] = modules.splice(index, 1)
  if (item) modules.splice(target, 0, item)
}
</script>

<template>
  <el-button :disabled="disabled || busy" @click="show">提示词设置</el-button>
  <el-dialog
    v-model="open"
    title="我的提示词设置"
    width="min(48rem, 94vw)"
    :close-on-click-modal="false"
  >
    <p>应用于当前账号的聊天。保存后，可在聊天的上下文检查中核对组合结果。</p>
    <el-alert v-if="error" :title="error" type="error" :closable="false" />
    <el-form v-if="settings" :disabled="busy" label-position="top" @submit.prevent="save">
      <el-form-item label="角色卡提示词">
        <el-checkbox v-model="settings.draft.preferCharacterMain"
          >优先使用角色卡主提示词</el-checkbox
        >
        <el-checkbox v-model="settings.draft.preferCharacterPostHistory"
          >优先使用角色卡历史后指令</el-checkbox
        >
      </el-form-item>
      <p>
        启用后采用角色卡中非空的对应覆盖，留空时使用下方默认值。覆盖中的
        <code v-pre>{{ original }}</code> 会嵌入对应默认值。
      </p>
      <el-form-item label="主提示词">
        <el-input
          v-model="settings.draft.main"
          aria-label="主提示词"
          type="textarea"
          :rows="3"
          maxlength="16000"
        />
      </el-form-item>
      <el-form-item label="辅助提示词">
        <el-input
          v-model="settings.draft.auxiliary"
          aria-label="辅助提示词"
          type="textarea"
          :rows="3"
          maxlength="16000"
        />
      </el-form-item>
      <el-form-item label="历史后指令">
        <el-input
          v-model="settings.draft.postHistory"
          aria-label="历史后指令"
          type="textarea"
          :rows="3"
          maxlength="16000"
        />
      </el-form-item>
      <p>主提示词位于角色设定前，辅助提示词位于设定后，历史后指令位于所有历史和模块后。</p>
      <p>
        模块深度 0 表示历史末尾，1
        表示最后一条已纳入消息之前；超出历史长度时置于历史开头。同一位置按列表顺序插入。
      </p>
      <section
        v-for="(module, index) in settings.draft.modules"
        :key="module.id"
        class="prompt-module"
        :aria-label="`提示词模块 ${index + 1}`"
      >
        <div class="prompt-module__actions">
          <el-switch
            v-model="module.enabled"
            :aria-label="`启用模块 ${index + 1}`"
            inline-prompt
            active-text="启用"
            inactive-text="停用"
          />
          <el-button
            :disabled="index === 0"
            :aria-label="`上移模块 ${index + 1}`"
            @click="move(index, -1)"
            >上移</el-button
          >
          <el-button
            :disabled="index === settings.draft.modules.length - 1"
            :aria-label="`下移模块 ${index + 1}`"
            @click="move(index, 1)"
            >下移</el-button
          >
          <el-button
            :aria-label="`删除模块 ${index + 1}`"
            @click="settings.draft.modules.splice(index, 1)"
            >删除</el-button
          >
        </div>
        <el-form-item label="模块名称">
          <el-input v-model="module.name" :aria-label="`模块名称 ${index + 1}`" maxlength="120" />
        </el-form-item>
        <el-form-item label="模块正文">
          <el-input
            v-model="module.content"
            :aria-label="`模块正文 ${index + 1}`"
            type="textarea"
            :rows="3"
            maxlength="16000"
          />
        </el-form-item>
        <el-form-item label="消息角色">
          <el-select v-model="module.role" :aria-label="`模块消息角色 ${index + 1}`">
            <el-option label="系统" value="system" /><el-option
              label="用户"
              value="user"
            /><el-option label="助手" value="assistant" />
          </el-select>
        </el-form-item>
        <el-form-item label="插入深度">
          <el-input-number
            :key="`${module.id}-${index}-${busy}`"
            v-model="module.depth"
            :aria-label="`模块插入深度 ${index + 1}`"
            :min="0"
            :max="10000"
            :precision="0"
          />
        </el-form-item>
        <el-form-item label="触发场景">
          <el-checkbox-group
            v-model="module.triggers"
            role="group"
            :aria-label="`模块触发场景 ${index + 1}`"
          >
            <el-checkbox v-for="[value, label] in promptModes" :key="value" :value="value">{{
              label
            }}</el-checkbox>
          </el-checkbox-group>
        </el-form-item>
      </section>
      <el-button :disabled="settings.draft.modules.length >= 64" @click="add"
        >添加提示词模块</el-button
      >
      <p>已保存版本 {{ settings.version }}。最多 64 个模块，全部设置合计有大小限制。</p>
    </el-form>
    <template #footer>
      <el-button :disabled="busy" @click="reload">放弃修改并重新加载</el-button>
      <el-button :disabled="busy" @click="open = false">暂时关闭并保留草稿</el-button>
      <el-button type="primary" :disabled="busy || !valid" @click="save">保存提示词</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.prompt-module {
  margin-block: 1rem;
  padding: 1rem;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
.prompt-module__actions {
  display: flex;
  gap: 0.5rem;
  flex-wrap: wrap;
  align-items: center;
  margin-block-end: 1rem;
}
</style>
