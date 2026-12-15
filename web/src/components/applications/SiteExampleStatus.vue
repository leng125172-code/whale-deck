<script setup lang="ts">
import type { SiteExampleConfiguration } from '@/services/contracts'
defineProps<{ site: SiteExampleConfiguration }>()
const names: Record<string, string> = {
  Missing: '未创建容器',
  Stopped: '已停止',
  Restarting: '正在重启',
  Paused: '已暂停',
  Starting: '正在启动',
  Healthy: '运行正常',
  Unhealthy: '健康检查失败',
}
</script>

<template>
  <section class="example-status" aria-label="示例运行情况">
    <div class="heading">
      <strong>{{ site.name }} · {{ site.version }}</strong>
      <el-tag :type="site.state === 'Healthy' ? 'success' : 'info'">
        {{ names[site.state] || '状态未知' }}
      </el-tag>
    </div>
    <template v-if="site.running">
      <div class="runtime-values">
        <span
          >本机端口 <b>{{ site.running.hostPort }}</b></span
        >
        <span
          >CPU 上限 <b>{{ site.running.cpus }} 核</b></span
        >
        <span
          >内存上限 <b>{{ site.running.memoryMb }} MiB</b></span
        >
      </div>
      <el-alert
        v-if="!site.running.matchesSaved"
        type="warning"
        :closable="false"
        show-icon
        title="运行参数与已保存的配置不同。重部署后生效。"
      />
    </template>
    <p v-else>当前没有可核对的运行参数。</p>
  </section>
</template>

<style scoped>
.example-status {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 10px;
  padding: 14px;
  border: 1px solid var(--el-border-color-lighter);
  border-radius: 8px;
  background: var(--el-fill-color-extra-light);
}
.heading,
.runtime-values {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 20px;
}
.heading {
  justify-content: space-between;
}
.runtime-values,
p {
  color: var(--el-text-color-regular);
  font-size: 13px;
  margin: 0;
}
b {
  color: var(--el-text-color-primary);
  font-variant-numeric: tabular-nums;
}
</style>
