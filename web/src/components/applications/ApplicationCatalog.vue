<script setup lang="ts">
import { ElPagination } from 'element-plus'
import { computed, ref, watch } from 'vue'
import { Box, Document, Monitor } from '@element-plus/icons-vue'
import type { CatalogApplication, CatalogResult } from '@/services/contracts'

const props = defineProps<{ snapshot: CatalogResult | null; loading: boolean }>()
const emit = defineEmits<{ install: [item: CatalogApplication] }>()
const search = defineModel<string>('search', { required: true })
const category = ref('')
const source = ref('')
const version = ref('')
const page = ref(1)
const pageSize = 12
const sourceNames: Record<string, string> = {
  bundled: '随包应用',
  'site-example': '网站示例',
  xuanyuan: '轩辕',
  builtin: '内置推荐',
}
const entries = computed(() => props.snapshot?.applications ?? [])
const categories = computed(() => [
  ...new Set(entries.value.map((item) => item.category || '其他')),
])
const versions = computed(() => [...new Set(entries.value.map((item) => item.version))])
const sources = computed(() => [...new Set(entries.value.map((item) => item.source || 'xuanyuan'))])
const filtered = computed(() => {
  const needle = search.value.trim().toLowerCase()
  return entries.value.filter((item) => {
    const origin = item.source || 'xuanyuan'
    if (source.value && source.value !== origin) return false
    if (category.value && category.value !== (item.category || '其他')) return false
    if (version.value && version.value !== item.version) return false
    return [
      item.name,
      item.image,
      item.description,
      item.category,
      item.version,
      sourceNames[origin],
    ].some((value) => value?.toLowerCase().includes(needle))
  })
})
const visible = computed(() =>
  filtered.value.slice((page.value - 1) * pageSize, page.value * pageSize),
)
const active = computed(
  () => !!(source.value || category.value || version.value || search.value.trim()),
)
watch([search, source, category, version], () => {
  page.value = 1
})
watch(entries, () => {
  if (!categories.value.includes(category.value)) category.value = ''
  if (!sources.value.includes(source.value)) source.value = ''
  if (!versions.value.includes(version.value)) version.value = ''
  page.value = Math.min(page.value, Math.max(1, Math.ceil(filtered.value.length / pageSize)))
})
function clear() {
  search.value = category.value = version.value = source.value = ''
}
function dateTime(value?: string | null) {
  if (!value || Number.isNaN(Date.parse(value))) return ''
  return new Intl.DateTimeFormat('zh-CN', {
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  }).format(new Date(value))
}
</script>

<template>
  <section class="panel catalog">
    <div class="panel__header">
      <div>
        <span class="panel__eyebrow">APPLICATION CATALOG</span>
        <h2>
          随包与热门应用 <small aria-live="polite">{{ filtered.length }} 项</small>
        </h2>
      </div>
    </div>
    <div class="catalog-meta">
      <span v-if="snapshot?.isFallback"
        >还未获取轩辕榜单。内置推荐需要本机已有镜像或联网下载。</span
      >
      <template v-else-if="snapshot">
        <span v-if="snapshot.isStale" role="status"
          >轩辕榜单暂未更新，正在显示上次保存的结果。</span
        >
        <span v-if="dateTime(snapshot.fetchedAtUtc)"
          >同步于 {{ dateTime(snapshot.fetchedAtUtc) }}</span
        >
        <span v-if="!snapshot.isStale && dateTime(snapshot.expiresAtUtc)"
          >有效期至 {{ dateTime(snapshot.expiresAtUtc) }}</span
        >
      </template>
    </div>
    <div class="catalog-filters">
      <el-select v-model="source" clearable placeholder="全部来源" aria-label="按来源筛选">
        <el-option
          v-for="name in sources"
          :key="name"
          :value="name"
          :label="sourceNames[name] || name"
        />
      </el-select>
      <el-select v-model="category" clearable placeholder="全部分类" aria-label="按分类筛选">
        <el-option v-for="name in categories" :key="name" :value="name" :label="name" />
      </el-select>
      <el-select v-model="version" clearable placeholder="版本或标签" aria-label="按版本或标签筛选">
        <el-option v-for="name in versions" :key="name" :value="name" :label="name" />
      </el-select>
      <el-button :disabled="!active" @click="clear">清除筛选</el-button>
    </div>
    <div class="catalog-grid">
      <article v-for="item in visible" :key="item.id" class="catalog-card">
        <div class="catalog-card__icon">
          <el-icon :size="24"
            ><Document v-if="item.source === 'bundled'" /><Monitor
              v-else-if="item.source === 'site-example'" /><Box v-else
          /></el-icon>
        </div>
        <div class="summary">
          <div class="title">
            <strong>{{ item.name }}</strong>
            <el-tag size="small" type="info">{{
              sourceNames[item.source || 'xuanyuan'] || item.source
            }}</el-tag>
          </div>
          <p v-if="item.description && item.description !== item.image">{{ item.description }}</p>
          <p v-if="item.available === false" class="reason" role="status">
            {{ item.unavailableReason }}
          </p>
          <small v-if="item.source === 'bundled'">随包版本 {{ item.version }} · 本机部署</small>
          <small v-else-if="item.source === 'site-example'"
            >运行环境 {{ item.version }} · 仅本机访问</small
          >
          <small v-else
            >{{ item.category || '其他' }} · {{ item.image }} · 标签 {{ item.version }}</small
          >
        </div>
        <el-button
          type="primary"
          plain
          :disabled="item.installed || item.available === false"
          @click="emit('install', item)"
        >
          {{ item.installed ? '已安装' : '安装' }}
        </el-button>
      </article>
    </div>
    <el-empty
      v-if="!loading && !filtered.length"
      :description="active ? '没有符合条件的应用' : '暂无可用应用'"
    />
    <ElPagination
      v-if="filtered.length > pageSize"
      v-model:current-page="page"
      :page-size="pageSize"
      :total="filtered.length"
      :pager-count="5"
      background
      size="small"
      layout="prev, pager, next"
      aria-label="应用目录分页"
    />
  </section>
</template>

<style scoped>
.catalog {
  overflow: hidden;
  padding-bottom: 14px;
}
.catalog-meta,
.catalog-filters,
.title {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px 12px;
}
.catalog-meta {
  color: var(--el-text-color-secondary);
  font-size: 13px;
  padding: 0 18px;
  line-height: 1.5;
}
.catalog-filters {
  padding: 12px 18px;
}
.catalog-filters .el-select {
  flex: 1 1 140px;
  min-width: 0;
}
.catalog-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 420px), 1fr));
}
.catalog-card {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  align-items: center;
  gap: 12px;
  padding: 14px 18px;
  border-top: 1px solid var(--el-border-color-extra-light);
}
.summary {
  overflow-wrap: anywhere;
}
.catalog-card__icon {
  display: grid;
  place-items: center;
  width: 40px;
  height: 40px;
  color: var(--el-color-primary);
  background: var(--el-color-primary-light-9);
  border-radius: 10px;
}
.catalog-card p,
.catalog-card small,
.catalog h2 small {
  font-size: 12px;
  font-weight: 400;
  color: var(--el-text-color-regular);
  margin: 4px 0;
}
.catalog-card small {
  display: block;
  line-height: 1.45;
}
.catalog-card .reason {
  color: var(--el-text-color-secondary);
}
.el-pagination {
  justify-content: center;
  margin-top: 12px;
  flex-wrap: wrap;
  row-gap: 8px;
}
@media (max-width: 600px) {
  .catalog-filters {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 8px;
  }
  .catalog-card {
    grid-template-columns: minmax(0, 1fr) auto;
    padding-inline: 14px;
  }
  .catalog-card__icon {
    display: none;
  }
}
</style>
