<script setup lang="ts">
import type { WorkspaceOutputEvent, WorkspaceOutputLog } from '@/services/developmentWorkspaces'

defineProps<{ output: WorkspaceOutputLog; live: boolean }>()

const labels = new Map([
  ['CompilerError', '编译错误'],
  ['CompilerWarning', '编译警告'],
  ['RestoreStarted', '正在检查依赖'],
  ['RestoreCurrent', '依赖已就绪'],
  ['BuildSucceeded', '构建成功'],
  ['BuildFailed', '构建失败'],
  ['TestsCollected', '收集到的测试数'],
  ['TestsPassed', '通过的测试数'],
  ['TestsFailed', '失败的测试数'],
  ['TestsSkipped', '跳过的测试数'],
  ['DetailHidden', '其他输出已隐藏'],
])

function label(item: WorkspaceOutputEvent) {
  const kind = labels.get(item.kind) ?? ''
  const detail = item.code ?? item.count
  return detail == null ? kind : `${kind} ${detail}`
}
</script>

<template>
  <section aria-labelledby="workspace-output-title">
    <h3 id="workspace-output-title">{{ live ? '实时输出' : '最后收到的输出' }}</h3>
    <p v-if="output.limited">输出较多或有超长行，部分记录已省略。</p>
    <ol class="workspace-output">
      <li v-for="item in output.items" :key="item.sequence">
        <span class="timestamp">+{{ (item.elapsedMs / 1000).toFixed(1) }} s</span>
        <span class="stream">{{ item.stream }}</span>
        <span>{{ label(item) }}</span>
      </li>
    </ol>
  </section>
</template>

<style scoped>
.workspace-output {
  max-block-size: 18rem;
  overflow: auto;
  margin: 0 0 1rem;
  padding-inline-start: 1.5rem;
  line-height: 1.7;
}
.timestamp,
.stream {
  display: inline-block;
  min-inline-size: 6.5ch;
  margin-inline-end: 0.6rem;
  font-family: var(--el-font-family-monospace, monospace);
  color: var(--el-text-color-secondary);
}
</style>
