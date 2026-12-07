<script setup lang="ts">
import { computed } from 'vue'
import TelemetryChart from '@/components/overview/TelemetryChart.vue'
import type { WorkspaceResourceTimeline } from '@/services/developmentWorkspaces'

const props = defineProps<{ timeline: WorkspaceResourceTimeline }>()
const points = computed(() => props.timeline.points)
const elapsedMs = computed(() => points.value.map((point) => point.elapsedMs))
const labels = computed(() => elapsedMs.value.map(String))
const cpu = computed(() =>
  points.value.map((point, index, samples) => {
    const previous = samples[index - 1]
    return previous
      ? (point.cpuUsageUsec - previous.cpuUsageUsec) / (point.elapsedMs - previous.elapsedMs)
      : null
  }),
)
const memory = computed(() => points.value.map((point) => point.memoryCurrentBytes / 1048576))
</script>

<template>
  <section aria-label="运行资源趋势">
    <h3>运行资源趋势</h3>
    <p v-if="!points.length">没有可用的资源时序采样。</p>
    <template v-else>
      <p v-if="timeline.limited">采样超过上限，长任务保留了间隔较大的采样点。</p>
      <div v-if="points.length > 1" class="resource-trend-charts">
        <div>
          <h4>CPU 区间均值（毫核）</h4>
          <TelemetryChart
            :labels="labels"
            :elapsed-ms="elapsedMs"
            :series="[{ name: 'CPU', color: 'var(--el-color-primary)', values: cpu }]"
            unit="毫核"
          />
        </div>
        <div>
          <h4>内存（MiB）</h4>
          <TelemetryChart
            :labels="labels"
            :elapsed-ms="elapsedMs"
            :series="[{ name: '内存', color: 'var(--el-color-success)', values: memory }]"
            unit="MiB"
          />
        </div>
      </div>
      <p v-else>只有一个采样点，无法计算区间趋势。</p>
      <details>
        <summary>采样明细（{{ points.length }} 个）</summary>
        <el-table :data="points" size="small" aria-label="资源采样明细">
          <el-table-column prop="elapsedMs" label="经过时间（毫秒）" />
          <el-table-column prop="cpuUsageUsec" label="累计 CPU 时间（微秒）" />
          <el-table-column prop="memoryCurrentBytes" label="当前内存（字节）" />
        </el-table>
      </details>
    </template>
  </section>
</template>

<style scoped>
.resource-trend-charts {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 300px), 1fr));
  gap: 16px;
}

.resource-trend-charts > div {
  min-width: 0;
}
</style>
