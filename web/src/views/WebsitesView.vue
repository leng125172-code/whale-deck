<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, reactive, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage, ElCheckboxGroup, ElRadio } from 'element-plus'
import { ApiError, apiRequest, createIdempotencyKey } from '@/services/apiClient'
import { readMigration, rememberArchive, type WebsiteArchive } from '@/services/websiteMigration'
import { authSession } from '@/services/authSession'
import { rememberFileBrowserLocation } from '@/services/fileBrowserLocation'
import type { FileRoot } from '@/services/fileManagement'
import WebsiteTlsEditor from '@/components/WebsiteTlsEditor.vue'
import WebsiteTlsSummary from '@/components/WebsiteTlsSummary.vue'
import WebsiteAvailabilityPanel from '@/components/WebsiteAvailabilityPanel.vue'
import WebsiteHomepageCheck from '@/components/WebsiteHomepageCheck.vue'
import WebsiteTrafficPanel from '@/components/WebsiteTrafficPanel.vue'
import WebsiteContentPanel from '@/components/WebsiteContentPanel.vue'
import WebsiteAcmeRequest from '@/components/WebsiteAcmeRequest.vue'
import WebsiteCertificatesPanel from '@/components/WebsiteCertificatesPanel.vue'
import {
  serializeRoutingCopy,
  routingCopyLimit,
  type RoutingCopy,
} from '@/services/websiteRoutingCopy'
import { createWebsiteCenter } from '@/services/websiteCenter'
import {
  redirectSummary,
  transferSummary,
  type WebsiteHttpsRedirect,
  websiteListenerLabel,
  websitePublicationLabel,
  type WebsiteDraft,
  type WebsiteTlsChange,
} from '@/services/websites'

const router = useRouter()
const center = createWebsiteCenter()
const {
  runtime,
  runtimeError,
  runtimeTraceId,
  items,
  nextAfter,
  selected,
  publication,
  approval,
  approvalDraft,
  registration,
  checked,
  busy,
  loading,
  error,
  traceId,
  notice,
  administrator,
  canWrite: centerCanWrite,
  expired,
  canConfirm,
  approvalTlsMatches,
  approvalRedirectMatches,
  approvalLimitsMatch,
  previewUncertain,
} = center
const latestOrder = ref('')
const editing = ref(false)
const contentLocked = ref(false)
const canWrite = computed(() => centerCanWrite.value && !contentLocked.value)
const editor = reactive({
  siteId: '',
  displayName: '',
  expectedVersion: 0,
  hostnames: '',
  isDefault: false,
  allowHttp01: false,
  maxRequests: '0',
  downloadRate: '0',
  hadLimits: false,
  hadRedirect: false,
  redirect: { hostname: '', port: 0, statusCode: 0 } as WebsiteHttpsRedirect,
  listeners: [] as string[],
  tls: null as WebsiteTlsChange | null,
})
const copySummary = ref<HTMLElement>()
const copyInput = ref<HTMLInputElement>()
const copyError = ref('')
const imported = ref<RoutingCopy | null>(null)
const readingCopy = ref(false)
const importedArchive = ref<WebsiteArchive | null>(null)
let copyEpoch = 0
function clearCopy() {
  copyEpoch++
  readingCopy.value = false
  imported.value = null
  importedArchive.value = null
  copyError.value = ''
  if (copyInput.value) copyInput.value.value = ''
}
function exportRouting() {
  if (!administrator.value || busy.value || loading.value || !selected.value) return
  copyError.value = ''
  try {
    const draft = selected.value.draft
    const file = new Blob([serializeRoutingCopy(draft)], { type: 'application/json' })
    const url = URL.createObjectURL(file)
    try {
      const link = document.createElement('a')
      link.href = url
      link.download = 'website-routing-v' + draft.version + '.json'
      link.click()
    } finally {
      setTimeout(() => URL.revokeObjectURL(url), 30000)
    }
  } catch {
    copyError.value = '无法导出当前草稿，请刷新网站详情后重试。'
  }
}
async function importRouting(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || !canWrite.value || editing.value || readingCopy.value) return
  const epoch = ++copyEpoch
  readingCopy.value = true
  copyError.value = ''
  try {
    if (file.size > routingCopyLimit) {
      copyError.value = '路由文件不能超过 64 KiB。'
      return
    }
    const bytes = await file.arrayBuffer()
    if (copyEpoch !== epoch || !canWrite.value || editing.value) return
    const { routing: data, archive } = readMigration(
      new TextDecoder('utf-8', { fatal: true }).decode(bytes),
    )
    if (
      (data.listeners.some((l) => l.tls) && !tlsSupported.value) ||
      (data.httpsRedirect && !redirectSupported.value) ||
      (data.transferLimits && !limitsSupported.value)
    ) {
      copyError.value = '本机缺少原站点使用的 HTTPS、跳转或限速功能，请先检查网站运行环境。'
      return
    }
    edit()
    imported.value = data
    importedArchive.value = archive
    editor.displayName = data.displayName
    editor.hostnames = data.hostnames.join('\n')
    editor.maxRequests = String(data.transferLimits?.maxConcurrentRequests ?? 0)
    editor.downloadRate = String(data.transferLimits?.downloadKiBPerSecond ?? 0)
    editor.hadLimits = !!data.transferLimits
    editor.listeners = []
    if (data.httpsRedirect) editor.redirect = { ...data.httpsRedirect }
    await nextTick()
    copySummary.value?.focus({ preventScroll: true })
    copySummary.value?.scrollIntoView({ block: 'start' })
  } catch {
    if (epoch === copyEpoch) copyError.value = '无法读取路由文件，请选择原始路由文件或迁移清单。'
  } finally {
    if (epoch === copyEpoch) readingCopy.value = false
  }
}
const editorTlsValid = ref(false)
const redirectSupported = computed(() => runtime.value?.supportsHttpsRedirect === true)
const redirectReady = computed(
  () =>
    redirectSupported.value ||
    (!selected.value?.draft.routing.httpsRedirect &&
      !selected.value?.publishedDraft?.routing.httpsRedirect),
)
const limitsSupported = computed(() => runtime.value?.supportsTransferLimits === true)
const limitsReady = computed(
  () =>
    limitsSupported.value ||
    (!selected.value?.draft.routing.transferLimits &&
      !selected.value?.publishedDraft?.routing.transferLimits),
)
const requestsValid = computed(
  () => /^\d{1,5}$/.test(editor.maxRequests) && Number(editor.maxRequests) <= 65535,
)
const rateValid = computed(
  () => /^\d{1,7}$/.test(editor.downloadRate) && Number(editor.downloadRate) <= 1048576,
)
const tlsSupported = computed(() => runtime.value?.supportsTls === true)
const tlsReady = computed(
  () => tlsSupported.value || (!selected.value?.draft.tls && !selected.value?.publishedDraft?.tls),
)
const { saveNeedsQuery, saveNotFound } = center
const contentError = ref('')
const deleteConfirmed = ref(false)
let contentGeneration = 0
const contentBusy = ref(false)
const contentPath = computed(() =>
  selected.value ? `${selected.value.draft.siteId.replace(/-/g, '')}/public` : '',
)
const allocated = computed(() => runtime.value?.allocation ?? [])
const editorListeners = computed(() =>
  allocated.value.filter((listener) => editor.listeners.includes(websiteListenerLabel(listener))),
)
const editorDomains = computed(() => editor.hostnames.split(/\s+/).filter(Boolean))
const redirectNames = computed(() =>
  Array.from(
    new Set(
      editorDomains.value
        .map((name) => {
          try {
            if (/[/\\?#@%]/.test(name)) return ''
            const host = name.includes(':') && !name.startsWith('[') ? '[' + name + ']' : name
            return new URL('https://' + host).hostname.replace(/\.$/, '')
          } catch {
            return ''
          }
        })
        .filter(Boolean),
    ),
  ),
)
const plainListeners = computed(() =>
  editorListeners.value.filter(
    (listener) =>
      !editor.tls?.listeners.some(
        (tls) => websiteListenerLabel(tls) === websiteListenerLabel(listener),
      ),
  ),
)
const redirectPorts = computed(() =>
  Array.from(
    new Set(
      (editor.tls?.listeners ?? [])
        .map((listener) => listener.port)
        .filter((port) => !plainListeners.value.some((listener) => listener.port === port)),
    ),
  ),
)
const redirectValid = computed(
  () =>
    !editor.redirect.statusCode ||
    (redirectSupported.value &&
      plainListeners.value.length > 0 &&
      redirectPorts.value.includes(editor.redirect.port) &&
      redirectNames.value.includes(editor.redirect.hostname)),
)
function changeRedirect(enabled: boolean | string | number) {
  editor.redirect =
    enabled === true
      ? {
          hostname: redirectNames.value[0] ?? '',
          port: redirectPorts.value[0] ?? 0,
          statusCode: 307,
        }
      : { hostname: '', port: 0, statusCode: 0 }
}
const canEnableHttp01 = computed(
  () =>
    tlsSupported.value &&
    editorListeners.value.some(
      ({ address, port }) =>
        port === 80 &&
        address !== '::1' &&
        !address.startsWith('127.') &&
        !editor.tls?.listeners.some((tls) => tls.address === address && tls.port === port),
    ),
)
const http01NamesValid = computed(
  () =>
    editorDomains.value.length > 0 &&
    editorDomains.value.length <= 16 &&
    editorDomains.value.every(
      (name) => name.includes('.') && !name.includes('*') && !/^[\d.]+$/.test(name),
    ),
)
const importedTlsReady = computed(() => {
  const source = imported.value?.listeners
  if (!source?.some((l) => l.tls)) return true
  return (
    !!editor.tls?.listeners.length && (source.some((l) => !l.tls) || !plainListeners.value.length)
  )
})
const editorValid = computed(
  () =>
    importedTlsReady.value &&
    editor.listeners.length === editorListeners.value.length &&
    requestsValid.value &&
    rateValid.value &&
    redirectValid.value &&
    editor.displayName.trim().length > 0 &&
    editor.displayName.length <= 96 &&
    editor.listeners.length > 0 &&
    editor.listeners.length <= 16 &&
    (editor.isDefault || editor.hostnames.trim().length > 0) &&
    editorDomains.value.length <= 32 &&
    (!editor.allowHttp01 || (canEnableHttp01.value && http01NamesValid.value)) &&
    (!editor.tls ||
      (tlsSupported.value &&
        editorTlsValid.value &&
        !!editor.tls.certificateId &&
        editor.tls.certificateVersion > 0 &&
        editor.hostnames.trim().length > 0)),
)
watch(
  () => [
    authSession.authenticated.value,
    authSession.user.value?.subject,
    authSession.user.value?.isAdministrator,
    administrator.value,
  ],
  () => {
    clearCopy()
    latestOrder.value = ''
    editing.value = false
    editor.siteId = ''
    editor.allowHttp01 = false
    editor.hadRedirect = false
    changeRedirect(false)
    editor.hadLimits = false
    editor.maxRequests = '0'
    editor.downloadRate = '0'
    editor.displayName = ''
    editor.hostnames = ''
    editor.listeners = []
    editor.tls = null
    editorTlsValid.value = false
    deleteConfirmed.value = false
    contentGeneration++
    contentBusy.value = false
    contentLocked.value = false
    contentError.value = ''
  },
  { flush: 'sync' },
)
watch(
  () => [router.currentRoute.value.query.siteId, administrator.value] as const,
  ([siteId, admin]) => {
    if (
      admin &&
      typeof siteId === 'string' &&
      /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(siteId) &&
      !editing.value &&
      !contentLocked.value
    )
      void center.open(siteId)
  },
  { immediate: true },
)
watch(selected, () => {
  if (!editing.value) clearCopy()
  deleteConfirmed.value = false
  contentError.value = ''
  contentGeneration++
  contentBusy.value = false
})
onBeforeUnmount(() => {
  clearCopy()
  contentGeneration++
})

function edit(draft?: WebsiteDraft) {
  if (
    !canWrite.value ||
    (draft?.tls && !tlsSupported.value) ||
    (draft?.routing.httpsRedirect && !redirectSupported.value) ||
    (draft?.routing.transferLimits && !limitsSupported.value)
  )
    return
  clearCopy()
  editorTlsValid.value = false
  editor.tls = draft?.tls
    ? {
        certificateId: draft.tls.certificateId,
        certificateVersion: draft.tls.certificateVersion,
        listeners: draft.tls.listeners.map((listener) => ({ ...listener })),
      }
    : null
  editor.siteId = draft?.siteId ?? createIdempotencyKey()
  editor.displayName = draft?.displayName ?? ''
  editor.expectedVersion = draft?.version ?? 0
  editor.hostnames = draft?.routing.hostnames.join('\n') ?? ''
  editor.allowHttp01 = draft?.routing.allowHttp01 ?? false
  editor.hadRedirect = !!draft?.routing.httpsRedirect
  editor.redirect = draft?.routing.httpsRedirect
    ? { ...draft.routing.httpsRedirect }
    : { hostname: '', port: 0, statusCode: 0 }
  const limits = draft?.routing.transferLimits
  editor.hadLimits = !!limits
  editor.maxRequests = String(limits?.maxConcurrentRequests ?? 0)
  editor.downloadRate = String(limits?.downloadKiBPerSecond ?? 0)
  editor.isDefault = draft?.routing.isDefault ?? false
  editor.listeners =
    draft?.routing.listeners.map(websiteListenerLabel) ??
    allocated.value.slice(0, 1).map(websiteListenerLabel)
  editing.value = true
}
async function save() {
  if (!editorValid.value || saveNeedsQuery.value) return
  const id = editor.siteId
  const maxConcurrentRequests = Number(editor.maxRequests)
  const downloadKiBPerSecond = Number(editor.downloadRate)
  const success = await center.save(id, {
    ...(editor.hadRedirect || editor.redirect.statusCode
      ? { httpsRedirect: { ...editor.redirect } }
      : {}),
    ...(editor.hadLimits || maxConcurrentRequests || downloadKiBPerSecond
      ? { transferLimits: { maxConcurrentRequests, downloadKiBPerSecond } }
      : {}),
    ...(editor.tls ? { tls: editor.tls } : {}),
    displayName: editor.displayName,
    expectedVersion: editor.expectedVersion,
    hostnames: editorDomains.value,
    ...(editor.allowHttp01 ? { allowHttp01: true } : {}),
    isDefault: editor.isDefault,
    listeners: editorListeners.value,
  })
  if (success) await showSaved(id)
}
async function showSaved(id: string) {
  if (editor.siteId !== id || !administrator.value) return
  const archive = importedArchive.value
  clearCopy()
  if (archive) {
    try {
      rememberArchive(authSession.user.value?.subject || '', id, archive)
    } catch {
      ElMessage.warning('草稿已保存。浏览器无法保留清单，请在恢复前手动核对源站校验值。')
    }
  }
  editing.value = false
  await center.load()
  if (editor.siteId === id && !editing.value) await center.open(id)
}
async function checkSave(retry: boolean) {
  const id = editor.siteId
  if (await (retry ? center.retrySave() : center.querySave())) await showSaved(id)
}
function closeEditor() {
  clearCopy()
  center.discardSave()
  editing.value = false
}
async function removeDraft() {
  if (!deleteConfirmed.value) return
  if (await center.deleteDraft()) await center.load()
}
async function openContent() {
  if (!selected.value || !administrator.value || contentBusy.value) return
  const current = ++contentGeneration
  const subject = authSession.user.value?.subject
  const rootId = selected.value.draft.contentRootId
  contentBusy.value = true
  contentError.value = ''
  try {
    const roots = await apiRequest<FileRoot[]>('files/roots')
    if (
      current !== contentGeneration ||
      !administrator.value ||
      authSession.user.value?.subject !== subject
    )
      return
    if (!roots.some((root) => root.id === rootId && root.actions.includes('files-list'))) {
      contentError.value = '本站内容目录尚未授权给文件管理，请先完成主机目录配置。'
      return
    }
    // Open the authorized root, which exists independently of the optional site/public children.
    // The existing file manager owns explicit mkdir/upload plans and overwrite confirmation.
    rememberFileBrowserLocation(subject, { rootId, path: '' })
    await router.push('/files')
  } catch (reason) {
    if (current !== contentGeneration) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status))
      center.reportFailure(reason)
    contentError.value =
      reason instanceof ApiError && [401, 403].includes(reason.status)
        ? '文件管理权限已失效，请检查登录状态。'
        : '暂时无法读取目录，请稍后再试。'
  } finally {
    if (current === contentGeneration) contentBusy.value = false
  }
}
</script>

<template>
  <div class="websites-page">
    <header class="page-heading">
      <div>
        <span class="panel__eyebrow">WEBSITES</span>
        <h1>网站</h1>
        <p>在本机创建和发布静态网站，查看发布任务。</p>
      </div>
      <div class="website-actions">
        <el-button :disabled="busy || loading || contentLocked" @click="center.load()"
          >刷新列表</el-button
        >
        <input
          v-if="administrator"
          hidden
          ref="copyInput"
          type="file"
          accept=".json,application/json"
          aria-label="网站路由文件"
          @change="importRouting"
        />
        <el-button
          v-if="administrator"
          :disabled="!canWrite || editing || readingCopy"
          title="选择路由文件或打包后下载的迁移清单"
          @click="copyInput?.click()"
          >导入路由草稿</el-button
        >
        <el-button type="primary" :disabled="!canWrite || editing" @click="edit()"
          >创建静态网站</el-button
        >
      </div>
    </header>
    <el-alert v-if="copyError" :title="copyError" type="error" :closable="false" />
    <el-alert v-if="!administrator" title="请使用管理员账号登录" type="warning" :closable="false" />
    <el-alert
      v-if="error"
      :title="error"
      :description="traceId ? '追踪号：' + traceId : undefined"
      type="error"
      show-icon
      :closable="false"
    />
    <el-alert
      v-if="runtimeError"
      :title="runtimeError"
      :description="runtimeTraceId ? '追踪号：' + runtimeTraceId : undefined"
      type="warning"
      show-icon
      :closable="false"
    />
    <el-alert
      v-else-if="runtime && !runtime.enabled"
      title="网站功能尚未启用"
      description="请先完成主机网站运行环境配置；已保存的草稿和任务仍可查询。"
      type="info"
      :closable="false"
    />
    <el-alert v-if="notice" :title="notice" type="info" :closable="false" />
    <el-alert
      v-if="previewUncertain"
      title="未能确认预览结果"
      description="尚未提交发布请求。重新查询只会显示预览。"
      type="warning"
      :closable="false"
    >
      <el-button :disabled="busy" @click="center.recoverPreview()">重新查询预览</el-button>
      <el-button :disabled="busy" @click="center.dismissPreview()">放弃本次预览</el-button>
    </el-alert>

    <WebsiteCertificatesPanel
      v-if="administrator"
      :latest-order="latestOrder"
      :publication-revision="publication ? `${publication.id}:${publication.version}` : undefined"
    />
    <section class="panel" v-loading="loading" aria-label="网站列表">
      <h2>我的网站</h2>
      <el-empty v-if="!loading && !items.length" description="还没有保存的网站草稿" />
      <el-table v-else :data="items" row-key="siteId">
        <el-table-column prop="displayName" label="网站名称" min-width="160" />
        <el-table-column label="域名" min-width="200"
          ><template #default="{ row }">{{
            row.routing.hostnames.join('、') || '默认站点'
          }}</template></el-table-column
        >
        <el-table-column label="草稿版本" width="100"
          ><template #default="{ row }">{{ row.version }}</template></el-table-column
        >
        <el-table-column label="操作" width="100"
          ><template #default="{ row }"
            ><el-button
              :disabled="
                busy || loading || !!approval || previewUncertain || editing || contentLocked
              "
              @click="center.open(row.siteId)"
              >查看</el-button
            ></template
          ></el-table-column
        >
      </el-table>
      <el-button v-if="nextAfter" :disabled="loading || busy" @click="center.load(true)"
        >加载更多网站</el-button
      >
    </section>

    <section
      v-if="editing && administrator"
      class="panel website-editor"
      ref="copySummary"
      tabindex="-1"
      aria-label="编辑网站草稿"
    >
      <h2>{{ editor.expectedVersion ? '编辑草稿' : '创建静态网站' }}</h2>
      <div v-if="imported" class="routing-copy" role="status">
        <p>正在创建新站点。请重新选择本机监听地址。网站文件和数据库需要单独恢复。</p>
        <p v-if="importedArchive">
          清单对应源站草稿第
          {{ importedArchive.draftVersion }} 版。请在当前标签页恢复配套压缩包。<br />SHA-256
          <code>{{ importedArchive.sha256 }}</code>
        </p>
        <p>原站点监听地址</p>
        <ul>
          <li v-for="l in imported.listeners" :key="websiteListenerLabel(l)">
            {{ l.tls ? 'HTTPS' : 'HTTP' }} {{ websiteListenerLabel(l) }}
          </li>
        </ul>
        <p v-if="imported.isDefault">
          原站点是默认站点。如需接收未匹配域名的请求，请手动勾选默认站点。
        </p>
        <p v-if="imported.allowHttp01">原站点允许 HTTP-01 验证。请核对本机 80 端口后手动开启。</p>
        <p v-if="!importedTlsReady" role="alert">
          请为原有 HTTPS 服务选择本机证书和监听地址。原站点仅使用 HTTPS 时，所有地址都需要启用
          HTTPS。
        </p>
      </div>
      <p>保存后仍是草稿。域名每行一个，可填写中文域名；不要包含协议、端口或路径。</p>
      <p v-if="saveNotFound" role="status">
        暂时没查到这次保存。你可以稍后再查，或按原样重试。关闭编辑会丢弃本次输入。
      </p>
      <p v-else-if="saveNeedsQuery" role="status">
        没能确认是否已保存。查询只会核对这次修改，不会重复提交。
      </p>
      <el-form label-position="top" @submit.prevent="save">
        <el-form-item label="网站名称"
          ><el-input v-model="editor.displayName" maxlength="96" :disabled="busy || saveNeedsQuery"
        /></el-form-item>
        <el-form-item label="监听地址"
          ><el-checkbox-group v-model="editor.listeners" :disabled="busy || saveNeedsQuery"
            ><el-checkbox
              v-for="listener in allocated"
              :key="websiteListenerLabel(listener)"
              :value="websiteListenerLabel(listener)"
              >{{ websiteListenerLabel(listener) }}</el-checkbox
            ></el-checkbox-group
          ></el-form-item
        >
        <el-form-item label="域名（最多 32 个）"
          ><el-input
            v-model="editor.hostnames"
            type="textarea"
            :rows="4"
            :disabled="busy || saveNeedsQuery"
        /></el-form-item>
        <el-form-item
          ><el-checkbox v-model="editor.isDefault" :disabled="busy || saveNeedsQuery"
            >作为所选监听地址的默认站点</el-checkbox
          ></el-form-item
        >
        <fieldset v-if="limitsSupported" class="site-transfer">
          <legend>访问限制</legend>
          <div class="limit-fields">
            <el-form-item
              label="全站并发请求数"
              :error="requestsValid ? '' : '请输入 0 到 65535 的整数'"
            >
              <el-input
                v-model="editor.maxRequests"
                inputmode="numeric"
                :disabled="busy || saveNeedsQuery"
              />
            </el-form-item>
            <el-form-item
              label="单个请求的下载速度"
              :error="rateValid ? '' : '请输入 0 到 1048576 的整数'"
            >
              <el-input
                v-model="editor.downloadRate"
                inputmode="numeric"
                :disabled="busy || saveNeedsQuery"
              >
                <template #append>KiB/s</template>
              </el-input>
            </el-form-item>
          </div>
          <p>填 0 表示不限。本站各域名和端口共用并发上限，超出的请求返回 429。</p>
        </fieldset>
        <WebsiteTlsEditor
          v-model="editor.tls"
          :listeners="editorListeners"
          :supported="tlsSupported"
          :disabled="busy || saveNeedsQuery"
          @valid="editorTlsValid = $event"
          @failure="center.reportFailure($event)"
        />
        <fieldset
          v-if="redirectSupported && (editor.tls || editor.redirect.statusCode)"
          class="site-transfer"
        >
          <legend>HTTP 跳转</legend>
          <el-checkbox
            :model-value="!!editor.redirect.statusCode"
            :disabled="busy || saveNeedsQuery"
            @change="changeRedirect"
            >将 HTTP 请求跳转到 HTTPS</el-checkbox
          >
          <template v-if="editor.redirect.statusCode">
            <div class="limit-fields">
              <el-form-item label="目标域名">
                <el-select
                  v-model="editor.redirect.hostname"
                  :disabled="busy || saveNeedsQuery"
                  aria-label="目标域名"
                >
                  <el-option
                    v-for="name in redirectNames"
                    :key="name"
                    :label="name"
                    :value="name"
                  />
                </el-select>
              </el-form-item>
              <el-form-item label="HTTPS 端口">
                <el-select
                  v-model="editor.redirect.port"
                  :disabled="busy || saveNeedsQuery"
                  aria-label="HTTPS 端口"
                >
                  <el-option
                    v-for="port in redirectPorts"
                    :key="port"
                    :label="String(port)"
                    :value="port"
                  />
                </el-select>
              </el-form-item>
            </div>
            <el-radio-group
              v-model="editor.redirect.statusCode"
              :disabled="busy || saveNeedsQuery"
              aria-label="跳转类型"
            >
              <el-radio :value="307">临时跳转（307）</el-radio>
              <el-radio :value="308">永久跳转（308）</el-radio>
            </el-radio-group>
            <p v-if="!redirectValid" role="alert">
              请保留一个 HTTP 地址，选择本站域名和单独的 HTTPS 端口。
            </p>
            <p v-else>保留原路径和查询参数。浏览器可能缓存永久跳转，建议先试临时跳转。</p>
          </template>
        </fieldset>
        <div v-if="canEnableHttp01 || editor.allowHttp01">
          <el-checkbox v-model="editor.allowHttp01" :disabled="busy || saveNeedsQuery"
            >允许通过 HTTP 验证域名（HTTP-01）</el-checkbox
          >
          <p v-if="editor.allowHttp01 && !canEnableHttp01" role="alert">
            请选择非回环地址的 HTTP 80 端口，或关闭域名验证。
          </p>
          <p v-else-if="editor.allowHttp01 && !http01NamesValid" role="alert">
            请填写 1 至 16 个域名，不能使用 IP 地址或通配符。
          </p>
          <p v-else-if="editor.allowHttp01">发布后会预留验证路径，不会自动申请证书。</p>
        </div>
        <p>
          站点编号：<code>{{ editor.siteId }}</code>
        </p>
        <div class="website-actions">
          <el-button
            type="primary"
            native-type="submit"
            :disabled="!canWrite || !editorValid || saveNeedsQuery"
            >保存草稿</el-button
          >
          <el-button v-if="saveNeedsQuery" :disabled="busy || loading" @click="checkSave(false)"
            >查询保存结果</el-button
          >
          <el-button v-if="saveNotFound" :disabled="!canWrite" @click="checkSave(true)"
            >按原样重试</el-button
          >
          <el-button :disabled="busy" @click="closeEditor">关闭编辑</el-button>
        </div>
      </el-form>
    </section>

    <section v-if="selected && !editing" class="panel website-detail" aria-label="网站详情">
      <div class="website-actions">
        <h2>{{ selected.draft.displayName }}</h2>
        <el-tag effect="plain">静态网站</el-tag>
      </div>
      <p v-if="selected.hostBusy" role="status">本机还有发布任务未确认结果，请先处理该任务。</p>
      <div class="website-versions">
        <article>
          <h3>当前草稿 · v{{ selected.draft.version }}</h3>
          <p>{{ selected.draft.routing.hostnames.join('、') || '默认站点' }}</p>
          <p>{{ selected.draft.routing.listeners.map(websiteListenerLabel).join('、') }}</p>
          <p>{{ selected.draft.routing.isDefault ? '默认站点' : '按域名匹配' }}</p>
          <p v-if="selected.draft.routing.httpsRedirect?.statusCode">
            {{ redirectSummary(selected.draft.routing.httpsRedirect) }}
          </p>
          <p v-if="selected.draft.routing.transferLimits">
            {{ transferSummary(selected.draft.routing.transferLimits) }}
          </p>
          <p v-if="selected.draft.routing.allowHttp01">已选择 HTTP-01 域名验证</p>
          <WebsiteTlsSummary :tls="selected.draft.tls" />
        </article>
        <article>
          <h3>最后确认的发布配置</h3>
          <template v-if="selected.publishedDraft"
            ><p>
              {{ selected.publishedDraft.displayName }} · 草稿 v{{
                selected.publishedDraft.version
              }}
            </p>
            <p>{{ selected.publishedDraft.routing.hostnames.join('、') || '默认站点' }}</p>
            <p>
              {{ selected.publishedDraft.routing.listeners.map(websiteListenerLabel).join('、') }}
            </p>
            <p v-if="selected.publishedDraft.routing.httpsRedirect?.statusCode">
              {{ redirectSummary(selected.publishedDraft.routing.httpsRedirect) }}。
            </p>
            <p v-if="selected.publishedDraft.routing.transferLimits">
              {{ transferSummary(selected.publishedDraft.routing.transferLimits) }}
            </p>
            <p v-if="selected.publishedDraft.routing.allowHttp01">已预留 HTTP-01 验证路径</p>
            <WebsiteTlsSummary :tls="selected.publishedDraft.tls"
          /></template>
          <p v-else>未发布或已停用</p>
          <p>
            本站发布版本 {{ selected.publishedVersion }} · 主机发布版本 {{ selected.hostVersion }}
          </p>
        </article>
      </div>
      <WebsiteHomepageCheck
        v-if="
          selected.publishedDraft &&
          administrator &&
          runtime?.supportsHomepageCheck &&
          !selected.hostBusy
        "
        :key="'homepage-' + selected.draft.siteId + '-' + selected.publishedVersion"
        :site="selected.publishedDraft"
        :published-version="selected.publishedVersion"
        @denied="center.reportFailure($event)"
      />
      <WebsiteAvailabilityPanel
        v-else-if="selected.publishedDraft && administrator && !selected.hostBusy"
        :key="'availability-' + selected.draft.siteId + '-' + selected.publishedVersion"
        :site="selected.publishedDraft"
        :published-version="selected.publishedVersion"
        :listener-index="0"
        :hostname-index="0"
        disable-only
        @denied="center.reportFailure($event)"
      />
      <WebsiteTrafficPanel
        v-if="
          selected.publishedDraft && administrator && runtime?.supportsTraffic && !selected.hostBusy
        "
        :key="'traffic-' + selected.draft.siteId + '-' + selected.publishedVersion"
        :site-id="selected.draft.siteId"
        :published-version="selected.publishedVersion"
        @denied="center.reportFailure($event)"
      />
      <WebsiteAcmeRequest
        v-if="selected.publishedDraft?.routing.allowHttp01 && tlsSupported && administrator"
        :key="selected.draft.siteId + '-' + selected.publishedVersion"
        :site="selected.publishedDraft"
        :published-version="selected.publishedVersion"
        :disabled="!canWrite || selected.hostBusy"
        @failure="center.reportFailure($event)"
        @ordered="latestOrder = $event"
      />
      <p v-if="!redirectReady" role="status">当前 Agent 不支持 HTTPS 跳转，请先升级。</p>
      <p v-if="!limitsReady" role="status">当前 Agent 不支持网站限速，请先升级。</p>
      <p v-if="!tlsReady" role="status">当前运行环境不支持 HTTPS 发布，请更新宿主组件后刷新。</p>
      <div class="website-actions">
        <el-button
          :disabled="
            !canWrite ||
            (!!selected.draft.tls && !tlsSupported) ||
            (!!selected.draft.routing.httpsRedirect && !redirectSupported) ||
            (!!selected.draft.routing.transferLimits && !limitsSupported)
          "
          @click="edit(selected.draft)"
          >编辑草稿</el-button
        >
        <el-button v-if="administrator" :disabled="busy || loading" @click="exportRouting"
          >导出草稿路由</el-button
        >
        <el-button
          type="primary"
          :disabled="
            !canWrite ||
            !tlsReady ||
            !redirectReady ||
            !limitsReady ||
            selected.hostBusy ||
            selected.draft.state !== 'Draft'
          "
          @click="center.prepare('Publish')"
          >预览发布</el-button
        >
        <el-button
          :disabled="
            !canWrite ||
            !tlsReady ||
            !redirectReady ||
            !limitsReady ||
            selected.hostBusy ||
            !selected.publishedDraft
          "
          @click="center.prepare('Unpublish')"
          >预览停用</el-button
        >
        <el-button
          :disabled="busy || loading || !!approval || previewUncertain || contentLocked"
          @click="center.open(selected.draft.siteId)"
          >刷新详情</el-button
        >
      </div>
      <h3>网站内容</h3>
      <p>
        内容根目录：<code>{{ selected.draft.contentRootId }}</code> · 相对目录：<code>{{
          contentPath
        }}</code>
      </p>
      <p>
        点击“核对内容准备”检查目录，再按提示逐级创建。上传 index.html 后，再检查一次首页权限。
        创建目录、上传文件和修改权限都需要分别预览并确认。
      </p>
      <el-button
        :loading="contentBusy"
        :disabled="busy || !!approval || previewUncertain || contentLocked"
        @click="openContent"
        >打开内容根目录</el-button
      >
      <p v-if="contentError" role="alert">{{ contentError }}</p>
      <WebsiteContentPanel
        :target="{ siteId: selected.draft.siteId, contentRootId: selected.draft.contentRootId }"
        :disabled="busy || loading || !!approval || previewUncertain || !runtime?.enabled"
        @locked="contentLocked = $event"
        @failure="center.reportFailure($event)"
      />
      <template v-if="!selected.publishedDraft && !selected.hostBusy">
        <h3>删除未发布草稿</h3>
        <el-checkbox v-model="deleteConfirmed" :disabled="!canWrite"
          >仅删除草稿，保留内容文件和历史记录</el-checkbox
        >
        <el-button
          type="danger"
          plain
          :disabled="!canWrite || !deleteConfirmed"
          @click="removeDraft"
          >删除草稿</el-button
        >
      </template>
    </section>

    <section v-if="approval && approvalDraft" class="panel website-approval" aria-label="发布确认">
      <h2>
        {{ approval.action === 'Publish' ? '确认发布' : '确认停用' }} ·
        {{ approvalDraft.displayName }}
      </h2>
      <p>{{ approval.notice }}</p>
      <p>
        草稿 v{{ approval.draftVersion }} · 本站发布版本 {{ approval.publishedVersion }} ·
        主机发布版本 {{ approval.hostVersion }}
      </p>
      <p>
        域名：{{ approvalDraft.routing.hostnames.join('、') || '默认站点' }} ·
        {{ approvalDraft.routing.isDefault ? '默认站点' : '按域名匹配' }}
      </p>
      <p>监听：{{ approvalDraft.routing.listeners.map(websiteListenerLabel).join('、') }}</p>
      <p v-if="approval.action === 'Publish' && approvalDraft.routing.allowHttp01">
        发布后将预留 HTTP-01 验证路径。
      </p>
      <p v-else-if="approval.action === 'Publish' && selected?.publishedDraft?.routing.allowHttp01">
        发布后将关闭 HTTP-01 域名验证。
      </p>
      <p v-if="!approvalRedirectMatches" role="alert">跳转设置与预览不符，请关闭后重新预览。</p>
      <p
        v-else-if="
          approval.action === 'Publish' &&
          (approval.httpsRedirect || selected?.publishedDraft?.routing.httpsRedirect)
        "
      >
        发布后，{{ redirectSummary(approval.httpsRedirect) }}。
      </p>
      <p v-if="!approvalLimitsMatch" role="alert">计划中的访问限制与网站设置不符，请重新预览。</p>
      <p
        v-else-if="
          approval.action === 'Publish' &&
          (approval.transferLimits || selected?.publishedDraft?.routing.transferLimits)
        "
      >
        发布后{{ transferSummary(approval.transferLimits) }}。
      </p>
      <WebsiteTlsSummary :tls="approval.tls" />
      <p v-if="!approvalTlsMatches" role="alert">
        无法确认 HTTPS 证书版本。请关闭预览，重新查询网站。
      </p>
      <p>
        到期时间：{{ new Date(approval.expiresAtUtc).toLocaleString() }}
        <strong v-if="expired">（已过期）</strong>
      </p>
      <p v-if="['Submitting', 'Uncertain', 'Ready'].includes(registration)" role="status">
        暂时无法确认是否提交成功。请点击“查询提交结果”，不要重复提交。
        即使暂时查不到任务，也要等本次确认完成或过期。离开页面或退出登录后，不再保留本次确认。
      </p>
      <p v-if="registration === 'Registered'" role="status">
        发布任务已提交，请在下方查看执行结果。
      </p>
      <p v-if="registration === 'Expired'" role="status">发布计划已过期，请重新预览。</p>
      <el-checkbox v-if="registration === 'Preview'" v-model="checked" :disabled="busy || expired"
        >我已核对以上配置，确认在本机执行</el-checkbox
      >
      <div class="website-actions">
        <el-button
          v-if="registration === 'Preview'"
          type="primary"
          :disabled="!canConfirm"
          :loading="busy"
          @click="center.confirm()"
          >确认执行</el-button
        >
        <el-button v-if="registration !== 'Preview'" :disabled="busy" @click="center.resolve()"
          >查询提交结果</el-button
        >
        <el-button
          v-if="['Preview', 'Registered', 'Expired'].includes(registration)"
          :disabled="busy"
          @click="center.dismissPreview()"
          >关闭预览</el-button
        >
      </div>
    </section>

    <section v-if="publication" class="panel website-publication" aria-label="发布任务">
      <h2>
        {{ publication.action === 'Publish' ? '网站发布' : '网站停用' }} ·
        {{ websitePublicationLabel(publication.state) }}
      </h2>
      <p>
        任务编号：<code>{{ publication.id }}</code>
      </p>
      <p
        v-if="
          publication.state === 'Cancelled' &&
          publication.resultCode === 'WEBSITE_CERTIFICATE_REVOKED'
        "
      >
        网站证书或中间证书已被撤销。请在草稿中更换证书后重新发布。
      </p>
      <p v-if="publication.resultCode">结果代码：{{ publication.resultCode }}</p>
      <p v-if="publication.state === 'Unknown'">
        暂时无法确认发布结果。请先查询原任务并检查主机状态。请勿重复发布或手动解锁。
      </p>
      <div class="website-actions">
        <el-button :disabled="busy" @click="center.refreshPublication()">查询原任务</el-button
        ><el-button
          v-if="publication.state === 'Queued'"
          :disabled="busy"
          @click="center.cancelQueued()"
          >取消尚未执行的任务</el-button
        ><router-link to="/jobs">查看任务中心</router-link>
      </div>
    </section>
  </div>
</template>

<style scoped>
.site-transfer {
  min-width: 0;
  margin: 0 0 16px;
  padding: 12px;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
.limit-fields {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 240px), 1fr));
  column-gap: 16px;
}
.limit-fields .el-form-item {
  min-width: 0;
  margin-bottom: 24px;
}
.site-transfer p {
  margin: 0;
  color: var(--el-text-color-regular);
}
.websites-page {
  display: grid;
  gap: 20px;
  min-width: 0;
}
.routing-copy {
  padding: 0 12px;
  overflow-wrap: anywhere;
  border-left: 3px solid var(--el-color-primary);
}
.website-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
}
.website-actions h2 {
  margin: 0;
}
.website-actions .el-button + .el-button {
  margin-left: 0;
}
.websites-page .panel {
  min-width: 0;
  padding: 24px;
  overflow-wrap: anywhere;
}
.websites-page p {
  color: var(--el-text-color-secondary);
  line-height: 1.7;
}
.website-versions {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 20px;
}
.website-versions article {
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
  padding: 16px;
}
.website-editor {
  scroll-margin-top: 84px;
  max-width: 960px;
  width: 100%;
  box-sizing: border-box;
}
@media (max-width: 760px) {
  .website-versions {
    grid-template-columns: 1fr;
  }
  .websites-page .panel {
    padding: 16px;
  }
}
</style>
