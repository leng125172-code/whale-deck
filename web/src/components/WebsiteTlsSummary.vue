<script setup lang="ts">
import { websiteListenerLabel, type WebsiteTlsSnapshot } from '@/services/websites'
defineProps<{ tls?: WebsiteTlsSnapshot | null }>()
</script>
<template>
  <div class="website-tls-summary">
    <template v-if="tls">
      <p>HTTPS · 证书版本 {{ tls.certificateVersion }}</p>
      <p>
        证书编号：<code>{{ tls.certificateId }}</code>
      </p>
      <p>HTTPS 监听：{{ tls.listeners.map(websiteListenerLabel).join('、') }}</p>
    </template>
    <p v-else>HTTP</p>
  </div>
</template>
<style scoped>
code {
  overflow-wrap: anywhere;
}
p {
  color: var(--el-text-color-secondary);
  line-height: 1.7;
}
</style>
