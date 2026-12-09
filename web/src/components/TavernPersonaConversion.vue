<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue'
import { ElRadio, ElRadioGroup } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { tavernPersonas, type TavernPersonaConversionPreview } from '@/services/tavernPersonas'

const props = defineProps<{ characterId: string; disabled: boolean }>()
const emit = defineEmits<{ error: [reason: unknown] }>()
const scope = new AbortController()
const busy = ref(false)
const preview = ref<TavernPersonaConversionPreview | null>(null)
const target = ref('')
const newId = ref('')
const macroChoice = ref('')
const confirmed = ref(false)
const error = ref('')
const notice = ref('')

onBeforeUnmount(() => {
  scope.abort()
  preview.value = null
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
      preview.value = null
      notice.value = ''
      emit('error', reason)
    } else {
      error.value =
        reason instanceof ApiError && reason.status === 409
          ? '角色或 Persona 配置已变化。请重新读取后核对；若上次已成功，可在聊天的 Persona 中查看。'
          : '转换未完成，请检查输入或稍后重试。原角色保持。'
    }
  } finally {
    busy.value = false
  }
}
function prepare() {
  if (props.disabled) return
  return run(async (signal) => {
    const value = await tavernPersonas.conversion(props.characterId, signal)
    if (signal.aborted) return
    preview.value = value
    newId.value = createIdempotencyKey()
    target.value = ''
    macroChoice.value = ''
    confirmed.value = false
    notice.value = ''
  })
}
function convert() {
  const value = preview.value
  if (!value || props.disabled || !confirmed.value || (value.hasMacros && !macroChoice.value))
    return
  if (target.value && !value.existing.some((item) => item.id === target.value)) return
  const id = target.value || newId.value
  return run(async (signal) => {
    await tavernPersonas.convert(
      value,
      id,
      !!target.value,
      value.hasMacros ? macroChoice.value === 'swap' : null,
      signal,
    )
    if (signal.aborted) return
    preview.value = null
    notice.value = 'Persona 已保存，可在聊天的“我的 Persona”中选择。'
  })
}
</script>

<template>
  <el-button :disabled="disabled || busy" @click="prepare">转换为 Persona</el-button>
  <p v-if="notice" role="status">{{ notice }}</p>
  <el-dialog
    :model-value="!!preview"
    title="角色转换为 Persona"
    width="min(44rem, 94vw)"
    :close-on-click-modal="false"
    :close-on-press-escape="!busy"
    :show-close="!busy"
    @close="preview = null"
  >
    <template v-if="preview">
      <p>
        使用已保存的角色版本 {{ preview.source.version }}：{{
          preview.source.name
        }}。编辑器中未保存的修改会保留。
      </p>
      <p>
        复制名称、描述{{
          preview.source.hasAvatar ? '和头像' : ''
        }}，其他角色字段不复制。原角色保持。
      </p>
      <pre class="persona-conversion-description">{{
        preview.source.description || '（没有描述）'
      }}</pre>
      <el-select
        v-if="preview.existing.length"
        v-model="target"
        aria-label="转换 Persona 的目标"
        :disabled="busy || disabled"
      >
        <el-option value="" label="创建新的 Persona" />
        <el-option
          v-for="(item, index) in preview.existing"
          :key="item.id"
          :value="item.id"
          :label="`替换已有 ${item.name}（${index + 1}）`"
        />
      </el-select>
      <p v-if="target">将替换所选 Persona 的名称、描述、注入设置和头像；它的现有连接仍保留。</p>
      <section v-if="preview.hasMacros" aria-label="转换描述中的身份宏">
        <p>
          <code v-text="'{{char}}'"></code> 与 <code v-text="'{{user}}'"></code> 在 Persona
          中含义相反，请明确选择。
        </p>
        <el-radio-group v-model="macroChoice" aria-label="身份宏处理" :disabled="busy || disabled">
          <el-radio value="swap">交换角色与用户宏</el-radio>
          <el-radio value="keep">保留原宏</el-radio>
        </el-radio-group>
      </section>
      <el-checkbox v-model="confirmed" :disabled="busy || disabled"
        >我已核对转换内容{{ target ? '，替换所选 Persona' : '' }}</el-checkbox
      >
      <el-alert v-if="error" type="error" :title="error" :closable="false" />
    </template>
    <template #footer>
      <el-button :disabled="busy || disabled" @click="prepare">重新读取转换内容</el-button>
      <el-button :disabled="busy" @click="preview = null">取消转换</el-button>
      <el-button
        type="primary"
        :disabled="busy || disabled || !confirmed || (preview?.hasMacros && !macroChoice)"
        @click="convert"
        >确认转换为 Persona</el-button
      >
    </template>
  </el-dialog>
  <p v-if="error && !preview" role="alert">{{ error }}</p>
</template>

<style scoped>
.persona-conversion-description {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  max-height: 18rem;
  overflow: auto;
}
</style>
