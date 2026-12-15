<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ApiError } from '@/services/apiClient'
import {
  websites,
  websiteListenerLabel,
  type WebsiteAvailability,
  type WebsiteDraft,
} from '@/services/websites'

const props = defineProps<{
  site: WebsiteDraft
  publishedVersion: number
  listenerIndex: number
  hostnameIndex: number
  disableOnly?: boolean
}>()
const emit = defineEmits<{ denied: [reason: ApiError] }>()
const open = ref(false)
const busy = ref(false)
const error = ref('')
const view = ref<WebsiteAvailability | null>(null)
const labels = {
  Disabled: '未开启',
  Paused: '已暂停',
  Pending: '等待首次检查',
  Up: '首页正常',
  Down: '首页异常',
  Indeterminate: '检查服务异常',
}
const outcomes = {
  Timeout: '连接超时',
  ConnectionFailed: '无法连接',
  TlsFailed: 'HTTPS 验证失败',
  GenerationMismatch: '发布版本不一致',
  CheckFailed: '检查未完成',
}
const enabled = computed(() => view.value?.dueAtUtc != null)
const changed = computed(
  () =>
    enabled.value &&
    (props.listenerIndex !== view.value?.listenerIndex ||
      props.hostnameIndex !== view.value?.hostnameIndex),
)
let current: AbortController | undefined
function endpoint(index: number, host: number) {
  const routing = props.site.routing
  const listener = routing.listeners[index]
  if (!listener) return ''
  const protocol = props.site.tls?.listeners.some(
    (l) => l.address === listener.address && l.port === listener.port,
  )
    ? 'HTTPS'
    : 'HTTP'
  return [protocol, websiteListenerLabel(listener), routing.hostnames[host]]
    .filter(Boolean)
    .join(' · ')
}
function reset() {
  current?.abort()
  current = undefined
  busy.value = false
  open.value = false
  error.value = ''
  view.value = null
}
watch(() => [props.site.siteId, props.publishedVersion], reset)
onBeforeUnmount(reset)

async function request(enable?: boolean) {
  if (busy.value || (enable && props.disableOnly) || (enable !== undefined && !view.value)) return
  const previous = view.value
  const controller = new AbortController()
  current = controller
  open.value = true
  error.value = ''
  busy.value = true
  try {
    const input =
      enable === undefined || !previous
        ? undefined
        : {
            publishedVersion: props.publishedVersion,
            revision: previous.revision,
            listenerIndex: enable ? props.listenerIndex : previous.listenerIndex,
            hostnameIndex: enable ? props.hostnameIndex : previous.hostnameIndex,
            enabled: enable,
          }
    const data = await websites.availability(props.site.siteId, controller.signal, input)
    if (controller.signal.aborted) return
    if (
      data.siteId !== props.site.siteId ||
      data.publishedVersion !== props.publishedVersion ||
      !Object.prototype.hasOwnProperty.call(labels, data.state) ||
      !Number.isSafeInteger(data.revision) ||
      data.revision < 0 ||
      !Number.isInteger(data.listenerIndex) ||
      data.listenerIndex < 0 ||
      data.listenerIndex >= props.site.routing.listeners.length ||
      !Number.isInteger(data.hostnameIndex) ||
      data.hostnameIndex < 0 ||
      data.hostnameIndex >= Math.max(1, props.site.routing.hostnames.length) ||
      ![0, 1, 2].includes(data.consecutiveFailures) ||
      (data.dueAtUtc === null) !== ['Disabled', 'Paused'].includes(data.state) ||
      (data.dueAtUtc !== null && !Number.isFinite(Date.parse(data.dueAtUtc))) ||
      (data.checkedAtUtc !== null && !Number.isFinite(Date.parse(data.checkedAtUtc))) ||
      (data.checkedAtUtc === null) !== (data.lastResult === null) ||
      (data.lastResult === 'Response'
        ? data.lastStatus === null ||
          !Number.isInteger(data.lastStatus) ||
          data.lastStatus < 200 ||
          data.lastStatus > 599
        : data.lastStatus !== null ||
          (data.lastResult !== null &&
            !Object.prototype.hasOwnProperty.call(outcomes, data.lastResult))) ||
      (input &&
        (data.revision !== input.revision + 1 ||
          data.state !== (input.enabled ? 'Pending' : 'Disabled') ||
          data.listenerIndex !== input.listenerIndex ||
          data.hostnameIndex !== input.hostnameIndex))
    )
      throw new Error('WEBSITE_AVAILABILITY_INVALID')
    view.value = data
  } catch (e) {
    if (controller.signal.aborted) return
    view.value = null
    if (e instanceof ApiError && [401, 403].includes(e.status)) {
      reset()
      emit('denied', e)
      return
    }
    error.value =
      e instanceof ApiError && [404, 409].includes(e.status)
        ? '网站或检查设置已变更，请刷新网站详情。'
        : enable === undefined
          ? '暂时无法读取自动检查设置。'
          : '未能确认保存结果，请刷新检查状态。'
  } finally {
    if (current === controller) busy.value = false
  }
}
</script>
<template>
  <el-button v-if="!open" class="toggle" @click="request()">首页自动检查</el-button>
  <section v-else class="monitor" aria-label="首页自动检查" :aria-busy="busy">
    <div class="actions header">
      <strong>首页自动检查</strong>
      <el-button text :loading="busy" @click="request()">刷新检查状态</el-button>
      <el-button text :disabled="busy" @click="reset">收起</el-button>
    </div>
    <el-alert v-if="error" type="warning" :title="error" :closable="false" />
    <template v-if="view">
      <p role="status">
        <el-tag
          size="small"
          :type="
            view.consecutiveFailures === 1
              ? 'warning'
              : view.state === 'Up'
                ? 'success'
                : view.state === 'Down'
                  ? 'danger'
                  : view.state === 'Indeterminate'
                    ? 'warning'
                    : 'info'
          "
          >{{
            view.consecutiveFailures === 1 ? '本次检查异常，等待复查' : labels[view.state]
          }}</el-tag
        >
        <template v-if="view.lastResult">
          ·
          {{
            view.lastResult === 'Response' ? 'HTTP ' + view.lastStatus : outcomes[view.lastResult]
          }}</template
        >
        <time v-if="view.checkedAtUtc" :datetime="view.checkedAtUtc">{{
          new Date(view.checkedAtUtc).toLocaleString('zh-CN', { hour12: false })
        }}</time>
      </p>
      <p v-if="enabled">检查地址　{{ endpoint(view.listenerIndex, view.hostnameIndex) }}</p>
      <p v-else-if="view.state === 'Paused'">请先核对权限和网站运行环境。</p>
      <p v-if="disableOnly">网站服务暂时不可用。已开启的检查仍可关闭。</p>
      <p v-else-if="!enabled || changed">当前选择　{{ endpoint(listenerIndex, hostnameIndex) }}</p>
      <p>
        本机每 5
        分钟检查一次。连续两次异常时发站内消息，恢复后再通知一次。重新发布或停用网站会关闭检查。
      </p>
      <div class="actions">
        <el-button
          v-if="!disableOnly && (!enabled || changed)"
          type="primary"
          :disabled="busy"
          @click="request(true)"
          >{{ enabled ? '改用当前地址' : '开启自动检查' }}</el-button
        >
        <el-button v-if="enabled" :disabled="busy" @click="request(false)">关闭自动检查</el-button>
      </div>
    </template>
  </section>
</template>
<style scoped>
.toggle,
.monitor {
  margin-top: 10px;
}
.monitor {
  container-type: inline-size;
  padding: 12px;
  overflow-wrap: anywhere;
  border: 1px solid var(--el-border-color-lighter);
  border-radius: var(--el-border-radius-base);
}
.actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
}
.actions .el-button {
  margin: 0;
}
time {
  display: inline-block;
  margin-inline-start: 6px;
  font-variant-numeric: tabular-nums;
}
.header strong {
  margin-inline-end: auto;
}
@container (max-width: 360px) {
  .header strong {
    flex-basis: 100%;
  }
  time {
    display: block;
    margin-inline-start: 0;
  }
}
p {
  font-size: 13px;
  color: var(--el-text-color-regular);
  line-height: 1.55;
}
</style>
