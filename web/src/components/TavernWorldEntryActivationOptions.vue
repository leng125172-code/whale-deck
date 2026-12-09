<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { ElCollapse, ElCollapseItem } from 'element-plus'

const props = defineProps<{ index: number; position: number; disabled: boolean }>()
const source = defineModel<Record<string, unknown> | null | undefined>('source')
const flags = [
  ['useProbability', '按概率触发'],
  ['ignoreBudget', '忽略世界书预算限制'],
  ['preventRecursion', '阻止内容触发递归'],
  ['excludeRecursion', '不参与递归扫描'],
  ['groupOverride', '组内优先项'],
] as const
const numbers = [
  { key: 'probability', label: '触发概率（%）', maximum: 100, fallback: 100, integer: false },
  { key: 'groupWeight', label: '包含组权重', maximum: 10000, fallback: 100, integer: false },
  { key: 'delayUntilRecursion', label: '递归延迟层级', maximum: 1000, fallback: 0, integer: true },
  { key: 'sticky', label: '持续消息数', maximum: 1000000, fallback: 0, integer: true },
  { key: 'cooldown', label: '冷却消息数', maximum: 1000000, fallback: 0, integer: true },
  { key: 'delay', label: '延迟消息数', maximum: 1000000, fallback: 0, integer: true },
] as const
const texts = reactive<Record<string, string>>({})
const expanded = ref(false)
function expansion(value: unknown) {
  expanded.value = Array.isArray(value) && value.includes('activation')
}
function set(key: string, value: unknown) {
  source.value = { ...source.value, [key]: value }
}
function flag(key: (typeof flags)[number][0], value: unknown) {
  const changes: Record<string, unknown> = { [key]: value === true }
  if (key === 'useProbability' && value === true && source.value?.probability == null)
    changes.probability = 100
  source.value = { ...source.value, ...changes }
}
function flagInvalid(key: string) {
  return source.value?.[key] != null && typeof source.value[key] !== 'boolean'
}
function numeric(field: (typeof numbers)[number]): unknown {
  const value = source.value?.[field.key]
  if (field.key === 'probability' && source.value?.useProbability === true && value == null)
    return undefined
  if (value == null) return field.fallback
  if (field.key === 'delayUntilRecursion' && typeof value === 'boolean') return value ? 1 : 0
  if (['sticky', 'cooldown', 'delay'].includes(field.key) && value === false) return 0
  return value
}
function numericInvalid(field: (typeof numbers)[number]) {
  const value = numeric(field)
  return (
    typeof value !== 'number' ||
    !Number.isFinite(value) ||
    value < 0 ||
    value > field.maximum ||
    (field.integer && !Number.isInteger(value))
  )
}
for (const field of numbers) {
  watch(
    [
      () => source.value?.[field.key],
      () => (field.key === 'probability' ? source.value?.useProbability : null),
    ],
    () => {
      const value = numeric(field)
      texts[field.key] = value == null ? '' : String(value)
    },
    { immediate: true },
  )
}
function commitNumber(key: string) {
  const value = texts[key] ?? ''
  set(key, value === '' || !Number.isFinite(Number(value)) ? value : Number(value))
}
const scoring = computed(() =>
  source.value?.useGroupScoring == null
    ? 'inherit'
    : source.value.useGroupScoring === true
      ? 'on'
      : source.value.useGroupScoring === false
        ? 'off'
        : 'invalid',
)
function score(value: unknown) {
  if (value === 'inherit' || value === 'on' || value === 'off')
    set('useGroupScoring', value === 'inherit' ? null : value === 'on')
}
function textInvalid(key: string) {
  const value = source.value?.[key]
  return value != null && (typeof value !== 'string' || value.length > 4096)
}
const invalid = computed(
  () =>
    flags.some(([key]) => flagInvalid(key)) ||
    scoring.value === 'invalid' ||
    textInvalid('group') ||
    (props.position === 7 && textInvalid('outletName')) ||
    numbers.some(
      (field) =>
        (field.key !== 'probability' || source.value?.useProbability === true) &&
        numericInvalid(field),
    ),
)
</script>

<template>
  <p v-if="invalid" role="alert">激活选项含无效值，原字段仍保留；请明确修改后保存。</p>
  <el-form-item v-if="position === 7" label="命名插槽名称">
    <el-input
      :model-value="typeof source?.outletName === 'string' ? source.outletName : ''"
      :aria-label="`命名插槽名称 ${index}`"
      :disabled="disabled"
      maxlength="4096"
      @update:model-value="set('outletName', $event)"
    />
    <el-button v-if="textInvalid('outletName')" :disabled="disabled" @click="set('outletName', '')"
      >重置插槽名称 {{ index }}</el-button
    >
    <p>
      名称区分大小写，使用 <code v-pre>{{ outlet::名称 }}</code> 引用；留空的条目不会加入插槽。
    </p>
  </el-form-item>
  <el-collapse @change="expansion">
    <el-collapse-item :title="`条目激活与预算 ${index}`" name="activation">
      <p>参数用于激活规则；初始关键词检查不执行概率、包含组、预算和时效选择。</p>
      <el-checkbox
        v-for="[key, label] in flags"
        :key="key"
        :model-value="source?.[key] === true"
        :indeterminate="flagInvalid(key)"
        :disabled="disabled || !expanded"
        @update:model-value="flag(key, $event)"
        >{{ label }} {{ index }}</el-checkbox
      >
      <el-form-item label="包含组（逗号分隔）">
        <el-input
          :model-value="typeof source?.group === 'string' ? source.group : ''"
          :aria-label="`包含组 ${index}`"
          :disabled="disabled || !expanded"
          type="textarea"
          :rows="2"
          maxlength="4096"
          @update:model-value="set('group', $event)"
        />
        <el-button
          v-if="textInvalid('group')"
          :disabled="disabled || !expanded"
          @click="set('group', '')"
          >重置包含组 {{ index }}</el-button
        >
      </el-form-item>
      <el-form-item label="包含组评分">
        <el-select
          :model-value="scoring"
          :aria-label="`包含组评分 ${index}`"
          :disabled="disabled || !expanded"
          @update:model-value="score"
        >
          <el-option label="继承全局" value="inherit" /><el-option
            label="开启"
            value="on"
          /><el-option label="关闭" value="off" />
          <el-option
            v-if="scoring === 'invalid'"
            label="无效值（请重新选择）"
            value="invalid"
            disabled
          />
        </el-select>
      </el-form-item>
      <p>组评分先筛选；组内优先项按插入顺序选择，否则按权重抽取。</p>
      <template v-for="field in numbers" :key="field.key">
        <el-form-item
          v-if="field.key !== 'probability' || source?.useProbability === true"
          :label="field.label"
        >
          <el-input
            v-model="texts[field.key]"
            type="number"
            :step="field.integer ? '1' : 'any'"
            :min="0"
            :max="field.maximum"
            required
            :aria-label="`${field.label} ${index}`"
            :disabled="disabled || !expanded"
            @change="commitNumber(field.key)"
          />
          <el-button
            v-if="numericInvalid(field)"
            :disabled="disabled || !expanded"
            @click="set(field.key, field.fallback)"
            >重置{{ field.label }} {{ index }}</el-button
          >
        </el-form-item>
      </template>
      <p>递归延迟 0 表示不延后，旧布尔值开启表示层级 1。忽略世界书预算仍受执行和总大小限制。</p>
      <p>持续、冷却、延迟的消息数目前仅保存配置，完整时效状态仍在开发；0 表示关闭。</p>
    </el-collapse-item>
  </el-collapse>
</template>
