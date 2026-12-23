<script setup lang="ts">
import WebsiteAcmeOrders from './WebsiteAcmeOrders.vue'
import { computed, onBeforeUnmount, reactive, ref, watch } from 'vue'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import {
  websiteCertificates,
  type CertificateEntry,
  type CertificateExpiry,
  type CertificateResult,
  type CertificateInspection,
} from '@/services/websiteCertificates'

const props = defineProps<{ publicationRevision?: string; latestOrder?: string }>()
const expiry = ref<CertificateExpiry | null>(null)
const expiryError = ref(false)
const stages = { Expired: '已过期', Day: '24 小时内到期', Week: '7 天内到期', Month: '30 天内到期' }
let expiryController: AbortController | null = null

function clearExpiry() {
  expiryController?.abort()
  expiryController = null
  expiry.value = null
  expiryError.value = false
}
async function readExpiry(signal: AbortSignal) {
  try {
    return await websiteCertificates.expiry(signal)
  } catch (failure) {
    const transient =
      failure instanceof ApiError
        ? [502, 503, 504].includes(failure.status) && !failure.hasRetryAfter
        : failure instanceof TypeError ||
          (failure instanceof DOMException && failure.name === 'AbortError')
    if (signal.aborted || !transient) throw failure
    await new Promise((resolve) => window.setTimeout(resolve, 500))
    signal.throwIfAborted()
    return websiteCertificates.expiry(signal)
  }
}

async function checkExpiry() {
  clearExpiry()
  const request = new AbortController()
  expiryController = request
  try {
    const result = await readExpiry(request.signal)
    if (request.signal.aborted) return
    if (
      !Array.isArray(result?.items) ||
      result.items.some(
        (item) =>
          !Object.prototype.hasOwnProperty.call(stages, item.stage) ||
          !Array.isArray(item.publishedSites) ||
          !Number.isFinite(Date.parse(item.notAfterUtc)),
      )
    )
      throw new Error('WEBSITE_EXPIRY_INVALID')
    expiry.value = result
  } catch (failure) {
    if (request.signal.aborted) return
    if (failure instanceof ApiError && [401, 403].includes(failure.status))
      error.value = message(failure)
    else expiryError.value = true
  }
}
watch(
  () => props.publicationRevision,
  () => {
    if (!denied.value && !loading.value && authSession.user.value?.isAdministrator)
      void checkExpiry()
  },
)

const entries = ref<CertificateEntry[]>([])
const after = ref<string | null>(null)
const loading = ref(false)
const busy = ref(false)
const error = ref('')
const notice = ref('')
const editing = ref(false)
const deleting = ref<CertificateEntry | null>(null)
const details = ref<CertificateEntry | null>(null)
const inspection = ref<CertificateInspection | null>(null)
const checking = ref(false)
const confirmOnline = ref(false)
const inspectionError = ref('')
let inspectionSequence = 0
let inspectionController: AbortController | null = null
const denied = ref(false)
const confirmed = ref(false)
const pending = ref<string | null>(null)
const pendingKind = ref<'save' | 'delete'>('save')
const retryAllowed = ref(false)
let epoch = 0
const form = reactive({
  id: '',
  version: 0,
  displayName: '',
  mode: 'self-signed' as 'import' | 'self-signed',
  names: '',
  algorithm: 'EcdsaP256',
  days: 30,
  certificateChainPem: '',
  privateKeyPem: '',
})
const storingOrder = ref(false)
function orderDenied(failure: ApiError) {
  error.value = message(failure)
}
const locked = computed(
  () => storingOrder.value || busy.value || pending.value !== null || denied.value,
)
const valid = computed(
  () =>
    form.displayName.trim().length > 0 &&
    form.displayName.length <= 96 &&
    (form.version === 0 || confirmed.value) &&
    (form.mode === 'import'
      ? form.certificateChainPem.trim().length > 0 && form.privateKeyPem.trim().length > 0
      : form.names.trim().length > 0 && form.days >= 1 && form.days <= 825),
)
const revocationText = computed(() => {
  switch (inspection.value?.report.revocationStatus) {
    case 'GoodFromCache':
      return '本地缓存显示未撤销'
    case 'Revoked':
      return '已撤销'
    case 'NotChecked':
      return '本次未检查'
    default:
      return '未知，本地缓存不足'
  }
})

function clearInspection() {
  confirmOnline.value = false
  inspectionSequence++
  inspectionController?.abort()
  inspectionController = null
  inspection.value = null
  inspectionError.value = ''
  checking.value = false
}
async function inspect(online = false) {
  if (online && !confirmOnline.value) return
  if (!details.value || locked.value || loading.value || checking.value) return
  clearInspection()
  const selected = details.value.certificate
  const current = epoch
  const sequence = inspectionSequence
  const controller = new AbortController()
  inspectionController = controller
  checking.value = true
  try {
    const result = await (online ? websiteCertificates.inspectOnline : websiteCertificates.inspect)(
      selected.id,
      selected.version,
      controller.signal,
    )
    if (current !== epoch || sequence !== inspectionSequence) return
    if (
      result.certificateId !== selected.id ||
      result.certificateVersion !== selected.version ||
      result.report.leafSha256 !== selected.information.sha256
    )
      throw new Error('CERTIFICATE_INSPECTION_BINDING_MISMATCH')
    inspection.value = result
  } catch (failure) {
    if (current !== epoch || sequence !== inspectionSequence) return
    if (failure instanceof ApiError && [401, 403].includes(failure.status)) {
      error.value = message(failure)
    } else if (failure instanceof ApiError && [404, 409].includes(failure.status)) {
      details.value = null
      error.value = '证书已变化或已删除，请刷新列表后重试。'
    } else inspectionError.value = '检查未完成，请稍后重试。'
  } finally {
    if (current === epoch && sequence === inspectionSequence) {
      checking.value = false
      inspectionController = null
    }
  }
}

function clearForm() {
  editing.value = false
  deleting.value = null
  confirmed.value = false
  Object.assign(form, {
    id: '',
    version: 0,
    displayName: '',
    mode: 'self-signed',
    names: '',
    algorithm: 'EcdsaP256',
    days: 30,
    certificateChainPem: '',
    privateKeyPem: '',
  })
}
function message(failure: unknown) {
  if (failure instanceof ApiError) {
    if (failure.status === 401 || failure.status === 403) {
      epoch++
      clearExpiry()
      clearInspection()
      busy.value = false
      loading.value = false
      storingOrder.value = false
      denied.value = true
      entries.value = []
      after.value = null
      details.value = null
      pending.value = null
      clearForm()
      return '登录或管理权限已失效，请重新登录后核对。'
    }
    if (failure.status === 409) return '证书或操作记录已变化，请刷新列表后核对。'
    if (failure.status === 413) return '证书内容过大，请减少证书链或检查文件。'
    if (failure.status === 400 || failure.status === 422)
      return '无法保存证书，请检查名称、证书、私钥和用途。'
  }
  return '证书服务暂不可用，请稍后再查。'
}
async function load(more = false) {
  if (loading.value) return
  const current = epoch
  details.value = null
  clearInspection()
  clearExpiry()
  loading.value = true
  error.value = ''
  try {
    const result = await websiteCertificates.list(more ? (after.value ?? undefined) : undefined)
    if (current !== epoch) return
    denied.value = false
    entries.value = more
      ? [
          ...new Map(
            [...entries.value, ...result.items].map((item) => [item.certificate.id, item]),
          ).values(),
        ]
      : result.items
    after.value = result.nextAfter
    void checkExpiry()
    details.value = null
  } catch (failure) {
    if (current === epoch) error.value = message(failure)
  } finally {
    if (current === epoch) loading.value = false
  }
}
function edit(entry?: CertificateEntry) {
  if (locked.value) return
  clearForm()
  details.value = null
  const certificate = entry?.certificate
  Object.assign(form, {
    id: certificate?.id ?? createIdempotencyKey(),
    version: certificate?.version ?? 0,
    displayName: certificate?.displayName ?? '',
    names: certificate
      ? [...certificate.information.dnsNames, ...certificate.information.ipAddresses].join('\n')
      : '',
  })
  editing.value = true
  notice.value = ''
  error.value = ''
}
function beginDelete(entry: CertificateEntry) {
  details.value = null
  deleting.value = entry
  confirmed.value = false
}
function cancelDelete() {
  deleting.value = null
  confirmed.value = false
}
async function mutate(
  action: (key: string) => Promise<CertificateResult>,
  key = createIdempotencyKey(),
) {
  const current = epoch
  details.value = null
  clearInspection()
  busy.value = true
  retryAllowed.value = false
  error.value = ''
  notice.value = ''
  try {
    const result = await action(key)
    if (current !== epoch) return
    pending.value = null
    clearForm()
    notice.value =
      result.certificate.state === 'Deleted'
        ? '证书已删除，保存的私钥已移除。'
        : '证书已保存。网站的访问方式未修改。'
    await load()
  } catch (failure) {
    if (current !== epoch) return
    error.value = message(failure)
    if (!(failure instanceof ApiError) || failure.status >= 500) pending.value = key
  } finally {
    if (current === epoch) busy.value = false
  }
}
async function save() {
  if (locked.value || !valid.value) return
  const { id, mode, displayName, version } = form
  const body =
    mode === 'import'
      ? {
          displayName,
          expectedVersion: version,
          certificateChainPem: form.certificateChainPem,
          privateKeyPem: form.privateKeyPem,
        }
      : {
          displayName,
          expectedVersion: version,
          names: form.names.split(/\s+/).filter(Boolean),
          algorithm: form.algorithm,
          days: form.days,
        }
  form.privateKeyPem = ''
  pendingKind.value = 'save'
  await mutate((key) => websiteCertificates.save(id, key, mode, body))
}
async function remove() {
  if (locked.value || !confirmed.value || !deleting.value) return
  const { id, version } = deleting.value.certificate
  pendingKind.value = 'delete'
  await mutate((key) => websiteCertificates.remove(id, key, version))
}
async function resolve() {
  if (busy.value || !pending.value) return
  const current = epoch
  busy.value = true
  try {
    await websiteCertificates.receipt(pending.value)
    if (current !== epoch) return
    pending.value = null
    clearForm()
    error.value = ''
    notice.value = '已找到这次操作的记录，列表已重新加载。'
    await load()
  } catch (failure) {
    if (current === epoch && failure instanceof ApiError && failure.status === 404)
      retryAllowed.value = true
    if (current === epoch)
      error.value =
        failure instanceof ApiError && failure.status === 404
          ? '暂未查到这次操作，请稍后再查。页面不会自动重新提交。'
          : message(failure)
  } finally {
    if (current === epoch) busy.value = false
  }
}
async function retry() {
  if (!pending.value || !retryAllowed.value || busy.value || denied.value) return
  const key = pending.value
  if (pendingKind.value === 'delete' && deleting.value) {
    const { id, version } = deleting.value.certificate
    await mutate((value) => websiteCertificates.remove(id, value, version), key)
  } else if (pendingKind.value === 'save') {
    if (form.mode === 'import' && !form.privateKeyPem.trim()) return
    const { id, mode, displayName, version } = form
    const body =
      mode === 'import'
        ? {
            displayName,
            expectedVersion: version,
            certificateChainPem: form.certificateChainPem,
            privateKeyPem: form.privateKeyPem,
          }
        : {
            displayName,
            expectedVersion: version,
            names: form.names.split(/\s+/).filter(Boolean),
            algorithm: form.algorithm,
            days: form.days,
          }
    form.privateKeyPem = ''
    await mutate((value) => websiteCertificates.save(id, value, mode, body), key)
  }
}
watch(() => details.value?.certificate, clearInspection, { flush: 'sync' })
watch(
  () => [
    authSession.authenticated.value,
    authSession.user.value?.subject,
    authSession.user.value?.isAdministrator,
  ],
  () => {
    epoch++
    clearExpiry()
    clearInspection()
    entries.value = []
    notice.value = ''
    error.value = ''
    details.value = null
    denied.value = false
    storingOrder.value = false
    after.value = null
    pending.value = null
    retryAllowed.value = false
    busy.value = false
    loading.value = false
    clearForm()
    if (authSession.authenticated.value && authSession.user.value?.isAdministrator) void load()
  },
  { immediate: true, flush: 'sync' },
)
watch(
  () => form.mode,
  () => {
    form.privateKeyPem = ''
  },
)
onBeforeUnmount(() => {
  epoch++
  clearExpiry()
  clearInspection()
  details.value = null
  clearForm()
})
</script>

<template>
  <section class="panel certificate-panel" aria-label="网站证书">
    <h2>证书</h2>
    <p>保存和检查本人的网站证书。保存后不会修改网站的访问方式。</p>
    <div class="certificate-actions">
      <el-button :disabled="loading || busy" @click="load()">刷新证书</el-button>
      <el-button :disabled="locked || editing" @click="edit()">添加证书</el-button>
    </div>
    <WebsiteAcmeOrders
      v-if="!denied && authSession.authenticated.value && authSession.user.value?.isAdministrator"
      :key="authSession.user.value.subject"
      :latest-order="props.latestOrder"
      :disabled="busy || loading || editing || !!deleting || !!pending"
      @saving="storingOrder = $event"
      @saved="load()"
      @denied="orderDenied"
    />
    <p v-if="expiryError" role="status">暂时无法查询证书到期时间。请刷新证书列表再试。</p>
    <section v-if="expiry?.items.length" class="expiry" aria-label="证书到期提醒">
      <h3>证书到期提醒（{{ expiry.items.length }}）</h3>
      <p>换证后，请重新发布使用旧证书的网站。</p>
      <ul>
        <li v-for="item in expiry.items" :key="`${item.certificateId}:${item.version}`">
          <el-tag :type="item.stage === 'Expired' || item.stage === 'Day' ? 'danger' : 'warning'">{{
            stages[item.stage]
          }}</el-tag>
          <strong>{{ item.displayName }} · v{{ item.version }}</strong>
          <time :datetime="item.notAfterUtc">{{
            new Date(item.notAfterUtc).toLocaleString()
          }}</time>
          <p v-if="item.publishedSites.length">
            {{ item.isCurrent ? '已发布网站' : '仍使用旧版的网站' }}：{{
              item.publishedSites.map((site) => site.displayName).join('、')
            }}
          </p>
          <p v-else>没有已发布的网站使用此版本。</p>
        </li>
      </ul>
    </section>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="notice" role="status">{{ notice }}</p>
    <div v-if="pending" role="status">
      <p>未能确认操作结果。请先核对，避免重复保存或删除。</p>
      <el-button :loading="busy" @click="resolve">核对证书操作结果</el-button>
      <template v-if="retryAllowed">
        <p>可以重试这次操作，页面会避免重复保存。导入证书时请重新输入原私钥。</p>
        <el-button
          :disabled="
            busy ||
            denied ||
            (pendingKind === 'save' && form.mode === 'import' && !form.privateKeyPem.trim())
          "
          @click="retry"
          >重试同一次证书操作</el-button
        >
      </template>
    </div>
    <div class="certificate-cards" role="list" aria-label="已保存证书">
      <article v-for="entry in entries" :key="entry.certificate.id" role="listitem">
        <h3>{{ entry.certificate.displayName }}</h3>
        <p class="certificate-names">
          {{
            [
              ...entry.certificate.information.dnsNames,
              ...entry.certificate.information.ipAddresses,
            ].join('、')
          }}
        </p>
        <p>到期：{{ new Date(entry.certificate.information.notAfterUtc).toLocaleString() }}</p>
        <p>{{ entry.keyState === 'stored' ? '密钥已保存' : '密钥不可用' }}</p>
        <div class="certificate-actions">
          <el-button :disabled="locked" @click="details = entry">查看证书</el-button>
          <el-button :disabled="locked || editing" @click="edit(entry)">替换证书</el-button>
          <el-button :disabled="locked || editing" @click="beginDelete(entry)">删除</el-button>
        </div>
      </article>
    </div>
    <el-table
      class="certificate-table"
      :data="entries"
      row-key="certificate.id"
      aria-label="已保存证书"
    >
      <el-table-column label="名称" min-width="140"
        ><template #default="{ row }">{{ row.certificate.displayName }}</template></el-table-column
      >
      <el-table-column label="域名或 IP" min-width="180"
        ><template #default="{ row }"
          ><span class="certificate-names">{{
            [
              ...row.certificate.information.dnsNames,
              ...row.certificate.information.ipAddresses,
            ].join('、')
          }}</span></template
        ></el-table-column
      >
      <el-table-column label="到期时间" min-width="160"
        ><template #default="{ row }">{{
          new Date(row.certificate.information.notAfterUtc).toLocaleString()
        }}</template></el-table-column
      >
      <el-table-column label="密钥" width="110"
        ><template #default="{ row }">{{
          row.keyState === 'stored' ? '已保存' : '密钥不可用'
        }}</template></el-table-column
      >
      <el-table-column label="操作" min-width="250"
        ><template #default="{ row }">
          <el-button :disabled="locked" @click="details = row">查看证书</el-button>
          <el-button :disabled="locked || editing" @click="edit(row)">替换证书</el-button>
          <el-button :disabled="locked || editing" @click="beginDelete(row)">删除</el-button>
        </template></el-table-column
      >
    </el-table>
    <el-button v-if="after" :disabled="loading || busy" @click="load(true)">加载更多证书</el-button>
    <section v-if="details" aria-label="网站证书详情">
      <h3>{{ details.certificate.displayName }}</h3>
      <p v-if="details.certificate.origin === 'Acme'">来源：ACME 签发</p>
      <p>签发者：{{ details.certificate.information.issuer }}</p>
      <p>
        算法：{{ details.certificate.information.keyAlgorithm }} ·
        {{ details.certificate.information.keyBits }} 位
      </p>
      <p>生效时间：{{ new Date(details.certificate.information.notBeforeUtc).toLocaleString() }}</p>
      <p>
        SHA-256：<code class="certificate-names">{{ details.certificate.information.sha256 }}</code>
      </p>
      <p>尚未验证客户端信任。本机检查使用面板服务的信任库。</p>
      <el-button :loading="checking" :disabled="locked || loading" @click="inspect()"
        >检查本机信任</el-button
      >
      <el-button :disabled="checking || locked || loading" @click="confirmOnline = true"
        >联网检查吊销状态</el-button
      >
      <div v-if="confirmOnline">
        <p>面板将从受信任证书链中列出的地址下载吊销列表。签发机构可能会记录面板的出口 IP。</p>
        <p>
          如果证书或签发链已撤销，面板会记录证书指纹，阻止你用它再次发布。已运行的网站不会自动停机。
        </p>
        <el-button @click="confirmOnline = false">取消</el-button>
        <el-button type="primary" @click="inspect(true)">确认联网检查</el-button>
      </div>
      <p v-if="inspectionError" role="alert">{{ inspectionError }}</p>
      <section v-if="inspection" aria-label="本机证书检查结果" aria-live="polite">
        <p>检查版本：v{{ inspection.certificateVersion }}</p>
        <p>检查时间：{{ new Date(inspection.report.checkedAtUtc).toLocaleString() }}</p>
        <p>
          本机签发链：{{ inspection.report.systemChainTrusted ? '受信任' : '不受信任或链无效' }}
        </p>
        <template v-if="inspection.onlineStatus">
          <p :role="inspection.onlineStatus === 'Revoked' ? 'alert' : undefined">
            吊销状态：{{
              inspection.onlineStatus === 'Revoked'
                ? '已撤销'
                : inspection.onlineStatus === 'NotListed'
                  ? '各级吊销列表均未列出这张证书及其上级证书（不含根证书）'
                  : '未知，未能核实整条证书链'
            }}
          </p>
          <p v-if="inspection.onlineStatus === 'Revoked'">
            已禁止使用这张证书发布。请更换证书并重新发布网站。
          </p>
          <p>未核对网站域名。</p>
        </template>
        <template v-else>
          <p :role="inspection.report.revocationStatus === 'Revoked' ? 'alert' : undefined">
            吊销状态：{{ revocationText }}
          </p>
          <p>本次只读取本地吊销缓存，没有联网检查，也未核对网站域名。</p>
        </template>
        <details
          v-if="inspection.report.trustErrors.length || inspection.report.revocationErrors.length"
        >
          <summary>查看检查详情</summary>
          <p v-if="inspection.report.trustErrors.length">
            签发链：<code class="certificate-names">{{
              inspection.report.trustErrors.join('、')
            }}</code>
          </p>
          <p v-if="inspection.report.revocationErrors.length">
            吊销缓存：<code class="certificate-names">{{
              inspection.report.revocationErrors.join('、')
            }}</code>
          </p>
        </details>
      </section>
      <el-button @click="details = null">关闭证书详情</el-button>
    </section>
    <section v-if="editing" aria-label="保存网站证书">
      <h3>{{ form.version ? '替换证书' : '添加证书' }}</h3>
      <el-form label-position="top" @submit.prevent="save">
        <el-form-item label="证书名称"
          ><el-input v-model="form.displayName" maxlength="96" :disabled="locked"
        /></el-form-item>
        <el-form-item label="证书来源"
          ><el-radio-group v-model="form.mode" :disabled="locked">
            <el-radio-button value="self-signed">生成自签名证书</el-radio-button
            ><el-radio-button value="import">导入 PEM</el-radio-button>
          </el-radio-group></el-form-item
        >
        <template v-if="form.mode === 'self-signed'">
          <p>自签名证书通常会触发浏览器警告。请按实际使用的域名或 IP 生成。</p>
          <el-form-item label="证书域名或 IP（每行一个）"
            ><el-input
              v-model="form.names"
              type="textarea"
              :rows="3"
              :maxlength="25600"
              :disabled="locked"
          /></el-form-item>
          <el-form-item label="密钥算法"
            ><el-select v-model="form.algorithm" :disabled="locked"
              ><el-option
                v-for="algorithm in [
                  { value: 'EcdsaP256', label: 'ECDSA P-256' },
                  { value: 'EcdsaP384', label: 'ECDSA P-384' },
                  { value: 'Rsa2048', label: 'RSA 2048' },
                  { value: 'Rsa3072', label: 'RSA 3072' },
                ]"
                :key="algorithm.value"
                :label="algorithm.label"
                :value="algorithm.value" /></el-select
          ></el-form-item>
          <el-form-item label="有效天数"
            ><el-input-number v-model="form.days" :min="1" :max="825" :disabled="locked"
          /></el-form-item>
        </template>
        <template v-else>
          <p>先粘贴网站证书，再按顺序附上中间证书。导入成功不代表客户端信任此证书。</p>
          <el-form-item label="PEM 证书链"
            ><el-input
              v-model="form.certificateChainPem"
              type="textarea"
              :rows="5"
              :maxlength="1048576"
              spellcheck="false"
              :disabled="locked"
          /></el-form-item>
          <el-form-item label="PEM 私钥"
            ><el-input
              v-model="form.privateKeyPem"
              type="textarea"
              :rows="4"
              :maxlength="16384"
              autocomplete="off"
              spellcheck="false"
              :disabled="busy || denied || (pending !== null && !retryAllowed)"
          /></el-form-item>
          <p>私钥不会回显，提交后会清空输入框。请使用未加密的 PEM 私钥。</p>
        </template>
        <el-checkbox v-if="form.version" v-model="confirmed" :disabled="locked"
          >我确认替换当前保存的证书。</el-checkbox
        >
      </el-form>
      <div class="certificate-actions">
        <el-button type="primary" :disabled="locked || !valid" @click="save">保存证书</el-button
        ><el-button :disabled="locked" @click="clearForm">关闭证书表单</el-button>
      </div>
    </section>
    <section v-if="deleting" aria-label="删除网站证书">
      <p>删除“{{ deleting.certificate.displayName }}”后，保存的私钥会被移除。</p>
      <el-checkbox v-model="confirmed" :disabled="locked">我确认删除这张证书。</el-checkbox>
      <div class="certificate-actions">
        <el-button type="danger" :disabled="locked || !confirmed" @click="remove"
          >确认删除证书</el-button
        ><el-button :disabled="locked" @click="cancelDelete">取消删除证书</el-button>
      </div>
    </section>
  </section>
</template>

<style scoped>
.certificate-panel {
  display: grid;
  gap: 16px;
  min-width: 0;
}
.certificate-panel section {
  display: grid;
  gap: 8px;
  min-width: 0;
}
.certificate-panel h2,
.certificate-panel h3,
.certificate-panel p {
  margin: 0;
  line-height: 1.6;
}
.certificate-panel section > .el-button {
  justify-self: start;
}
.expiry ul {
  list-style: none;
  margin: 0;
  padding: 0;
  max-height: 18rem;
  overflow: auto;
}
.expiry li {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 12px;
  align-items: center;
  padding: 10px 0;
  overflow-wrap: anywhere;
  border-top: 1px solid var(--el-border-color-lighter);
}
.expiry li p {
  flex-basis: 100%;
  color: var(--el-text-color-secondary);
}
.certificate-names {
  overflow-wrap: anywhere;
}
.certificate-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.certificate-actions .el-button + .el-button {
  margin-left: 0;
}
.certificate-cards {
  display: none;
}
@media (max-width: 600px) {
  .certificate-table {
    display: none;
  }
  .certificate-cards {
    display: grid;
    gap: 12px;
  }
  .certificate-cards article {
    display: grid;
    gap: 8px;
    padding: 12px;
    min-width: 0;
    border: 1px solid var(--el-border-color);
    border-radius: var(--el-border-radius-base);
  }
}
</style>
