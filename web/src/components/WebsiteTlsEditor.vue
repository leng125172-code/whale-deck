<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { ElCheckboxGroup } from 'element-plus'
import { ApiError } from '@/services/apiClient'
import { authSession } from '@/services/authSession'
import { websiteCertificates, type CertificateEntry } from '@/services/websiteCertificates'
import {
  websiteListenerLabel,
  type WebsiteListener,
  type WebsiteTlsChange,
} from '@/services/websites'

const props = defineProps<{
  modelValue: WebsiteTlsChange | null
  listeners: WebsiteListener[]
  supported: boolean
  disabled: boolean
}>()
const emit = defineEmits<{
  'update:modelValue': [value: WebsiteTlsChange | null]
  valid: [value: boolean]
  failure: [reason: unknown]
}>()
const entries = ref<CertificateEntry[]>([])
const after = ref<string | null>(null)
const loading = ref(false)
const error = ref('')
let epoch = 0
const key = (entry: CertificateEntry) => `${entry.certificate.id}:${entry.certificate.version}`
const available = computed(() =>
  entries.value.filter((entry) => {
    const certificate = entry.certificate
    return (
      certificate.state === 'Active' &&
      entry.keyState === 'stored' &&
      Date.parse(certificate.information.notBeforeUtc) <= Date.now() &&
      Date.parse(certificate.information.notAfterUtc) > Date.now()
    )
  }),
)
const chosen = computed(() =>
  available.value.find(
    (entry) =>
      entry.certificate.id === props.modelValue?.certificateId &&
      entry.certificate.version === props.modelValue?.certificateVersion,
  ),
)
const valid = computed(
  () =>
    !props.modelValue ||
    (props.supported &&
      !loading.value &&
      !error.value &&
      !!chosen.value &&
      props.modelValue.listeners.length > 0 &&
      props.modelValue.listeners.every((listener) =>
        props.listeners.some(
          (candidate) => websiteListenerLabel(candidate) === websiteListenerLabel(listener),
        ),
      )),
)
watch(valid, (value) => emit('valid', value), { immediate: true })

function enable(value: boolean) {
  emit(
    'update:modelValue',
    value
      ? { certificateId: '', certificateVersion: 0, listeners: props.listeners.slice(0, 1) }
      : null,
  )
}
function choose(value: string) {
  const entry = available.value.find((entry) => key(entry) === value)
  if (!entry || !props.modelValue) return
  emit('update:modelValue', {
    ...props.modelValue,
    certificateId: entry.certificate.id,
    certificateVersion: entry.certificate.version,
  })
}
function listen(values: string[]) {
  if (props.modelValue)
    emit('update:modelValue', {
      ...props.modelValue,
      listeners: props.listeners.filter((listener) =>
        values.includes(websiteListenerLabel(listener)),
      ),
    })
}
async function load(more = false) {
  if (
    loading.value ||
    !props.supported ||
    !authSession.authenticated.value ||
    !authSession.user.value?.isAdministrator
  )
    return
  const current = epoch
  loading.value = true
  error.value = ''
  try {
    const page = await websiteCertificates.list(more ? (after.value ?? undefined) : undefined)
    if (current !== epoch) return
    entries.value = more
      ? [
          ...new Map(
            [...entries.value, ...page.items].map((entry) => [entry.certificate.id, entry]),
          ).values(),
        ]
      : page.items
    after.value = page.nextAfter
  } catch (reason) {
    if (current !== epoch) return
    error.value = '无法读取证书，请刷新证书列表后再保存。'
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) emit('failure', reason)
  } finally {
    if (current === epoch) loading.value = false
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
    after.value = null
    loading.value = false
    error.value = ''
    void load()
  },
  { immediate: true, flush: 'sync' },
)
onBeforeUnmount(() => {
  epoch++
})
</script>

<template>
  <section class="website-tls-editor" aria-label="HTTPS 设置">
    <el-form-item>
      <el-checkbox
        :model-value="modelValue !== null"
        :disabled="disabled || !supported"
        @update:model-value="enable($event === true)"
      >
        启用 HTTPS
      </el-checkbox>
    </el-form-item>
    <p v-if="!supported" role="status">当前运行环境不支持 HTTPS，请更新宿主组件后刷新。</p>
    <template v-if="modelValue">
      <el-form-item label="HTTPS 证书">
        <el-select
          aria-label="HTTPS 证书"
          :model-value="chosen ? key(chosen) : undefined"
          :disabled="disabled || loading || !supported"
          placeholder="选择已保存的证书"
          @update:model-value="choose"
        >
          <el-option
            v-for="entry in available"
            :key="key(entry)"
            :value="key(entry)"
            :label="`${entry.certificate.displayName} · v${entry.certificate.version}`"
          />
        </el-select>
      </el-form-item>
      <div class="certificate-actions">
        <el-button :disabled="disabled || loading || !supported" @click="load()"
          >刷新可用证书</el-button
        >
        <el-button v-if="after" :disabled="disabled || loading || !supported" @click="load(true)"
          >加载更多证书</el-button
        >
      </div>
      <p v-if="loading" role="status">正在读取证书……</p>
      <p v-else-if="error" role="alert">{{ error }}</p>
      <p v-else-if="!chosen" role="status">
        请选择当前可用的证书；旧修订不在列表中时，可加载更多或重新选择。
      </p>
      <p v-if="chosen">
        有效期至
        {{
          new Date(chosen.certificate.information.notAfterUtc).toLocaleString()
        }}。自签名或未受信任的证书可能触发浏览器警告。
      </p>
      <el-form-item label="HTTPS 监听地址">
        <el-checkbox-group
          :model-value="modelValue.listeners.map(websiteListenerLabel)"
          :disabled="disabled || !supported"
          @update:model-value="listen($event as string[])"
        >
          <el-checkbox
            v-for="listener in listeners"
            :key="websiteListenerLabel(listener)"
            :value="websiteListenerLabel(listener)"
            >{{ websiteListenerLabel(listener) }}</el-checkbox
          >
        </el-checkbox-group>
      </el-form-item>
      <p>选中的地址使用 HTTPS，其余所选地址继续使用 HTTP。修改后需保存草稿并预览发布。</p>
    </template>
  </section>
</template>

<style scoped>
.website-tls-editor {
  min-width: 0;
}
.website-tls-editor .el-select {
  width: 100%;
}
.certificate-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
</style>
