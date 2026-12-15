<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import WebsiteAvailabilityPanel from './WebsiteAvailabilityPanel.vue'
import { ApiError } from '@/services/apiClient'
import {
  websites,
  websiteListenerLabel,
  type WebsiteDraft,
  type WebsiteHomepageReport,
} from '@/services/websites'

const props = defineProps<{ site: WebsiteDraft; publishedVersion: number }>()
const emit = defineEmits<{ denied: [reason: ApiError] }>()
// The parent recreates this panel for each published revision. Avoid monitoring the redirect itself.
const target = props.site.routing.httpsRedirect
const preferred = target?.statusCode
  ? props.site.routing.listeners.findIndex(
      (item) =>
        item.port === target.port &&
        props.site.tls?.listeners.some(
          (tls) => tls.port === item.port && tls.address === item.address,
        ),
    )
  : 0
const listenerIndex = ref(Math.max(0, preferred))
const hostnameIndex = ref(
  target?.statusCode ? Math.max(0, props.site.routing.hostnames.indexOf(target.hostname)) : 0,
)
const busy = ref(false)
const report = ref<WebsiteHomepageReport | null>(null)
const error = ref('')
let active: AbortController | undefined
const messages = {
  Timeout: '3 秒内没有收到完整响应。',
  ConnectionFailed: '无法连接网站，请检查服务和监听地址。',
  GenerationMismatch: '网站响应和已发布的版本不一致，请刷新网站详情。',
  TlsFailed: '未能验证 HTTPS 连接，请检查已发布的证书和域名。',
}
const listener = computed(() => props.site.routing.listeners[listenerIndex.value])
const tls = computed(
  () =>
    !!props.site.tls?.listeners.some(
      (item) => item.address === listener.value?.address && item.port === listener.value?.port,
    ),
)
const ok = computed(() => {
  const status = report.value?.observation.status
  return !!status && status >= 200 && status < 300
})

const reportLabel = computed(() => {
  const observation = report.value?.observation
  if (observation?.result !== 'Response') return '检查未通过'
  if (ok.value) return '首页正常'
  if (observation.status && [301, 302, 303, 307, 308].includes(observation.status))
    return '收到跳转响应，未访问目标页'
  return '首页响应异常'
})

function reset() {
  active?.abort()
  active = undefined
  busy.value = false
  report.value = null
  error.value = ''
}
watch([listenerIndex, hostnameIndex, () => props.site.siteId, () => props.publishedVersion], reset)
onBeforeUnmount(reset)

async function check() {
  if (busy.value || !listener.value) return
  reset()
  const controller = new AbortController()
  active = controller
  busy.value = true
  try {
    const value = await websites.checkHomepage(
      props.site.siteId,
      props.publishedVersion,
      listenerIndex.value,
      hostnameIndex.value,
      controller.signal,
    )
    if (controller.signal.aborted) return
    const { result, status, elapsedMs } = value.observation
    if (
      value.siteId !== props.site.siteId ||
      value.publishedVersion !== props.publishedVersion ||
      value.listenerIndex !== listenerIndex.value ||
      value.hostnameIndex !== hostnameIndex.value ||
      value.observation.tls !== tls.value ||
      !Number.isFinite(Date.parse(value.checkedAtUtc)) ||
      !Number.isSafeInteger(elapsedMs) ||
      elapsedMs < 0 ||
      elapsedMs > 15000 ||
      (result === 'Response'
        ? typeof status !== 'number' || !Number.isInteger(status) || status < 200 || status > 599
        : !Object.prototype.hasOwnProperty.call(messages, result) ||
          status !== null ||
          (result === 'TlsFailed' && !tls.value))
    )
      throw new Error('WEBSITE_HOMEPAGE_INVALID')
    report.value = value
  } catch (reason) {
    if (controller.signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      emit('denied', reason)
      return
    }
    error.value =
      reason instanceof ApiError && [404, 409].includes(reason.status)
        ? '发布状态已变更，请刷新网站详情。'
        : '未能完成检查，请稍后重试。'
  } finally {
    if (!controller.signal.aborted) busy.value = false
  }
}
</script>

<template>
  <section aria-label="首页检查" class="homepage-check">
    <div class="controls">
      <el-select
        v-if="site.routing.listeners.length > 1"
        v-model="listenerIndex"
        aria-label="首页监听地址"
      >
        <el-option
          v-for="(item, i) in site.routing.listeners"
          :key="i"
          :value="i"
          :label="websiteListenerLabel(item)"
        />
      </el-select>
      <el-select
        v-if="site.routing.hostnames.length > 1"
        v-model="hostnameIndex"
        aria-label="首页域名"
      >
        <el-option
          v-for="(name, i) in site.routing.hostnames"
          :key="name"
          :value="i"
          :label="name"
        />
      </el-select>
      <el-button :loading="busy" :disabled="!listener" @click="check">检查首页</el-button>
      <span v-if="!tls && site.routing.httpsRedirect?.statusCode"
        >此地址会跳转。自动检查不会跟随跳转，建议选择 HTTPS 地址。</span
      >
      <span v-else>从本机访问已发布的 {{ tls ? 'HTTPS' : 'HTTP' }} 首页，不跟随跳转。</span>
    </div>
    <div aria-live="polite">
      <el-alert v-if="error" :title="error" type="warning" :closable="false" />
      <div v-else-if="report" class="result">
        <el-tag :type="ok ? 'success' : 'warning'">
          {{ reportLabel }}
        </el-tag>
        <span v-if="report.observation.result === 'Response'"
          >HTTP {{ report.observation.status }}</span
        >
        <span v-else>{{ messages[report.observation.result] }}</span>
        <span
          >{{ report.observation.elapsedMs }} ms ·
          {{ new Date(report.checkedAtUtc).toLocaleString('zh-CN', { hour12: false }) }}</span
        >
      </div>
    </div>
    <WebsiteAvailabilityPanel
      :site="site"
      :published-version="publishedVersion"
      :listener-index="listenerIndex"
      :hostname-index="hostnameIndex"
      @denied="emit('denied', $event)"
    />
  </section>
</template>

<style scoped>
.homepage-check {
  margin-block: 12px;
}
.controls,
.result {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  font-size: 13px;
  color: var(--el-text-color-regular);
  overflow-wrap: anywhere;
}
.controls .el-select {
  width: 220px;
  max-width: 100%;
}
.result,
.el-alert {
  margin-top: 8px;
}
</style>
