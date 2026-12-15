<script setup lang="ts">
import { onUnmounted, ref, watch } from 'vue'
import { ApiError, apiRequest } from '@/services/apiClient'
import type { CatalogApplication } from '@/services/contracts'

type Source = 'local' | 'hub'
type Tags = {
  status: 'ok' | 'limited' | 'unsupported' | 'not-found' | 'unavailable'
  tags: string[]
  hasMore: boolean
}

const props = defineProps<{ item: CatalogApplication; disabled: boolean }>()
const image = defineModel<string>({ required: true })
const source = ref<Source>()
const filter = ref('')
const query = ref('')
const page = ref(1)
const result = ref<Tags>()
const loading = ref(false)
const error = ref('')
let request: AbortController | undefined

function reset() {
  request?.abort()
  request = undefined
  loading.value = false
  result.value = undefined
  source.value = undefined
  error.value = filter.value = query.value = ''
  page.value = 1
}
watch(() => [props.item.id, props.item.image], reset)
onUnmounted(reset)

async function list(origin: Source, number = 1, term = filter.value.trim()) {
  if (props.disabled) return
  request?.abort()
  const controller = new AbortController()
  request = controller
  source.value = origin
  page.value = number
  query.value = term
  result.value = undefined
  error.value = ''
  if (term && !/^[a-zA-Z0-9_.-]{1,128}$/.test(term)) {
    error.value = '标签只能包含字母、数字、点、下划线和短横线。'
    loading.value = false
    return
  }
  const params = new URLSearchParams({
    id: props.item.id,
    repository: props.item.image,
    source: origin,
    page: String(number),
  })
  if (term) params.set('filter', term)
  loading.value = true
  try {
    const response = await apiRequest<Tags>('applications/catalog-tags?' + params.toString(), {
      signal: controller.signal,
    })
    if (request !== controller) return
    if (response.status === 'ok') result.value = response
    else if (response.status === 'limited') error.value = 'Docker Hub 查询次数已达上限，稍后再试。'
    else if (response.status === 'not-found') error.value = 'Docker Hub 找不到此仓库或这一页。'
    else if (response.status === 'unsupported') error.value = '这个仓库无法在 Docker Hub 查询。'
    else error.value = unavailable(origin)
  } catch (err) {
    if (request !== controller) return
    error.value =
      err instanceof ApiError && err.status === 404
        ? '目录已更新，请关闭安装窗口，刷新后再选择应用。'
        : unavailable(origin)
  } finally {
    if (request === controller) loading.value = false
  }
}

function unavailable(origin: Source) {
  return origin === 'local'
    ? '无法读取本机镜像。请检查 Docker 和 Agent。'
    : '暂时连不上 Docker Hub，可以查看本机标签或手动填写镜像。'
}
function pick(tag: string) {
  if (props.disabled) return
  image.value = props.item.image + ':' + tag
}
</script>

<template>
  <section class="tag-picker" aria-label="选择镜像标签">
    <div class="controls">
      <el-button :disabled="disabled" @click="list('local')">本机标签</el-button>
      <el-button :disabled="disabled" @click="list('hub')">查询 Docker Hub</el-button>
    </div>
    <template v-if="source">
      <p>{{ item.image }} · {{ source === 'local' ? '本机镜像' : 'Docker Hub · Linux amd64' }}</p>
      <div class="controls">
        <el-input
          v-model="filter"
          placeholder="输入标签或版本号"
          aria-label="筛选镜像标签"
          maxlength="128"
          clearable
          :disabled="disabled"
          @keydown.enter.prevent="list(source)"
        />
        <el-button :disabled="disabled" @click="list(source)">查找标签</el-button>
      </div>
      <p v-if="loading" role="status">正在读取标签…</p>
      <p v-else-if="error" role="status">{{ error }}</p>
      <template v-else-if="result">
        <div v-if="result.tags.length" class="tags">
          <el-button
            v-for="tag in result.tags"
            :key="tag"
            size="small"
            :aria-pressed="image === item.image + ':' + tag"
            :type="image === item.image + ':' + tag ? 'primary' : 'default'"
            :disabled="disabled"
            @click="pick(tag)"
            >{{ tag }}</el-button
          >
        </div>
        <p v-else role="status">
          {{
            source === 'local' ? '本机没有找到匹配的标签。' : '本页没有匹配的 Linux amd64 标签。'
          }}
        </p>
        <div v-if="page > 1 || result.hasMore" class="controls">
          <el-button :disabled="disabled || page === 1" @click="list(source, page - 1, query)"
            >上一页</el-button
          >
          <span>第 {{ page }} 页</span>
          <el-button :disabled="disabled || !result.hasMore" @click="list(source, page + 1, query)"
            >下一页</el-button
          >
        </div>
      </template>
    </template>
  </section>
</template>

<style scoped>
.tag-picker {
  margin: -6px 0 18px;
  font-size: 13px;
  color: var(--el-text-color-regular);
}
.tag-picker p {
  overflow-wrap: anywhere;
  margin: 8px 0;
}
.controls,
.tags {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
}
.controls .el-input {
  flex: 1 1 120px;
  min-width: 0;
}
.tag-picker .el-button {
  margin-left: 0;
}
.tags {
  margin: 10px 0;
  max-height: 180px;
  overflow-y: auto;
  padding: 3px;
}
.tags .el-button {
  max-width: 100%;
  height: auto;
  white-space: normal;
  overflow-wrap: anywhere;
}
.tags .el-button :deep(span) {
  min-width: 0;
  display: block;
  line-height: 1.4;
}
</style>
