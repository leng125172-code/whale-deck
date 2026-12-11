<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { ElCard, ElPopconfirm } from 'element-plus'
import { ApiError, createIdempotencyKey } from '@/services/apiClient'
import {
  aiProviders,
  aiCapabilities,
  aiPurposes,
  registryDraft,
  registryRemovals,
  type AiRegistry,
  type AiRegistryDraft,
  type AiConnection,
} from '@/services/aiProviders'

const base = ref<AiRegistry | null>(null),
  draft = ref<AiRegistryDraft | null>(null)
const busy = ref(false),
  error = ref(''),
  uncertain = ref(false),
  denied = ref(false),
  selected = ref('')
const scope = new AbortController()
const dirty = computed(
  () =>
    !!base.value &&
    !!draft.value &&
    JSON.stringify(registryDraft(base.value)) !== JSON.stringify(draft.value),
)
const removals = computed(() =>
  base.value && draft.value
    ? registryRemovals(base.value, draft.value)
    : { confirmedRemovedIds: [], confirmedRemovedPurposes: [] },
)
const removalCount = computed(
  () => removals.value.confirmedRemovedIds.length + removals.value.confirmedRemovedPurposes.length,
)
const provider = computed(() => draft.value?.providers.find((item) => item.id === selected.value))
const connections = computed(
  () => draft.value?.connections.filter((item) => item.providerId === selected.value) ?? [],
)
const secretOpen = ref(false),
  secretId = ref(''),
  secretToken = ref(''),
  secretHeaders = ref<{ name: string; value: string }[]>([])
const secretConnection = computed(
  () => base.value?.connections.find((item) => item.definition.id === secretId.value)?.definition,
)
function clearSecret() {
  secretToken.value = ''
  secretHeaders.value = []
  secretId.value = ''
  secretOpen.value = false
}
function accept(value: AiRegistry) {
  uncertain.value = false
  base.value = value
  draft.value = registryDraft(value)
  if (!draft.value.providers.some((item) => item.id === selected.value))
    selected.value = draft.value.providers[0]?.id ?? ''
}
async function run(action: () => Promise<void>) {
  if (busy.value || scope.signal.aborted) return
  busy.value = true
  error.value = ''
  try {
    await action()
  } catch (reason) {
    if (scope.signal.aborted) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
      base.value = null
      draft.value = null
      selected.value = ''
      clearSecret()
      denied.value = true
      scope.abort()
      error.value = '需要酒馆使用权限及独立的供应商管理授权。请联系管理员确认当前 Authentik 组。'
    } else if (reason instanceof ApiError && reason.status === 409) {
      error.value =
        '配置已变化，或仍有引用、未确认的删除或凭据目的端变更。草稿已保留，请核对后重新加载。'
    } else if (
      reason instanceof ApiError &&
      reason.status === 503 &&
      reason.problem.code === 'AI_PROVIDER_CREDENTIAL_UNAVAILABLE'
    ) {
      error.value = '凭据保护暂不可用，原凭据已保留。请恢复密钥存储后重试。'
    } else if (reason instanceof ApiError && reason.status >= 400 && reason.status < 500) {
      error.value = '操作未完成。请检查连接地址、必填项、预算和引用。当前配置草稿已保留。'
    } else {
      uncertain.value = true
      error.value = '服务响应异常，提交结果尚未确认。草稿已保留，请重新加载核对后再操作。'
    }
  } finally {
    busy.value = false
  }
}
function reload() {
  return run(async () => {
    const value = await aiProviders.read(scope.signal)
    if (!scope.signal.aborted) accept(value)
  })
}
function save() {
  if (!base.value || !draft.value || uncertain.value) return
  const previous = structuredClone(JSON.parse(JSON.stringify(base.value))) as AiRegistry
  const pending = JSON.parse(JSON.stringify(draft.value)) as AiRegistryDraft
  return run(async () => {
    const value = await aiProviders.save(previous, pending, scope.signal)
    if (!scope.signal.aborted) accept(value)
  })
}
function addProvider() {
  if (!draft.value || draft.value.providers.length >= 16) return
  const id = createIdempotencyKey()
  draft.value.providers.push({
    id,
    name: '新供应商',
    enabled: true,
    order: draft.value.providers.length,
  })
  selected.value = id
}
function removeProvider() {
  if (!draft.value || !selected.value) return
  if (connections.value.length) {
    error.value = '请先处理该供应商的连接及其模型引用。'
    return
  }
  draft.value.providers = draft.value.providers.filter((item) => item.id !== selected.value)
  selected.value = draft.value.providers[0]?.id ?? ''
}
function addConnection() {
  if (!draft.value || !provider.value || draft.value.connections.length >= 32) return
  draft.value.connections.push({
    id: createIdempotencyKey(),
    providerId: selected.value,
    name: '新连接',
    kind: 'http',
    protocol: 'chat-completions',
    baseUrl: '',
    authentication: 'bearer',
    enabled: true,
    timeoutSeconds: 30,
    concurrency: 2,
  })
}
function kindChanged(connection: AiConnection) {
  if (connection.kind === 'cli') {
    connection.protocol = 'cli'
    connection.authentication = 'external'
    connection.baseUrl = null
  } else {
    connection.protocol = 'chat-completions'
    connection.authentication = 'bearer'
    connection.baseUrl = ''
  }
}
function removeConnection(id: string) {
  if (!draft.value) return
  if (draft.value.models.some((item) => item.connectionId === id)) {
    error.value = '请先处理该连接的模型和用途绑定。'
    return
  }
  draft.value.connections = draft.value.connections.filter((item) => item.id !== id)
}
function addModel(connectionId: string) {
  if (!draft.value || draft.value.models.length >= 256) return
  draft.value.models.push({
    id: createIdempotencyKey(),
    connectionId,
    name: '新模型',
    wireModelId: '',
    enabled: true,
    declaredCapabilities: [],
  })
}
function removeModel(id: string) {
  if (!draft.value) return
  if (draft.value.purposes.some((item) => item.modelId === id)) {
    error.value = '请先移除或更改该模型的用途绑定。'
    return
  }
  draft.value.models = draft.value.models.filter((item) => item.id !== id)
}
function addPurpose(purpose: string) {
  if (
    !draft.value ||
    !draft.value.models.length ||
    draft.value.purposes.some((item) => item.purpose === purpose)
  )
    return
  draft.value.purposes.push({
    purpose,
    modelId: draft.value.models[0]!.id,
    contextTokens: 8192,
    outputTokens: 1024,
  })
}
function openSecret(id: string) {
  if (busy.value || uncertain.value || dirty.value) return
  clearSecret()
  secretId.value = id
  secretHeaders.value = [{ name: 'x-api-key', value: '' }]
  secretOpen.value = true
}
function replaceSecret() {
  if (!base.value || !secretConnection.value || dirty.value || uncertain.value) return
  const id = secretId.value,
    version = base.value.version
  const input =
    secretConnection.value.authentication === 'bearer'
      ? { token: secretToken.value, headers: [] }
      : { token: null, headers: secretHeaders.value.map((item) => ({ ...item })) }
  return run(async () => {
    try {
      const value = await aiProviders.credential(version, id, input, scope.signal)
      if (!scope.signal.aborted) accept(value)
    } finally {
      clearSecret()
    }
  })
}
function removeSecret(id: string) {
  if (!base.value || dirty.value || uncertain.value) return
  const version = base.value.version
  return run(async () => {
    const value = await aiProviders.credential(version, id, null, scope.signal)
    if (!scope.signal.aborted) accept(value)
  })
}
function credentialState(id: string) {
  const state = base.value?.connections.find((item) => item.definition.id === id)?.credentialState
  return state === 'configured'
    ? '已安全保存'
    : state === 'unknown'
      ? '状态未知，原凭据已保留'
      : state === 'external'
        ? '外部授权尚未验证'
        : state === 'not-required'
          ? '无认证的本地配置'
          : '尚未保存凭据'
}
onMounted(reload)
onBeforeUnmount(() => {
  scope.abort()
  base.value = null
  draft.value = null
  clearSecret()
})
</script>

<template>
  <section class="ai-provider-page">
    <header>
      <h1>AI 供应商</h1>
      <p>
        管理本人供应商、连接、手填模型和用途绑定。保存配置不会发起模型请求；手填能力保持未验证，发现、测试和正式生成接入仍在开发。
      </p>
    </header>
    <el-alert v-if="error" :title="error" type="error" :closable="false" role="alert" />
    <div v-if="!denied" class="actions">
      <el-button :disabled="busy" @click="reload">重新加载并放弃草稿</el-button
      ><el-button :disabled="busy || uncertain || !draft" @click="addProvider"
        >添加供应商</el-button
      >
      <el-popconfirm
        v-if="removalCount"
        confirm-button-text="确认保存"
        cancel-button-text="取消"
        :title="`保存将删除 ${removalCount} 个配置或绑定及连接所含凭据，确认继续？`"
        @confirm="save"
        ><template #reference
          ><el-button type="danger" :disabled="busy || uncertain"
            >确认删除并保存配置</el-button
          ></template
        ></el-popconfirm
      >
      <el-button v-else type="primary" :disabled="busy || uncertain || !dirty" @click="save"
        >保存供应商配置</el-button
      >
      <span v-if="base"
        >版本 {{ base.version }}<template v-if="dirty"> · 有未保存的草稿</template
        ><template v-if="uncertain"> · 提交结果待核对</template></span
      >
    </div>
    <div v-if="draft" class="provider-layout">
      <aside>
        <el-button
          v-for="item in draft.providers"
          :key="item.id"
          :type="selected === item.id ? 'primary' : 'default'"
          :disabled="busy"
          @click="selected = item.id"
          >{{ item.name }} · {{ item.id.slice(0, 8) }}</el-button
        >
        <p v-if="!draft.providers.length">尚未配置供应商。</p>
      </aside>
      <div v-if="provider">
        <el-form :disabled="busy || uncertain" label-position="top">
          <el-card shadow="never"
            ><template #header>供应商</template>
            <div class="fields">
              <el-form-item label="供应商名称"
                ><el-input v-model="provider.name" :maxlength="120" /></el-form-item
              ><el-form-item label="显示顺序"
                ><el-input-number v-model="provider.order" :min="0" :max="999" :precision="0"
              /></el-form-item>
            </div>
            <div class="actions">
              <el-checkbox v-model="provider.enabled">启用供应商</el-checkbox
              ><el-button type="danger" plain @click="removeProvider">从草稿删除供应商</el-button>
            </div></el-card
          >
          <div class="actions"><el-button @click="addConnection">添加连接</el-button></div>
          <el-card
            v-for="connection in connections"
            :key="connection.id"
            shadow="never"
            class="connection-card"
          >
            <template #header
              >连接 {{ connection.name }} · {{ connection.id.slice(0, 8) }}</template
            >
            <div class="fields">
              <el-form-item label="连接名称"
                ><el-input v-model="connection.name" :maxlength="120"
              /></el-form-item>
              <el-form-item label="连接类型"
                ><el-select v-model="connection.kind" @change="kindChanged(connection)"
                  ><el-option value="http" label="HTTPS 服务" /><el-option
                    value="local-http"
                    label="已额外授权的本地服务" /><el-option
                    value="cli"
                    label="CLI 配置（运行尚未验证）" /></el-select
              ></el-form-item>
              <el-form-item label="协议"
                ><el-select
                  v-model="connection.protocol"
                  :disabled="busy || uncertain || connection.kind === 'cli'"
                  ><el-option
                    v-for="item in [
                      'chat-completions',
                      'text-completions',
                      'responses',
                      'anthropic',
                      'gemini',
                      'cli',
                    ]"
                    :key="item"
                    :value="item"
                    :label="item" /></el-select
              ></el-form-item>
              <el-form-item label="认证方式"
                ><el-select
                  v-model="connection.authentication"
                  :disabled="busy || uncertain || connection.kind === 'cli'"
                  ><el-option value="bearer" label="Bearer 凭据" /><el-option
                    value="headers"
                    label="私有认证头" /><el-option
                    v-if="connection.kind === 'local-http'"
                    value="none"
                    label="已批准本地服务无认证" /><el-option
                    v-if="connection.kind === 'cli'"
                    value="external"
                    label="外部授权" /></el-select
              ></el-form-item>
              <el-form-item v-if="connection.kind !== 'cli'" label="服务基础地址"
                ><el-input
                  v-model="connection.baseUrl"
                  placeholder="不含凭据、查询参数或片段的地址"
                  :maxlength="2048"
              /></el-form-item>
              <el-form-item label="超时秒数"
                ><el-input-number
                  v-model="connection.timeoutSeconds"
                  :min="1"
                  :max="120"
                  :precision="0"
              /></el-form-item>
              <el-form-item label="并发预算"
                ><el-input-number
                  v-model="connection.concurrency"
                  :min="1"
                  :max="16"
                  :precision="0"
              /></el-form-item>
            </div>
            <el-checkbox v-model="connection.enabled">启用连接</el-checkbox>
            <p>{{ credentialState(connection.id) }}；连接及协议尚未实测。</p>
            <div class="actions">
              <el-button
                :disabled="
                  busy ||
                  uncertain ||
                  dirty ||
                  !['bearer', 'headers'].includes(connection.authentication)
                "
                @click="openSecret(connection.id)"
                >保存或替换连接凭据</el-button
              ><el-popconfirm
                title="确认清除该连接已保存的凭据？"
                confirm-button-text="确认清除"
                cancel-button-text="取消"
                @confirm="removeSecret(connection.id)"
                ><template #reference
                  ><el-button :disabled="busy || uncertain || dirty" type="danger" plain
                    >清除连接凭据</el-button
                  ></template
                ></el-popconfirm
              ><el-button @click="addModel(connection.id)">添加手填模型</el-button
              ><el-button type="danger" plain @click="removeConnection(connection.id)"
                >从草稿删除连接</el-button
              >
            </div>
            <p>先保存配置草稿再管理凭据。已保存凭据的连接更改目的端或协议前，须明确清除旧凭据。</p>
            <el-card
              v-for="model in draft.models.filter((item) => item.connectionId === connection.id)"
              :key="model.id"
              shadow="never"
              class="model-card"
            >
              <p>手填模型 · 能力尚未验证 · {{ model.id.slice(0, 8) }}</p>
              <div class="fields">
                <el-form-item label="模型显示名称"
                  ><el-input v-model="model.name" :maxlength="120" /></el-form-item
                ><el-form-item label="实际模型 ID"
                  ><el-input v-model="model.wireModelId" :maxlength="256" /></el-form-item
                ><el-form-item label="声明能力（不代表已验证）"
                  ><el-select v-model="model.declaredCapabilities" multiple
                    ><el-option
                      v-for="cap in aiCapabilities"
                      :key="cap"
                      :value="cap"
                      :label="cap" /></el-select
                ></el-form-item>
              </div>
              <div class="actions">
                <el-checkbox v-model="model.enabled">启用模型</el-checkbox
                ><el-button type="danger" plain @click="removeModel(model.id)"
                  >从草稿删除模型</el-button
                >
              </div>
            </el-card>
          </el-card>
          <el-card shadow="never"
            ><template #header>本人用途绑定</template>
            <div class="actions">
              <el-button
                v-for="purpose in aiPurposes"
                :key="purpose"
                :disabled="
                  busy ||
                  uncertain ||
                  !draft.models.length ||
                  draft.purposes.some((item) => item.purpose === purpose)
                "
                @click="addPurpose(purpose)"
                >添加 {{ purpose }} 绑定</el-button
              >
            </div>
            <div v-for="binding in draft.purposes" :key="binding.purpose" class="binding">
              <h3>{{ binding.purpose }}</h3>
              <div class="fields">
                <el-form-item label="绑定模型"
                  ><el-select v-model="binding.modelId"
                    ><el-option
                      v-for="model in draft.models"
                      :key="model.id"
                      :value="model.id"
                      :label="`${model.name} · ${model.wireModelId} · ${model.id.slice(0, 8)}`" /></el-select></el-form-item
                ><el-form-item label="上下文 token 预算"
                  ><el-input-number
                    v-model="binding.contextTokens"
                    :min="2"
                    :max="2000000"
                    :precision="0" /></el-form-item
                ><el-form-item label="输出 token 预算"
                  ><el-input-number
                    v-model="binding.outputTokens"
                    :min="1"
                    :max="1000000"
                    :precision="0"
                /></el-form-item>
              </div>
              <el-button
                type="danger"
                plain
                @click="
                  draft.purposes = draft.purposes.filter((item) => item.purpose !== binding.purpose)
                "
                >从草稿删除用途绑定</el-button
              >
            </div>
          </el-card>
        </el-form>
      </div>
    </div>
    <el-dialog
      v-model="secretOpen"
      title="替换连接凭据"
      width="min(580px, 96vw)"
      :close-on-click-modal="false"
      @closed="clearSecret"
    >
      <p>仅提交新凭据，已保存的值不会回显。该操作不会调用供应商。</p>
      <el-form v-if="secretConnection" :disabled="busy" label-position="top"
        ><el-form-item v-if="secretConnection.authentication === 'bearer'" label="新 Bearer 凭据"
          ><el-input
            v-model="secretToken"
            type="password"
            autocomplete="new-password" /></el-form-item
        ><template v-else
          ><div v-for="(header, index) in secretHeaders" :key="index" class="fields">
            <el-form-item label="认证头名称"
              ><el-input v-model="header.name" :maxlength="64" /></el-form-item
            ><el-form-item label="新认证头值"
              ><el-input
                v-model="header.value"
                type="password"
                autocomplete="new-password" /></el-form-item
            ><el-button type="danger" @click="secretHeaders.splice(index, 1)">移除认证头</el-button>
          </div>
          <el-button
            :disabled="secretHeaders.length >= 8"
            @click="secretHeaders.push({ name: 'x-api-key', value: '' })"
            >添加认证头</el-button
          ></template
        ></el-form
      >
      <template #footer
        ><el-button :disabled="busy" @click="clearSecret">取消</el-button
        ><el-button type="primary" :loading="busy" @click="replaceSecret"
          >安全保存新凭据</el-button
        ></template
      >
    </el-dialog>
  </section>
</template>

<style scoped>
.ai-provider-page {
  display: grid;
  gap: 16px;
}
.provider-layout {
  display: grid;
  grid-template-columns: 230px minmax(0, 1fr);
  gap: 18px;
}
aside {
  display: flex;
  flex-direction: column;
  align-items: stretch;
  gap: 8px;
}
aside .el-button {
  margin-left: 0;
  justify-content: flex-start;
  white-space: normal;
  height: auto;
  min-height: 36px;
}
.fields {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 0 16px;
}
.actions {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  margin: 10px 0;
}
.actions .el-button {
  margin-left: 0;
}
.connection-card,
.model-card,
.binding {
  margin: 14px 0;
}
@media (max-width: 800px) {
  .provider-layout,
  .fields {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
