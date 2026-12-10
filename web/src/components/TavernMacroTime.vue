<script setup lang="ts">
import type { TavernMacroTime } from '@/services/tavernTime'
defineProps<{ value: TavernMacroTime }>()
</script>

<template>
  <p class="tavern-macro-time" aria-label="宏时间快照">
    本次时间 <time :datetime="value.now">{{ value.now }}</time
    >；时区 {{ value.timeZoneId }}；语言 {{ value.locale }}。同次检查及其分页使用这份时间。
  </p>
</template>

<style scoped>
.tavern-macro-time {
  color: var(--el-text-color-secondary);
  overflow-wrap: anywhere;
}
</style>
