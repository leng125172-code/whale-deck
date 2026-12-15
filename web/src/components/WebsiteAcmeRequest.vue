<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { ElCheckboxGroup } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { websiteCertificates, type AcmeApplication } from '@/services/websiteCertificates'
import type { WebsiteDraft } from '@/services/websites'

const props = defineProps<{ site: WebsiteDraft; publishedVersion: number; disabled: boolean }>()
const emit = defineEmits<{ failure: [reason: unknown]; ordered: [id: string] }>()
const terms = ref<string | null>(null)
const ready = ref(false)
const approved = ref(false)
const names = ref<string[]>([])
const replace = ref(false)
const busy = ref(false)
const message = ref('')
const submitted = ref('')
watch(
  [names, replace],
  () => {
    approved.value = false
  },
  { deep: true, flush: 'sync' },
)
let controller: AbortController | null = null
onBeforeUnmount(() => controller?.abort())

function failure(error: unknown) {
  if (error instanceof ApiError && [401, 403].includes(error.status)) {
    emit('failure', error)
    return
  }
  if (!submitted.value) message.value = '无法查询条款。请检查主机网络和网站服务。'
  else {
    message.value =
      error instanceof ApiError && [400, 409, 422].includes(error.status)
        ? '申请未获确认。请核对已发布的域名、证书版本和已有订单。'
        : '暂时无法确认是否下单。请先查看签发订单，不要重复申请。'
    emit('ordered', submitted.value)
  }
}
async function directory() {
  if (props.disabled || busy.value || submitted.value) return
  const current = new AbortController()
  controller = current
  busy.value = true
  approved.value = false
  message.value = ''
  replace.value = false
  try {
    const result = await websiteCertificates.directory(current.signal)
    if (current.signal.aborted) return
    if (
      result.authority !== 'https://acme-v02.api.letsencrypt.org/directory' ||
      (result.terms !== null &&
        (typeof result.terms !== 'string' || new URL(result.terms).protocol !== 'https:'))
    )
      throw new Error('ACME_DIRECTORY_INVALID')
    terms.value = result.terms
    names.value = [...props.site.routing.hostnames]
    ready.value = true
  } catch (error) {
    if (!current.signal.aborted) failure(error)
  } finally {
    if (!current.signal.aborted) busy.value = false
  }
}
async function submit() {
  if (
    !ready.value ||
    !approved.value ||
    !names.value.length ||
    props.disabled ||
    busy.value ||
    submitted.value
  )
    return
  const current = new AbortController()
  controller = current
  const existing = replace.value ? props.site.tls : null
  const body: AcmeApplication = {
    siteId: props.site.siteId,
    publishedVersion: props.publishedVersion,
    certificateId: existing?.certificateId ?? createIdempotencyKey(),
    expectedVersion: existing?.certificateVersion ?? 0,
    acceptedTerms: terms.value,
    domains: [...names.value],
    confirmed: true,
  }
  const id = createIdempotencyKey()
  submitted.value = id
  busy.value = true
  message.value = '正在提交申请。'
  try {
    const result = await websiteCertificates.submitOrder(id, body, current.signal)
    if (current.signal.aborted) return
    if (
      result.id !== id ||
      result.siteId !== body.siteId ||
      result.publishedVersion !== body.publishedVersion ||
      result.certificateId !== body.certificateId ||
      result.expectedCertificateVersion !== body.expectedVersion ||
      !Array.isArray(result.domains) ||
      result.domains.length !== body.domains.length ||
      !body.domains.every((domain) => result.domains.includes(domain)) ||
      result.state !== 'Ordered'
    )
      throw new Error('ACME_ORDER_MISMATCH')
    message.value = '申请已提交。请在证书区的签发订单中继续验证域名。'
    emit('ordered', id)
  } catch (error) {
    if (!current.signal.aborted) failure(error)
  } finally {
    if (!current.signal.aborted) {
      busy.value = false
      ready.value = false
      approved.value = false
    }
  }
}
</script>
<template>
  <section aria-label="申请网站证书">
    <h3>申请网站证书</h3>
    <template v-if="!submitted">
      <el-button v-if="!ready" :disabled="disabled || busy" :loading="busy" @click="directory"
        >向 Let’s Encrypt 查询条款</el-button
      >
      <template v-else>
        <p>请选择已指向这台主机的域名。签发后，域名会出现在公开的证书透明度日志中。</p>
        <el-checkbox-group v-model="names" aria-label="申请域名" :disabled="disabled || busy">
          <el-checkbox v-for="host in site.routing.hostnames" :key="host" :value="host">{{
            host
          }}</el-checkbox>
        </el-checkbox-group>
        <el-checkbox v-if="site.tls" v-model="replace" :disabled="disabled || busy"
          >保存时替换已发布证书的第 {{ site.tls.certificateVersion }} 版</el-checkbox
        >
        <p v-if="terms">
          <a :href="terms" target="_blank" rel="noopener noreferrer">查看 Let’s Encrypt 服务条款</a>
        </p>
        <el-checkbox v-model="approved" :disabled="disabled || busy">{{
          terms ? '我同意服务条款，并确认有权为所选域名申请证书' : '我确认有权为所选域名申请证书'
        }}</el-checkbox>
        <div>
          <el-button
            type="primary"
            :disabled="disabled || busy || !approved || !names.length"
            @click="submit"
            >提交证书申请</el-button
          >
          <el-button :disabled="busy" @click="ready = false">取消</el-button>
        </div>
      </template>
    </template>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="submitted">申请编号 {{ submitted }}</p>
  </section>
</template>
<style scoped>
section {
  margin-block: 12px;
  overflow-wrap: anywhere;
}
a {
  color: var(--el-color-primary);
}
.el-checkbox {
  white-space: normal;
  height: auto;
  min-height: 32px;
  margin-block: 4px;
  max-width: 100%;
}
:deep(.el-checkbox__label) {
  white-space: normal;
  overflow-wrap: anywhere;
  min-width: 0;
}
</style>
