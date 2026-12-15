<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { ApiError } from '@/services/apiClient'
import { formatBytes } from '@/services/displayUnits'
import { websites, type WebsiteTraffic } from '@/services/websites'

const props = defineProps<{ siteId: string; publishedVersion: number }>()
const emit = defineEmits<{ denied: [error: ApiError] }>()
const open = ref(false)
const hours = ref(24)
const group = ref(0)
const codes = [200, 204, 206, 301, 302, 304, 400, 401, 403, 404, 405, 413, 429, 500, 502, 503, 504]
const report = ref<WebsiteTraffic | null>(null)
const loading = ref(false)
const error = ref('')
let active: AbortController | undefined

function clear() {
  active?.abort()
  active = undefined
  report.value = null
  loading.value = false
  error.value = ''
}
function collapse() {
  clear()
  open.value = false
}
onBeforeUnmount(clear)
watch(
  () => [props.siteId, props.publishedVersion],
  () => {
    clear()
    open.value = false
  },
)
watch([hours, group], () => {
  if (open.value) void refresh()
})

async function refresh() {
  clear()
  open.value = true
  const controller = new AbortController()
  active = controller
  loading.value = true
  try {
    const value = await websites.traffic(props.siteId, hours.value, group.value, controller.signal)
    if (controller.signal.aborted) return
    if (
      value.siteId !== props.siteId ||
      value.publishedVersion !== props.publishedVersion ||
      value.hours !== hours.value ||
      (value.statusClass ?? null) !== (group.value < 100 ? group.value || null : null) ||
      (value.status ?? null) !== (group.value >= 100 ? group.value : null) ||
      value.containerLineLimit !== 256 ||
      ![value.requests, value.bodyBytes, value.clientErrors, value.serverErrors].every(
        (n) => Number.isSafeInteger(n) && n >= 0,
      ) ||
      value.requests > value.containerLineLimit ||
      value.clientErrors + value.serverErrors > value.requests ||
      !Number.isFinite(Date.parse(value.checkedAtUtc)) ||
      (value.requests === 0
        ? value.averageMs !== null
        : typeof value.averageMs !== 'number' ||
          !Number.isFinite(value.averageMs) ||
          value.averageMs < 0) ||
      !Array.isArray(value.recent) ||
      value.recent.length !== Math.min(value.requests, 50) ||
      value.recent.some(
        (row) =>
          !Number.isFinite(Date.parse(row.atUtc)) ||
          !Number.isSafeInteger(row.status) ||
          row.status < 100 ||
          row.status > 599 ||
          (group.value &&
            (group.value >= 100 ? row.status : Math.trunc(row.status / 100)) !== group.value) ||
          !Number.isSafeInteger(row.bodyBytes) ||
          row.bodyBytes < 0 ||
          !Number.isSafeInteger(row.durationMs) ||
          row.durationMs < 0,
      )
    )
      throw new Error('WEBSITE_TRAFFIC_INVALID')
    report.value = value
  } catch (reason) {
    if (controller.signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      emit('denied', reason)
      return
    }
    error.value =
      reason instanceof ApiError && reason.status === 404
        ? '网站已停用或不可访问，请刷新网站详情。'
        : '暂时无法读取访问记录，请刷新网站详情后重试。'
  } finally {
    if (!controller.signal.aborted) loading.value = false
  }
}
</script>

<template>
  <el-button v-if="!open" @click="refresh">查看访问统计</el-button>
  <section v-else aria-label="网站访问统计" class="site-traffic">
    <h3>访问统计</h3>
    <div class="filters">
      <el-select v-model="hours" aria-label="统计时段">
        <el-option v-for="n in [1, 6, 24]" :key="n" :label="'近 ' + n + ' 小时'" :value="n" />
      </el-select>
      <el-select v-model="group" aria-label="响应状态" filterable>
        <el-option label="全部状态" :value="0" />
        <el-option v-for="n in [1, 2, 3, 4, 5]" :key="n" :label="n + 'xx'" :value="n" />
        <el-option v-for="code in codes" :key="code" :label="String(code)" :value="code" />
      </el-select>
      <el-button :loading="loading" @click="refresh">刷新统计</el-button>
      <el-button @click="collapse">收起统计</el-button>
    </div>
    <p>
      从网站容器最近 256
      行日志中筛选本站请求，包含站点检查和历史发布版本。较早的请求可能已超出范围。
    </p>
    <el-alert v-if="error" type="warning" :closable="false" :title="error" />
    <template v-else-if="report">
      <p>截至 {{ new Date(report.checkedAtUtc).toLocaleString('zh-CN', { hour12: false }) }}</p>
      <p v-if="!report.requests" role="status">这批记录中没有符合条件的请求。</p>
      <template v-else>
        <dl>
          <div>
            <dt>请求数</dt>
            <dd>{{ report.requests }}</dd>
          </div>
          <div>
            <dt>响应体流量</dt>
            <dd>{{ formatBytes(report.bodyBytes) }}</dd>
          </div>
          <div>
            <dt>平均耗时</dt>
            <dd>{{ report.averageMs }} ms</dd>
          </div>
          <div>
            <dt>4xx / 5xx</dt>
            <dd>{{ report.clientErrors }} / {{ report.serverErrors }}</dd>
          </div>
        </dl>
        <details>
          <summary>查看最近 {{ report.recent.length }} 条记录</summary>
          <div class="rows" tabindex="0" aria-label="访问记录">
            <table>
              <thead>
                <tr>
                  <th>时间</th>
                  <th>状态码</th>
                  <th>响应体</th>
                  <th>耗时</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="(row, index) in report.recent" :key="index">
                  <td>
                    <span class="date">{{
                      new Date(row.atUtc).toLocaleDateString('zh-CN', {
                        month: 'numeric',
                        day: 'numeric',
                      })
                    }}</span>
                    {{ new Date(row.atUtc).toLocaleTimeString('zh-CN', { hour12: false }) }}
                  </td>
                  <td>{{ row.status }}</td>
                  <td>{{ formatBytes(row.bodyBytes) }}</td>
                  <td>{{ row.durationMs }} ms</td>
                </tr>
              </tbody>
            </table>
          </div>
        </details>
      </template>
    </template>
  </section>
</template>
<style scoped>
.site-traffic {
  min-width: 0;
  container-type: inline-size;
  margin: 12px 0;
}
.filters {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}
.filters .el-button {
  margin: 0;
}
.el-select {
  max-width: 100%;
  width: 136px;
}
dl {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(120px, 100%), 1fr));
  gap: 8px;
}
dl div {
  padding: 10px;
  border: 1px solid var(--el-border-color-lighter);
  border-radius: var(--el-border-radius-base);
}
dt,
p {
  color: var(--el-text-color-secondary);
  font-size: 13px;
}
dd {
  margin: 4px 0 0;
  font-size: 16px;
  font-weight: 600;
}
summary {
  cursor: pointer;
  color: var(--el-color-primary);
}
.rows {
  overflow: auto;
  max-height: 300px;
}
table {
  width: 100%;
  border-collapse: collapse;
  text-align: left;
  white-space: nowrap;
  font-variant-numeric: tabular-nums;
}
th,
td {
  padding: 8px;
  border-bottom: 1px solid var(--el-border-color-lighter);
}
@container (max-width: 480px) {
  .filters {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
  .filters .el-select {
    width: 100%;
    min-width: 0;
  }
  .filters .el-button {
    padding: 6px;
  }
  .date {
    display: block;
    color: var(--el-text-color-secondary);
  }
  th,
  td {
    padding: 6px 3px;
    font-size: 12px;
    white-space: normal;
    overflow-wrap: anywhere;
  }
  td:first-child {
    white-space: nowrap;
  }
  dl {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
</style>
