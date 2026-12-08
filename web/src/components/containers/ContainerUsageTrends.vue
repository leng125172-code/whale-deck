<script setup lang="ts">
import { computed } from 'vue'
import UsageMetricCard from '@/components/overview/UsageMetricCard.vue'
import type { ContainerUsage, MetricSeriesSnapshot, MetricValue } from '@/services/contracts'
import { formatBytes, formatQuantity } from '@/services/displayUnits'
import { RollingTelemetryHistory, TELEMETRY_INTERVAL_MS } from '@/services/rollingTelemetry'
import type { UsageMetric } from '@/services/workstationOverview'

const props = defineProps<{
  containerId: string
  state: string
  sample?: ContainerUsage
  stale: boolean
  now: number
  history: MetricSeriesSnapshot[]
  historyFailed: boolean
  refreshFailed: boolean
}>()

const definitions = [
  { key: 'cpu', kind: 'container.cpu.utilization', label: 'CPU 使用率' },
  { key: 'memory', kind: 'container.memory.utilization', label: '内存使用率' },
] as const
const kinds = new Set<string>(definitions.map(({ kind }) => kind))
const metrics = computed<UsageMetric[]>(() => {
  const { sample, containerId } = props
  const sampledAt = Date.parse(sample?.sampledAtUtc ?? '')
  const stopped = !['running', 'paused'].includes(props.state) || sample?.quality === 'Stopped'
  const stale = props.stale || sampledAt > props.now + TELEMETRY_INTERVAL_MS
  const unavailable = sample?.quality === 'Unavailable'
  const current: MetricValue[] = []
  if (
    sample?.containerId === containerId &&
    sample.sampledAtUtc &&
    Number.isFinite(sampledAt) &&
    !stopped &&
    !stale &&
    !unavailable &&
    !props.refreshFailed
  ) {
    for (const { key, kind } of definitions) {
      const value = key === 'cpu' ? sample.cpuPercent : sample.memoryPercent
      if (validPercentage(value, key)) {
        current.push({
          kind,
          deviceId: containerId,
          value,
          unit: 'percent',
          quality: 'Good',
          sampledAtUtc: sample.sampledAtUtc,
        })
      }
    }
  }
  const history = new RollingTelemetryHistory(kinds).update(
    props.history.filter((item) => item.deviceId === containerId && item.unit === 'percent'),
    current,
    new Date(props.now).toISOString(),
  )
  return definitions.map(({ key, kind, label }) => {
    const percentage = current.find((item) => item.kind === kind)?.value ?? null
    const trend =
      history
        .find((item) => item.kind === kind)
        ?.points.map(({ value }) => (validPercentage(value, key) ? value : null)) ?? []
    const values = trend.filter((value): value is number => value !== null)
    let status: UsageMetric['status'] = 'missing'
    if (stopped) status = 'stopped'
    else if (stale) status = 'stale'
    else if (unavailable) status = 'unavailable'
    else if (percentage !== null) status = 'live'
    else if (key === 'cpu' && sample?.quality === 'Warmup') status = 'warmup'
    return {
      key,
      label,
      percentage,
      status,
      trend,
      value: formatQuantity(percentage, '%', 1),
      detail:
        key === 'cpu'
          ? '100% 为一个逻辑核心'
          : percentage === null
            ? '已扣除可回收文件缓存'
            : `${formatBytes(sample?.memoryUsedBytes)} / ${formatBytes(sample?.memoryLimitBytes)}`,
      average: values.length ? values.reduce((sum, value) => sum + value, 0) / values.length : null,
      peak: values.length ? Math.max(...values) : null,
    }
  })
})

function validPercentage(value: number | null, key: 'cpu' | 'memory'): value is number {
  return value !== null && Number.isFinite(value) && value >= 0 && (key === 'cpu' || value <= 100)
}
</script>

<template>
  <section aria-label="容器资源趋势">
    <el-alert
      v-if="historyFailed"
      title="容器历史采样刷新失败"
      type="warning"
      :closable="false"
      class="container-trends__notice"
    />
    <div class="container-trends">
      <UsageMetricCard
        v-for="metric in metrics"
        :key="metric.key"
        :metric="metric"
        :refresh-failed="refreshFailed"
        :relative-to-core="metric.key === 'cpu'"
      />
    </div>
  </section>
</template>

<style scoped>
.container-trends {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(240px, 100%), 1fr));
  gap: 8px;
  min-width: 0;
}

.container-trends__notice {
  margin-bottom: 8px;
}
</style>
