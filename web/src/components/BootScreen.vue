<script setup lang="ts">
defineProps<{ issue?: 'slow' | 'failed' }>()
function reload() {
  window.location.reload()
}
const whaleMarkUrl = '/images/whaledeck-mark.png'
</script>

<template>
  <div
    class="boot-screen"
    role="status"
    aria-live="polite"
    :aria-label="issue ? 'WhaleDeck 启动提示' : '正在启动 WhaleDeck 协同平台'"
  >
    <div class="boot-screen__glow" aria-hidden="true" />
    <div class="boot-screen__content">
      <span class="boot-screen__mark">
        <img :src="whaleMarkUrl" alt="" />
      </span>
      <strong>WhaleDeck 协同平台</strong>
      <small>WORKSTATION CONTROL PLANE</small>
      <template v-if="issue">
        <p class="boot-issue">
          {{
            issue === 'slow'
              ? '页面加载较慢，可以继续等待或重新加载。'
              : '页面加载失败，请检查连接后重试。'
          }}
        </p>
        <el-button type="primary" @click="reload">重新加载页面</el-button>
      </template>
      <template v-else>
        <span class="boot-screen__dots" aria-hidden="true"><i /><i /><i /></span>
        <p>正在连接身份与平台服务</p>
      </template>
    </div>
  </div>
</template>

<style scoped>
.boot-screen__content .boot-issue {
  max-width: min(85vw, 26rem);
  margin: 1rem auto;
  color: var(--el-text-color-regular);
  font-size: 14px;
  text-align: center;
}
</style>
