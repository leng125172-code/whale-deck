<script setup lang="ts">
import { computed } from 'vue'
import { telemetrySegments } from '@/services/rollingTelemetry'

const props = defineProps<{
  values: Array<number | null>
  scaleMax: number
  label: string
}>()

const paths = computed(() =>
  telemetrySegments(props.values).map((segment) => {
    const points = segment.map(({ index, value }) => ({
      x: 3 + (index / Math.max(1, props.values.length - 1)) * 114,
      y: 41 - (value / (props.scaleMax || 1)) * 38,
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
  <svg v-if="paths.length" viewBox="0 0 120 44" role="img" :aria-label="label">
    <template v-for="segment in paths" :key="segment.key">
      <circle v-if="segment.single" :cx="segment.start.x" :cy="segment.start.y" r="2" />
      <path v-else :d="segment.path" />
    </template>
  </svg>
</template>

<style scoped>
path {
  fill: none;
  stroke: currentColor;
  stroke-linecap: round;
  stroke-width: 1.5;
}

circle {
  fill: currentColor;
}
</style>
