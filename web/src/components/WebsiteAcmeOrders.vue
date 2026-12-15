<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { ApiError } from '@/services/apiClient'
import { websiteCertificates, type AcmeOrder } from '@/services/websiteCertificates'

const props = defineProps<{ disabled: boolean; latestOrder?: string }>()
const emit = defineEmits<{ saving: [value: boolean]; saved: []; denied: [error: ApiError] }>()
const states = {
  Submitting: '提交结果待核实',
  ReceiptPending: '已收到订单地址，待核对',
  Closed: '本地已关闭',
  Ordered: '等待验证或签发',
  Queued: '等待后台验证',
  Verifying: '正在验证域名',
  VerificationFailed: '验证或签发未完成',
  Issued: '已签发，待保存',
  Stored: '已保存',
}
const visible = ref(false)
const busy = ref(false)
const items = ref<AcmeOrder[]>([])
const after = ref<string | null>(null)
const changing = ref<AcmeOrder | null>(null)
const closing = ref<AcmeOrder | null>(null)
const selected = ref<AcmeOrder | null>(null)
const name = ref('')
const status = ref('')
const unknown = ref(false)
let request: AbortController | null = null

function selectOrder(order: AcmeOrder) {
  changing.value = null
  closing.value = null
  selected.value = order
  name.value = order.domains[0]?.slice(0, 96) ?? ''
}
function close() {
  changing.value = null
  closing.value = null
  request?.abort()
  request = null
  visible.value = false
  selected.value = null
  items.value = []
  after.value = null
  status.value = ''
  unknown.value = false
  name.value = ''
  busy.value = false
}
onBeforeUnmount(close)

watch(
  () => props.latestOrder,
  (id) => {
    if (id && !busy.value && !selected.value && !props.disabled) void run()
  },
)

function canClose(order: AcmeOrder) {
  return !!order.closeAfterUtc && Date.parse(order.closeAfterUtc) <= Date.now()
}
async function act(order: AcmeOrder, action: 'verify' | 'review' | 'close') {
  if (
    props.disabled ||
    busy.value ||
    unknown.value ||
    (action === 'verify' && !['Ordered', 'VerificationFailed'].includes(order.state)) ||
    (action === 'review' && order.state !== 'ReceiptPending') ||
    (action === 'close' &&
      (closing.value !== order ||
        !canClose(order) ||
        !['Submitting', 'ReceiptPending'].includes(order.state)))
  )
    return
  const current = new AbortController()
  request = current
  busy.value = true
  emit('saving', true)
  closing.value = null
  status.value = {
    verify: '正在提交验证请求…',
    review: '正在核对原订单…',
    close: '正在关闭本地申请…',
  }[action]
  try {
    const result = await {
      verify: () => websiteCertificates.verifyOrder(order.id, current.signal),
      review: () => websiteCertificates.reviewOrder(order.id, current.signal),
      close: () => websiteCertificates.closeOrder(order, current.signal),
    }[action]()
    if (current.signal.aborted) return
    if (
      result.id !== order.id ||
      result.siteId !== order.siteId ||
      result.publishedVersion !== order.publishedVersion ||
      result.certificateId !== order.certificateId ||
      result.expectedCertificateVersion !== order.expectedCertificateVersion ||
      result.domains?.length !== order.domains.length ||
      result.domains.some((name, index) => name !== order.domains[index]) ||
      !{
        verify: ['Queued', 'Verifying', 'Issued', 'Stored'],
        review: ['Ordered', 'Queued', 'Verifying', 'Issued', 'Stored'],
        close: ['Closed'],
      }[action].includes(result.state)
    )
      throw new Error('ACME_ORDER_MISMATCH')
    Object.assign(order, result)
    status.value = ''
  } catch (error) {
    if (current.signal.aborted) return
    if (error instanceof ApiError && [401, 403].includes(error.status)) {
      emit('denied', error)
      return
    }
    status.value = {
      verify: '无法确认验证请求是否提交。请刷新订单。',
      review: '暂时无法核对原订单。请刷新订单，稍后再试。',
      close: '无法确认是否关闭。请刷新订单，检查当前状态和可关闭时间。',
    }[action]
    unknown.value = true
  } finally {
    if (!current.signal.aborted) {
      busy.value = false
      emit('saving', false)
    }
  }
}
async function changeRenewal(order: AcmeOrder) {
  if (
    props.disabled ||
    busy.value ||
    unknown.value ||
    changing.value !== order ||
    order.state !== 'Stored' ||
    !order.renewal
  )
    return
  const enabled = order.renewal.state !== 'Scheduled'
  const revision = order.renewal.revision
  const current = new AbortController()
  request = current
  busy.value = true
  emit('saving', true)
  status.value = ''
  try {
    const updated = await websiteCertificates.setRenewal(order, enabled, current.signal)
    if (current.signal.aborted) return
    if (
      updated.revision !== revision + 1 ||
      updated.state !== (enabled ? 'Scheduled' : 'Disabled') ||
      (enabled
        ? !updated.dueAtUtc || !Number.isFinite(Date.parse(updated.dueAtUtc))
        : updated.dueAtUtc !== null)
    )
      throw new Error('ACME_RENEWAL_MISMATCH')
    order.renewal = updated
    changing.value = null
    status.value = enabled ? '已开启自动续期。' : '已关闭自动续期。'
  } catch (error) {
    if (current.signal.aborted) return
    if (error instanceof ApiError && [401, 403].includes(error.status)) {
      emit('denied', error)
      return
    }
    unknown.value = true
    status.value =
      error instanceof ApiError && error.status === 409
        ? '请刷新订单，检查证书版本、网站域名和 HTTP 验证设置。'
        : '无法确认续期设置。请刷新订单后再试。'
  } finally {
    if (!current.signal.aborted) {
      busy.value = false
      emit('saving', false)
    }
  }
}

async function run(order?: AcmeOrder, more = false) {
  if (props.disabled || busy.value) return
  if (
    order &&
    (order.state !== 'Issued' || selected.value !== order || !name.value.trim() || unknown.value)
  )
    return
  const current = new AbortController()
  request = current
  status.value = ''
  visible.value = true
  busy.value = true
  if (order) emit('saving', true)
  try {
    if (order) {
      const result = await websiteCertificates.storeOrder(order, name.value.trim(), current.signal)
      if (current.signal.aborted) return
      const saved = result.certificate
      if (
        saved.origin !== 'Acme' ||
        saved.id !== order.certificateId ||
        saved.version !== order.expectedCertificateVersion + 1 ||
        saved.state !== 'Active'
      )
        throw new Error('ACME_RECEIPT_INVALID')
      order.state = 'Stored'
      selected.value = null
      name.value = ''
      status.value = '证书已保存。刷新订单可设置自动续期。要使用新证书，请重新发布网站。'
      emit('saved')
    } else {
      closing.value = null
      changing.value = null
      selected.value = null
      name.value = ''
      if (!more) {
        items.value = []
        after.value = null
      }
      const page = await websiteCertificates.orders(
        current.signal,
        more ? (after.value ?? undefined) : undefined,
      )
      if (current.signal.aborted) return
      if (
        !Array.isArray(page?.items) ||
        page.items.some(
          (item) =>
            !Object.prototype.hasOwnProperty.call(states, item.state) ||
            !Array.isArray(item.domains) ||
            !Number.isSafeInteger(item.expectedCertificateVersion) ||
            (item.renewal != null &&
              (item.state !== 'Stored' ||
                !Number.isSafeInteger(item.renewal.revision) ||
                item.renewal.revision < 0 ||
                !['Scheduled', 'Paused', 'Disabled'].includes(item.renewal.state) ||
                (item.renewal.state === 'Scheduled'
                  ? !item.renewal.dueAtUtc || !Number.isFinite(Date.parse(item.renewal.dueAtUtc))
                  : item.renewal.dueAtUtc !== null))),
        )
      )
        throw new Error('ACME_PAGE_INVALID')
      items.value = [...items.value, ...page.items]
      after.value = page.nextAfter
      if (unknown.value) emit('saved')
      unknown.value = false
      if (!items.value.length) status.value = '还没有签发订单。'
    }
  } catch (error) {
    if (current.signal.aborted) return
    if (error instanceof ApiError && [401, 403].includes(error.status)) {
      emit('denied', error)
      return
    }
    if (order) {
      unknown.value = true
      status.value =
        error instanceof ApiError && [400, 404, 409, 422].includes(error.status)
          ? '无法保存。请刷新订单，核对网站和证书版本。'
          : '暂时无法确认保存结果。请刷新订单，查看是否已保存。'
    } else status.value = '无法读取订单，请稍后刷新。'
  } finally {
    if (!current.signal.aborted) {
      busy.value = false
      if (order) emit('saving', false)
    }
  }
}
</script>
<template>
  <el-button v-if="!visible" :disabled="disabled" @click="run()">查看签发订单</el-button>
  <section v-else aria-label="ACME 签发订单">
    <h3>ACME 签发订单</h3>
    <el-button :disabled="busy || disabled" @click="run()">刷新订单</el-button>
    <el-button :disabled="busy" @click="close">收起订单</el-button>
    <p v-if="status" role="status">{{ status }}</p>
    <article v-for="order in items" :key="order.id">
      <strong>{{ order.domains.join('、') }}</strong> · {{ states[order.state] }}
      <p>
        {{ new Date(order.updatedAtUtc).toLocaleString() }} · 网站发布版本
        {{ order.publishedVersion }}
      </p>
      <details>
        <summary>查看编号</summary>
        <p>订单 {{ order.id }}</p>
        <p>网站 {{ order.siteId }}</p>
        <p>证书 {{ order.certificateId }}</p>
      </details>
      <template v-if="order.state === 'Submitting' || order.state === 'ReceiptPending'">
        <p v-if="order.state === 'Submitting'">未收到订单地址。请先刷新订单，不要重复申请。</p>
        <template v-else>
          <p>用原账户向签发机构查询这张订单，不会重新下单。</p>
          <el-button :disabled="disabled || busy || unknown" @click="act(order, 'review')"
            >核对原订单</el-button
          >
        </template>
        <p v-if="order.closeAfterUtc && !canClose(order)">
          如需放弃，请在 {{ new Date(order.closeAfterUtc).toLocaleString() }} 后刷新订单。
        </p>
        <template v-else-if="canClose(order)">
          <div v-if="closing === order">
            <p>关闭后将删除这次申请的私钥，无法继续签发。签发机构那边的订单不会被取消。</p>
            <el-button
              type="danger"
              :disabled="disabled || busy || unknown"
              @click="act(order, 'close')"
              >确认关闭并删除私钥</el-button
            >
            <el-button :disabled="busy" @click="closing = null">取消</el-button>
          </div>
          <el-button v-else :disabled="disabled || busy || unknown" @click="closing = order"
            >关闭本地申请</el-button
          >
        </template>
      </template>
      <p v-if="order.state === 'Queued' || order.state === 'Verifying'">
        可以关闭页面。点“刷新订单”查看结果。退出登录会中止验证。
      </p>
      <template v-if="order.state === 'Ordered' || order.state === 'VerificationFailed'">
        <p v-if="order.state === 'VerificationFailed'">
          请检查登录状态、网站配置和域名解析，再用这份订单重试。
        </p>
        <p>签发机构将通过 HTTP 80 端口访问这些域名。</p>
        <el-button :disabled="disabled || busy || unknown" @click="act(order, 'verify')"
          >验证域名并签发</el-button
        >
      </template>
      <template v-if="order.state === 'Stored' && order.renewal">
        <p v-if="order.renewal.state === 'Scheduled' && order.renewal.dueAtUtc">
          计划续期时间
          {{ new Date(order.renewal.dueAtUtc).toLocaleString() }}。续期后请重新发布网站。
        </p>
        <p v-else-if="order.renewal.state === 'Paused'">
          续期已暂停。请检查最新订单和网站的 HTTP 验证设置。
        </p>
        <div v-if="changing === order">
          <p v-if="order.renewal.state === 'Scheduled'">
            关闭后将停止自动续期。已提交给签发机构的申请无法撤回。
          </p>
          <p v-else>
            退出登录后，系统仍会用原账号和已接受的条款为 {{ order.domains.join('、') }} 续期。
            请保留网站的 HTTP 80 端口验证。新证书会替换证书库里的第
            {{ order.expectedCertificateVersion + 1 }} 版，网站仍使用原版本。
          </p>
          <el-button :disabled="disabled || busy || unknown" @click="changeRenewal(order)">{{
            order.renewal.state === 'Scheduled' ? '确认关闭续期' : '确认开启续期'
          }}</el-button>
          <el-button :disabled="busy" @click="changing = null">取消</el-button>
        </div>
        <el-button v-else :disabled="disabled || busy || unknown" @click="changing = order">{{
          order.renewal.state === 'Scheduled' ? '关闭自动续期' : '开启自动续期'
        }}</el-button>
      </template>
      <template v-if="order.state === 'Issued'">
        <div v-if="selected === order">
          <p v-if="order.expectedCertificateVersion">
            将替换证书 {{ order.certificateId }} 的第
            {{ order.expectedCertificateVersion }} 版。已发布的网站仍使用原版本。
          </p>
          <p v-else>将添加到证书库，不会自动发布到网站。</p>
          <el-input
            v-model="name"
            aria-label="订单证书名称"
            maxlength="96"
            :disabled="busy || disabled || unknown"
          />
          <el-button
            :disabled="busy || disabled || !name.trim() || unknown"
            type="primary"
            @click="run(order)"
            >确认保存证书</el-button
          >
          <el-button :disabled="busy" @click="selected = null">取消</el-button>
        </div>
        <el-button v-else :disabled="disabled || busy || unknown" @click="selectOrder(order)"
          >保存到证书库</el-button
        >
      </template>
    </article>
    <el-button v-if="after" :disabled="busy || disabled || unknown" @click="run(undefined, true)"
      >更多订单</el-button
    >
  </section>
</template>
<style scoped>
section {
  overflow-wrap: anywhere;
}
details {
  margin-bottom: 12px;
}
summary {
  cursor: pointer;
  color: var(--el-color-primary);
}
article {
  padding: 12px 0;
  border-bottom: 1px solid var(--el-border-color-lighter);
}
.el-input {
  margin: 0 0 12px;
}
</style>
