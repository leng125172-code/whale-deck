<script setup lang="ts">
import { computed } from 'vue'
import { formatQuantity } from '@/services/displayUnits'
import { telemetrySegments } from '@/services/rollingTelemetry'
import type { UsageMetric } from '@/services/workstationOverview'

const props = defineProps<{
  metric: UsageMetric
  refreshFailed?: boolean
  relativeToCore?: boolean
}>()
const available = computed(() => !props.refreshFailed && props.metric.percentage !== null)
const number = computed(() => props.metric.value.replace(/%$/, ''))
const color = computed(() => {
  if (!available.value || props.relativeToCore) return 'neutral'
  const value = props.metric.percentage!
  return value >= 85 ? 'danger' : value >= 70 ? 'warning' : 'neutral'
})
const status = computed(() => {
  if (props.refreshFailed) return '刷新失败'
  if (color.value === 'danger') return '高占用'
  if (color.value === 'warning') return '占用较高'
  return {
    live: '',
    stale: '采样已过期',
    offline: 'Agent 离线',
    missing: '暂无采样',
    stopped: '未运行',
    warmup: '采样预热',
    unavailable: '采样不可用',
  }[props.metric.status]
})
const scaleMax = computed(() =>
  props.relativeToCore ? Math.max(100, props.metric.peak ?? 0, props.metric.percentage ?? 0) : 100,
)
const paths = computed(() =>
  telemetrySegments(props.metric.trend).map((segment) => {
    const points = segment.map(({ index, value }) => ({
      x: 3 + (index / Math.max(1, props.metric.trend.length - 1)) * 114,
      y: 41 - (value / scaleMax.value) * 38,
    }))
    return {
      key: segment[0]!.index,
      start: points[0]!,
      single: points.length === 1,
      path: points.map(({ x, y }, index) => `${index ? 'L' : 'M'}${x} ${y}`).join(' '),
    }
  }),
)
</script>

<template>
  <article class="usage-card" :data-tone="color" :aria-label="metric.label">
    <header class="usage-card__heading">
      <h3>{{ metric.label }}</h3>
      <span v-if="status" class="usage-card__status">{{ status }}</span>
    </header>
    <div class="usage-card__main">
      <span class="usage-card__value">
        <strong>{{ available ? number : '—' }}</strong>
        <span v-if="available">%</span>
      </span>
      <svg
        v-if="paths.length"
        class="usage-card__trend"
        viewBox="0 0 120 44"
        role="img"
        :aria-label="`${metric.label}近 6 分钟趋势，缺失采样留空`"
      >
        <template v-for="segment in paths" :key="segment.key">
          <circle v-if="segment.single" :cx="segment.start.x" :cy="segment.start.y" r="2" />
          <path v-else :d="segment.path" />
        </template>
      </svg>
      <span v-else class="usage-card__empty">暂无趋势</span>
    </div>
    <dl v-if="metric.average !== null" class="usage-card__stats">
      <div>
        <dt>近 6 分钟平均</dt>
        <dd>{{ formatQuantity(metric.average, '%', 1) }}</dd>
      </div>
      <div>
        <dt>峰值</dt>
        <dd>{{ formatQuantity(metric.peak, '%', 1) }}</dd>
      </div>
    </dl>
    <p class="usage-card__detail">{{ metric.detail }}</p>
  </article>
</template>

<style scoped>
.usage-card {
  display: grid;
  align-content: start;
  gap: 8px;
  min-width: 0;
  padding: 14px;
  border: 1px solid var(--el-border-color-lighter);
  border-radius: 12px;
  background: color-mix(in srgb, var(--whaledeck-soft-bg) 68%, var(--whaledeck-panel-bg));
}

.usage-card[data-tone='warning'] {
  border-color: color-mix(in srgb, var(--el-color-warning) 42%, var(--el-border-color-lighter));
}

.usage-card[data-tone='danger'] {
  border-color: color-mix(in srgb, var(--el-color-danger) 42%, var(--el-border-color-lighter));
}

.usage-card__heading,
.usage-card__main,
.usage-card__stats {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 12px;
}

.usage-card__heading {
  justify-content: space-between;
}

.usage-card__heading h3 {
  margin: 0;
  color: var(--el-text-color-primary);
  font-size: 13px;
  font-weight: 600;
}

.usage-card__status,
.usage-card__empty,
.usage-card__detail,
.usage-card__stats dt,
.usage-card__value > span {
  color: var(--el-text-color-regular);
  font-size: 12px;
}

.usage-card__main {
  justify-content: space-between;
  min-height: 44px;
}

.usage-card__value,
.usage-card__stats dd {
  font-variant-numeric: tabular-nums;
}

.usage-card__value strong {
  margin-right: 4px;
  color: var(--el-text-color-primary);
  font-size: 28px;
  line-height: 1;
}

.usage-card__trend {
  flex: 0 1 110px;
  width: 110px;
  max-width: 100%;
  height: 44px;
  color: var(--el-text-color-regular);
}

.usage-card__trend path {
  fill: none;
  stroke: currentColor;
  stroke-linecap: round;
  stroke-width: 1.5;
}

.usage-card__trend circle {
  fill: currentColor;
}

.usage-card__stats,
.usage-card__stats dd,
.usage-card__detail {
  margin: 0;
}

.usage-card__stats dd {
  color: var(--el-text-color-primary);
  font-size: 13px;
}

.usage-card__detail {
  overflow-wrap: anywhere;
}
</style>
