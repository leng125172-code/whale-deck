<script setup lang="ts">
import { computed, onBeforeUnmount, reactive, ref, watch } from 'vue'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import {
  websiteCertificates,
  type CertificateEntry,
  type CertificateResult,
} from '@/services/websiteCertificates'

const entries = ref<CertificateEntry[]>([])
const after = ref<string | null>(null)
const loading = ref(false)
const busy = ref(false)
const error = ref('')
const notice = ref('')
const editing = ref(false)
const deleting = ref<CertificateEntry | null>(null)
const details = ref<CertificateEntry | null>(null)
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
const locked = computed(() => busy.value || pending.value !== null || denied.value)
const valid = computed(
  () =>
    form.displayName.trim().length > 0 &&
    form.displayName.length <= 96 &&
    (form.version === 0 || confirmed.value) &&
    (form.mode === 'import'
      ? form.certificateChainPem.trim().length > 0 && form.privateKeyPem.trim().length > 0
      : form.names.trim().length > 0 && form.days >= 1 && form.days <= 825),
)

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
      busy.value = false
      loading.value = false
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
watch(
  () => [
    authSession.authenticated.value,
    authSession.user.value?.subject,
    authSession.user.value?.isAdministrator,
  ],
  () => {
    epoch++
    entries.value = []
    notice.value = ''
    error.value = ''
    details.value = null
    denied.value = false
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
      <p>签发者：{{ details.certificate.information.issuer }}</p>
      <p>
        算法：{{ details.certificate.information.keyAlgorithm }} ·
        {{ details.certificate.information.keyBits }} 位
      </p>
      <p>生效时间：{{ new Date(details.certificate.information.notBeforeUtc).toLocaleString() }}</p>
      <p>
        SHA-256：<code class="certificate-names">{{ details.certificate.information.sha256 }}</code>
      </p>
      <p>尚未验证客户端信任和证书吊销状态。</p>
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
