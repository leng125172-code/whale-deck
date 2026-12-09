<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElCollapse, ElCollapseItem } from 'element-plus'
import { authSession } from '@/services/authSession'
import { tavernCharacters, type TavernCharacterSummary } from '@/services/tavernCharacters'
import {
  tavernWorldBooks,
  type TavernWorldFilterSelection,
  type TavernWorldTagReference,
  type TavernWorldCharacterReference,
} from '@/services/tavernWorldBooks'
import { ApiError } from '@/services/apiClient'

defineProps<{ index: number; disabled: boolean }>()
const emit = defineEmits<{ error: [reason: unknown] }>()
const source = defineModel<Record<string, unknown> | null | undefined>('source')
const selection = defineModel<TavernWorldFilterSelection | undefined>('selection')
const modes = [
  ['normal', '普通回复'],
  ['continue', '续写'],
  ['impersonate', '代写用户'],
  ['swipe', '候选回复'],
  ['regenerate', '重新生成'],
  ['quiet', '静默生成'],
] as const
const characters = ref<TavernCharacterSummary[]>([]),
  resolvedCharacters = ref<TavernWorldCharacterReference[]>([]),
  tags = ref<string[]>([]),
  references = ref<TavernWorldTagReference[]>([])
const expanded = ref<string[]>([]),
  loading = ref(false),
  error = ref('')
let controller = new AbortController(),
  searchController = new AbortController(),
  generation = 0
const local = computed<TavernWorldFilterSelection | null>(() => {
  const value = source.value?.whaledeckCharacterFilter
  if (!value || typeof value !== 'object' || Array.isArray(value)) return null
  const raw = value as Record<string, unknown>
  const ids = (input: unknown): input is string[] =>
    Array.isArray(input) &&
    input.length <= 64 &&
    new Set(input.map((id) => (typeof id === 'string' ? id.toLowerCase() : id))).size ===
      input.length &&
    input.every(
      (id) =>
        typeof id === 'string' &&
        id !== '00000000-0000-0000-0000-000000000000' &&
        /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id),
    )
  if (
    raw.version !== 1 ||
    typeof raw.isExclude !== 'boolean' ||
    typeof raw.mappedUpstream !== 'boolean' ||
    !ids(raw.characterIds) ||
    !ids(raw.tagIds)
  )
    return null
  return {
    isExclude: raw.isExclude,
    characterIds: raw.characterIds.map((id) => id.toLowerCase()),
    tagIds: raw.tagIds.map((id) => id.toLowerCase()),
    tagNames: [],
    mapImported: raw.mappedUpstream,
  }
})
const invalidLocal = computed(
  () =>
    !!source.value &&
    Object.prototype.hasOwnProperty.call(source.value, 'whaledeckCharacterFilter') &&
    !local.value &&
    !selection.value,
)
const current = computed(
  () =>
    selection.value ??
    local.value ?? {
      isExclude: false,
      characterIds: [],
      tagIds: [],
      tagNames: [],
      mapImported: false,
    },
)
const imported = computed(() =>
  ['characterFilter', 'character_filter'].some((key) => {
    const raw = source.value?.[key]
    if (raw == null) return false
    if (typeof raw !== 'object' || Array.isArray(raw)) return true
    return ['names', 'tags'].some((name) => {
      const value = (raw as Record<string, unknown>)[name]
      return value != null && (!Array.isArray(value) || value.length > 0)
    })
  }),
)
const triggers = computed(() => source.value?.triggers)
const validTriggers = computed(
  () =>
    triggers.value == null ||
    (Array.isArray(triggers.value) &&
      triggers.value.length <= 128 &&
      triggers.value.every((value) => typeof value === 'string' && value.length <= 120)),
)
const unknownModes = computed(() =>
  validTriggers.value && Array.isArray(triggers.value)
    ? (triggers.value.filter(
        (value: string) => !modes.some(([mode]) => mode === value),
      ) as string[])
    : [],
)
const selectedTags = computed(() => [
  ...current.value.tagIds.map((id) => 'id:' + id),
  ...current.value.tagNames.map((name) => 'name:' + name),
])
const tagChoices = computed(() => [
  ...current.value.tagIds.map((id) => ({
    value: 'id:' + id,
    label: references.value.find((row) => row.id === id)?.active
      ? references.value.find((row) => row.id === id)!.name!
      : `已删除或未映射标签 ${id}`,
  })),
  ...[...new Set([...current.value.tagNames, ...tags.value])].map((name) => ({
    value: 'name:' + name,
    label: name,
  })),
])
const characterChoices = computed(() => [
  ...characters.value,
  ...current.value.characterIds
    .filter((id) => !characters.value.some((row) => row.id === id))
    .map((id) => ({
      id,
      name:
        resolvedCharacters.value.find((row) => row.id === id)?.name ?? `不可用或未映射角色 ${id}`,
    })),
])
function change(patch: Partial<TavernWorldFilterSelection>) {
  selection.value = {
    ...current.value,
    characterIds: [...current.value.characterIds],
    tagIds: [...current.value.tagIds],
    tagNames: [...current.value.tagNames],
    ...patch,
  }
}
function changeTags(values: string[]) {
  change({
    tagIds: values.filter((value) => value.startsWith('id:')).map((value) => value.slice(3)),
    tagNames: values.filter((value) => value.startsWith('name:')).map((value) => value.slice(5)),
  })
}
function setTriggers(values: string[]) {
  source.value = { ...source.value, triggers: values }
}
async function report(reason: unknown, signal: AbortSignal) {
  if (signal.aborted) return
  if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
    clear()
    emit('error', reason)
  } else error.value = '过滤引用未读取完成，已保存字段和草稿保留，请重新读取。'
}
async function search(query: string) {
  searchController.abort()
  searchController = new AbortController()
  const signal = searchController.signal,
    request = ++generation
  loading.value = true
  error.value = ''
  try {
    const [roles, names] = await Promise.all([
      tavernCharacters.list(
        query,
        0,
        { favoritesOnly: false, sort: 'name', includeTags: [], excludeTags: [] },
        signal,
      ),
      tavernCharacters.tags(query, signal),
    ])
    if (!signal.aborted) {
      characters.value = roles.items
      tags.value = names
    }
  } catch (reason) {
    await report(reason, signal)
  } finally {
    if (request === generation) loading.value = false
  }
}
async function load() {
  const signal = controller.signal
  error.value = ''
  try {
    const [value, roles] = await Promise.all([
      current.value.tagIds.length ? tavernWorldBooks.resolveTags(current.value.tagIds, signal) : [],
      current.value.characterIds.length
        ? tavernWorldBooks.resolveCharacters(current.value.characterIds, signal)
        : [],
    ])
    if (!signal.aborted) {
      references.value = value
      resolvedCharacters.value = roles
    }
    if (!signal.aborted) await search('')
  } catch (reason) {
    await report(reason, signal)
  }
}
function clear() {
  controller.abort()
  searchController.abort()
  generation++
  characters.value = []
  resolvedCharacters.value = []
  tags.value = []
  references.value = []
  expanded.value = []
  loading.value = false
  error.value = ''
}
watch(expanded, (value) => {
  if (value.length && !controller.signal.aborted) void load()
})
watch([() => authSession.user.value?.subject, () => authSession.user.value?.canUseTavern], () => {
  clear()
  controller = new AbortController()
  searchController = new AbortController()
})
onBeforeUnmount(clear)
</script>
<template>
  <el-collapse v-model="expanded">
    <el-collapse-item :title="`角色、标签与生成场景过滤 ${index}`" name="filters">
      <p>
        包含模式下，已选角色与标签条件须同时满足；排除模式下，任一条件命中即排除。空列表不限制。
      </p>
      <p v-if="error" role="alert">{{ error }}</p>
      <p v-if="imported" role="status">
        导入的角色名是头像文件标识，标签是原系统本地
        ID。请明确映射到自己的角色与标签；原始字段继续保留。
      </p>
      <p v-if="invalidLocal" role="alert">导入的本地过滤字段无效，原字段仍保留。</p>
      <el-button v-if="invalidLocal" :disabled="disabled" @click="change({})"
        >重建本地过滤 {{ index }}</el-button
      >
      <template v-else>
        <el-checkbox
          :model-value="current.isExclude"
          :disabled="disabled"
          @update:model-value="(value: unknown) => change({ isExclude: !!value })"
          >排除所选角色和标签 {{ index }}</el-checkbox
        >
        <el-form-item label="适用角色">
          <el-select
            :model-value="current.characterIds"
            :aria-label="`过滤角色 ${index}`"
            multiple
            filterable
            remote
            :remote-method="search"
            :multiple-limit="64"
            :loading="loading"
            :disabled="disabled"
            @update:model-value="(value: string[]) => change({ characterIds: value })"
          >
            <el-option
              v-for="role in characterChoices"
              :key="role.id"
              :value="role.id"
              :label="role.name"
            />
          </el-select>
        </el-form-item>
        <el-form-item label="适用角色标签">
          <el-select
            :model-value="selectedTags"
            :aria-label="`过滤标签 ${index}`"
            multiple
            filterable
            remote
            :remote-method="search"
            :multiple-limit="64"
            :loading="loading"
            :disabled="disabled"
            @update:model-value="changeTags"
          >
            <el-option
              v-for="tag in tagChoices"
              :key="tag.value"
              :value="tag.value"
              :label="tag.label"
            />
          </el-select>
        </el-form-item>
        <el-checkbox
          v-if="imported"
          :model-value="current.mapImported"
          :disabled="disabled"
          @update:model-value="(value: unknown) => change({ mapImported: !!value })"
          >我已核对，使用以上本地条件映射导入过滤 {{ index }}</el-checkbox
        >
      </template>
      <p v-if="!validTriggers" role="alert">导入的生成场景字段无效，原值仍保留。</p>
      <el-button v-if="!validTriggers" :disabled="disabled" @click="setTriggers([])"
        >重置生成场景过滤 {{ index }}</el-button
      >
      <el-form-item v-else label="适用生成场景（空为全部）">
        <el-select
          :model-value="triggers ?? []"
          :aria-label="`生成场景过滤 ${index}`"
          multiple
          :disabled="disabled"
          @update:model-value="setTriggers"
        >
          <el-option v-for="[value, label] in modes" :key="value" :value="value" :label="label" />
          <el-option
            v-for="value in unknownModes"
            :key="value"
            :value="value"
            :label="`导入值：${value}`"
          />
        </el-select>
      </el-form-item>
      <el-button :disabled="disabled || loading" @click="load"
        >重新读取过滤候选 {{ index }}</el-button
      >
    </el-collapse-item>
  </el-collapse>
</template>
