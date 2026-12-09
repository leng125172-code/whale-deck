<script setup lang="ts">
import { computed } from 'vue'
import { ElCollapse, ElCollapseItem } from 'element-plus'
const props = defineProps<{ index: number; disabled: boolean }>()
const source = defineModel<Record<string, unknown> | null | undefined>('source')
const extras = [
  ['matchPersonaDescription', 'Persona 描述'],
  ['matchCharacterDescription', '角色描述'],
  ['matchCharacterPersonality', '角色性格'],
  ['matchCharacterDepthPrompt', '角色深度提示'],
  ['matchScenario', '场景'],
  ['matchCreatorNotes', '创作者备注'],
] as const
function set(key: string, value: unknown) {
  source.value = { ...source.value, [key]: value }
}
function mode(key: string) {
  const value = source.value?.[key]
  return value == null ? 'inherit' : value === true ? 'true' : value === false ? 'false' : 'invalid'
}
const ownDepth = computed(() => source.value?.scanDepth != null)
const validDepth = computed(
  () =>
    typeof source.value?.scanDepth === 'number' &&
    Number.isInteger(source.value.scanDepth) &&
    source.value.scanDepth >= 0 &&
    source.value.scanDepth <= 1000,
)
const invalid = computed(
  () =>
    ['caseSensitive', 'matchWholeWords', ...extras.map((item) => item[0])].some(
      (key) => mode(key) === 'invalid',
    ) ||
    (ownDepth.value && !validDepth.value),
)
</script>
<template>
  <el-collapse>
    <el-collapse-item :title="`条目扫描选项 ${props.index}`" name="scan">
      <p v-if="invalid" role="alert">导入的扫描选项含无效值，原字段仍保留；请明确修改后保存。</p>
      <el-form-item
        v-for="[key, label] in [
          ['caseSensitive', '大小写规则'],
          ['matchWholeWords', '完整词规则'],
        ]"
        :key="key"
        :label="label"
      >
        <el-select
          :model-value="mode(key!)"
          :aria-label="`${label} ${index}`"
          :disabled="disabled"
          @update:model-value="
            (value: unknown) => set(key!, value === 'inherit' ? null : value === 'true')
          "
        >
          <el-option label="继承全局" value="inherit" /><el-option
            label="开启"
            value="true"
          /><el-option label="关闭" value="false" />
          <el-option
            v-if="mode(key!) === 'invalid'"
            label="无效值（请重新选择）"
            value="invalid"
            disabled
          />
        </el-select>
      </el-form-item>
      <el-checkbox
        :model-value="ownDepth"
        :disabled="disabled"
        @update:model-value="(value: unknown) => set('scanDepth', value ? 2 : null)"
        >自定义消息扫描深度 {{ index }}</el-checkbox
      >
      <el-input-number
        v-if="ownDepth"
        :model-value="validDepth ? Number(source?.scanDepth) : undefined"
        :aria-label="`消息扫描深度 ${index}`"
        :disabled="disabled"
        :min="0"
        :max="1000"
        :precision="0"
        :value-on-clear="2"
        @update:model-value="(value: unknown) => set('scanDepth', value)"
      />
      <p>附加匹配来源：</p>
      <el-checkbox
        v-for="[key, label] in extras"
        :key="key"
        :model-value="source?.[key] === true"
        :disabled="disabled"
        @update:model-value="(value: unknown) => set(key, value)"
        >{{ label }} {{ index }}</el-checkbox
      >
    </el-collapse-item>
  </el-collapse>
</template>
