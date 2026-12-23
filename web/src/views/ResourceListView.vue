<script setup lang="ts">
import { computed, onMounted, onBeforeUnmount, ref, watch } from 'vue'
import {
  Delete,
  Download,
  Plus,
  RefreshRight,
  VideoPause,
  VideoPlay,
} from '@element-plus/icons-vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { useRoute } from 'vue-router'
import { ApiError, apiRequest } from '@/services/apiClient'
import type { ManagedResource } from '@/services/contracts'
import { enqueueOperation, planOperation, type OperationPlan } from '@/services/operations'
import DockerStorageUsage from '@/components/DockerStorageUsage.vue'
import ImageUpdateDialog from '@/components/ImageUpdateDialog.vue'
import ImageBuildDialog from '@/components/ImageBuildDialog.vue'
import LocalImageDetails from '@/components/LocalImageDetails.vue'
import ImageTagDialog from '@/components/ImageTagDialog.vue'
import { authSession } from '@/services/authSession'
import { validDirectoryId } from '@/services/containerDirectories'
import { formatBytes } from '@/services/displayUnits'

const route = useRoute()
const wide = ref(window.innerWidth > 760)
function syncWidth() {
  wide.value = window.innerWidth > 760
}
onMounted(() => window.addEventListener('resize', syncWidth))
onBeforeUnmount(() => window.removeEventListener('resize', syncWidth))
const loading = ref(false)
const error = ref('')
const traceId = ref('')
const resources = ref<ManagedResource[]>([])
const buildDialogVisible = ref(false)
const imageJob = ref<{ id: string; message: string } | null>(null)
function showImageJob(id: string, message: string) {
  if (!isImages.value) return
  if (!validDirectoryId(id)) {
    imageJob.value = null
    ElMessage.warning('未收到有效的任务编号，请先查看任务记录。')
    return
  }
  imageJob.value = { id, message }
}
function buildSubmitted(id: string, target: string) {
  showImageJob(id, '已提交构建任务 · ' + target)
}
const pullDialogVisible = ref(false)
const pendingPull = ref<symbol>()
const pulling = computed(() => pendingPull.value !== undefined)
const networkDialogVisible = ref(false)
const imageReference = ref('')
const pinnedPull = ref('')
const inspecting = ref<ManagedResource | null>(null)
const checking = ref<ManagedResource | null>(null)
const pushing = ref<ManagedResource | null>(null)
const tagging = ref<ManagedResource | null>(null)
const networkForm = ref({ name: '', internal: false, attachable: true })
const actionRunning = ref('')
const cleanup = ref<OperationPlan | null>(null)
const cleanupOptions = { images: 'true', volumes: 'false' }
const cleanupVisible = computed({
  get: () => !!cleanup.value,
  set: (open: boolean) => {
    if (!open) cleanup.value = null
  },
})
const title = computed(() => route.meta.title || '资源')
const endpoint = computed(() => String(route.meta.endpoint || ''))
const isImages = computed(() => endpoint.value === 'images')
const isNetworks = computed(() => endpoint.value === 'networks')
const isVolumes = computed(() => endpoint.value === 'volumes')
const isSystemd = computed(() => endpoint.value === 'systemd')
const search = ref('')
const resourceFocus = computed(() =>
  typeof route.query.resourceId === 'string' ? route.query.resourceId : '',
)
const visibleResources = computed(() =>
  resources.value.filter(
    (resource) =>
      (!resourceFocus.value || resource.id === resourceFocus.value) &&
      (!search.value.trim() ||
        [resource.name, resource.id, resource.version, resource.attributes.tags || '']
          .join(' ')
          .toLowerCase()
          .includes(search.value.trim().toLowerCase())),
  ),
)
let generation = 0
let controller: AbortController | undefined
function clearPrivateData() {
  generation++
  imageJob.value = null
  inspecting.value = null
  checking.value = null
  pushing.value = null
  tagging.value = null
  cleanup.value = null
  controller?.abort()
  resources.value = []
  loading.value = false
  buildDialogVisible.value = false
  pullDialogVisible.value = false
  pendingPull.value = undefined
  networkDialogVisible.value = false
  imageReference.value = ''
  networkForm.value = { name: '', internal: false, attachable: true }
}
onBeforeUnmount(clearPrivateData)
watch(
  () => [authSession.user.value?.subject, authSession.user.value?.isAdministrator],
  () => {
    clearPrivateData()
    if (authSession.user.value?.isAdministrator) void load()
  },
)

function actionsFor(resource: ManagedResource) {
  return (resource.attributes.allowedActions || '')
    .split(',')
    .map((item) => item.trim())
    .filter(Boolean)
}

async function load() {
  const endpoint = route.meta.endpoint
  if (!endpoint) return
  controller?.abort()
  controller = new AbortController()
  const current = ++generation
  loading.value = true
  error.value = ''
  traceId.value = ''
  resources.value = []
  try {
    const value = await apiRequest<ManagedResource[] | { applications: ManagedResource[] }>(
      endpoint,
      { signal: controller.signal },
    )
    if (current !== generation) return
    resources.value = Array.isArray(value) ? value : value.applications
  } catch (reason) {
    if (current !== generation) return
    if (reason instanceof ApiError && [401, 403].includes(reason.status)) clearPrivateData()
    error.value = reason instanceof Error ? reason.message : '读取资源失败'
    traceId.value = reason instanceof ApiError ? reason.problem.traceId || '' : ''
  } finally {
    if (current === generation) loading.value = false
  }
}

watch(pullDialogVisible, (visible) => {
  if (!visible) pinnedPull.value = ''
})

function reviewPull(target: string) {
  if (!checking.value || checking.value.isProtected || pulling.value || !isImages.value) return
  checking.value = null
  pinnedPull.value = target
  pullDialogVisible.value = true
}

async function pullImage() {
  if (pulling.value || !pullDialogVisible.value || !isImages.value) return
  const pinned = pinnedPull.value
  const image = pinned || imageReference.value.trim()
  if (!image) {
    ElMessage.warning('请输入镜像名称，例如 nginx:alpine。')
    return
  }
  const current = Symbol()
  pendingPull.value = current
  try {
    const job = await enqueueOperation('containers', 'pull', null, { image }, false)
    if (current !== pendingPull.value) return
    pullDialogVisible.value = false
    if (!pinned) imageReference.value = ''
    showImageJob(job.id, '已提交拉取任务 · ' + image)
  } catch (reason) {
    if (current !== pendingPull.value) return
    if (
      reason instanceof ApiError &&
      reason.status === 400 &&
      reason.problem.code === 'VALIDATION_FAILED'
    ) {
      ElMessage.error('请检查镜像名称、标签或摘要，并确认仓库在允许列表中。')
      return
    }
    ElMessage.error(reason instanceof Error ? reason.message : '提交失败，请先查看任务记录。')
  } finally {
    if (current === pendingPull.value) pendingPull.value = undefined
  }
}

async function pruneImages() {
  const current = generation
  actionRunning.value = 'prune'
  try {
    const plan = await planOperation('containers', 'prune', null, cleanupOptions)
    if (current !== generation || !isImages.value) return
    if (
      !plan.planHash ||
      !Array.isArray(plan.changes) ||
      !plan.changes.length ||
      new Set(plan.changes).size !== plan.changes.length ||
      !plan.changes.slice(1).every((id) => /^sha256:[0-9a-f]{64}$/.test(id))
    ) {
      ElMessage.error('清理清单不完整，请重新检查。')
      return
    }
    cleanup.value = plan
  } catch (reason) {
    if (current === generation)
      ElMessage.error(reason instanceof Error ? reason.message : '无法获取清理清单')
  } finally {
    actionRunning.value = ''
  }
}

async function confirmCleanup() {
  const current = generation
  const plan = cleanup.value
  if (!plan || plan.changes.length < 2 || actionRunning.value || !isImages.value) return
  cleanup.value = null
  if (!(Date.parse(plan.expiresAtUtc) > Date.now())) {
    ElMessage.warning('清单已过期，请重新检查。')
    return
  }
  actionRunning.value = 'prune'
  try {
    const job = await enqueueOperation(
      'containers',
      'prune',
      null,
      cleanupOptions,
      true,
      plan.planHash,
    )
    if (current === generation) showImageJob(job.id, '清理任务已提交')
  } catch (reason) {
    if (current === generation)
      ElMessage.error(reason instanceof Error ? reason.message : '提交失败，请先查看任务记录。')
  } finally {
    actionRunning.value = ''
  }
}

async function createNetwork() {
  const parameters = {
    name: networkForm.value.name.trim(),
    internal: String(networkForm.value.internal),
    attachable: String(networkForm.value.attachable),
  }
  if (!parameters.name) {
    ElMessage.warning('请输入网络名称。')
    return
  }
  actionRunning.value = 'network-create'
  try {
    const plan = await planOperation('docker', 'network-create', 'new', parameters)
    const job = await enqueueOperation(
      'docker',
      'network-create',
      'new',
      parameters,
      false,
      plan.planHash,
    )
    networkDialogVisible.value = false
    networkForm.value = { name: '', internal: false, attachable: true }
    ElMessage.success(`网络创建任务已提交：${job.id}`)
  } finally {
    actionRunning.value = ''
  }
}

async function deleteNetwork(resource: ManagedResource) {
  const parameters: Record<string, string> = {}
  const plan = await planOperation('docker', 'network-delete', resource.id, parameters)
  await ElMessageBox.confirm(
    [...plan.changes, ...plan.warnings].join('\n'),
    `删除网络 ${resource.name}`,
    { type: 'warning', confirmButtonText: '删除网络', cancelButtonText: '取消' },
  )
  const job = await enqueueOperation(
    'docker',
    'network-delete',
    resource.id,
    parameters,
    true,
    plan.planHash,
  )
  ElMessage.success(`网络删除任务已提交：${job.id}`)
}

async function deleteVolume(resource: ManagedResource) {
  const confirmation = await ElMessageBox.prompt(
    '数据卷中的内容将永久删除，且本操作不提供恢复。请输入数据卷名称确认。',
    `删除数据卷 ${resource.name}`,
    {
      type: 'error',
      confirmButtonText: '永久删除',
      cancelButtonText: '取消',
      inputValidator: (value) => value === resource.name || '输入的数据卷名称不匹配',
    },
  )
  const parameters: Record<string, string> = { confirmationName: confirmation.value }
  const plan = await planOperation('docker', 'volume-delete', resource.id, parameters)
  const job = await enqueueOperation(
    'docker',
    'volume-delete',
    resource.id,
    parameters,
    true,
    plan.planHash,
  )
  ElMessage.success(`数据卷删除任务已提交：${job.id}`)
}

async function changeSystemd(resource: ManagedResource, verb: 'start' | 'stop' | 'restart') {
  const action = `systemd-${verb}`
  const label = verb === 'start' ? '启动' : verb === 'stop' ? '停止' : '重启'
  actionRunning.value = `${resource.id}:${verb}`
  try {
    await ElMessageBox.confirm(
      `${label} ${resource.name}？系统服务状态将在任务中心持续更新。`,
      `${label}系统服务`,
      {
        type: verb === 'start' ? 'info' : 'warning',
        confirmButtonText: `确认${label}`,
      },
    )
    const job = await enqueueOperation('host', action, resource.id, {}, verb !== 'start')
    ElMessage.success(`${label}任务已提交：${job.id}`)
  } finally {
    actionRunning.value = ''
  }
}

onMounted(load)
watch(
  () => route.meta.endpoint,
  () => {
    clearPrivateData()
    search.value = ''
    void load()
  },
)
</script>

<template>
  <div class="resource-page">
    <header class="page-heading">
      <div>
        <span class="panel__eyebrow">MANAGEMENT</span>
        <h1>{{ title }}</h1>
        <p>
          {{
            isImages
              ? '已停止的容器也会占用镜像。清理前可以查看完整清单。'
              : '只有管理员能更改这些资源。'
          }}
        </p>
      </div>
      <el-button :loading="loading" @click="load"
        ><el-icon><RefreshRight /></el-icon>刷新</el-button
      >
      <div v-if="isImages" class="heading-actions">
        <el-button type="primary" :loading="pulling" @click="pullDialogVisible = true"
          ><el-icon><Download /></el-icon>拉取镜像</el-button
        >
        <el-button @click="buildDialogVisible = true">构建镜像</el-button>
        <el-button :loading="actionRunning === 'prune'" @click="pruneImages"
          ><el-icon><Delete /></el-icon>清理悬空镜像</el-button
        >
      </div>
      <div v-if="isNetworks" class="heading-actions">
        <el-button type="primary" @click="networkDialogVisible = true"
          ><el-icon><Plus /></el-icon>创建网络</el-button
        >
      </div>
    </header>
    <el-alert
      v-if="error"
      :title="error"
      type="error"
      :description="traceId ? `追踪号：${traceId}` : undefined"
      show-icon
      :closable="false"
    />
    <div v-if="isImages && imageJob" class="image-job" role="status">
      <span>{{ imageJob.message }}</span>
      <router-link :to="{ name: 'jobs', query: { jobId: imageJob.id } }">查看任务详情</router-link>
      <el-button text size="small" @click="imageJob = null">收起</el-button>
    </div>
    <DockerStorageUsage
      v-if="isImages && !error && authSession.user.value?.isAdministrator"
      :key="authSession.user.value.subject"
      cache-only
    />
    <div class="resource-filter">
      <el-input
        v-model="search"
        placeholder="搜索名称、资源标识或版本"
        clearable
        aria-label="搜索资源"
      />
      <div v-if="resourceFocus" class="resource-focus">
        已按关联资源筛选：<code>{{ resourceFocus }}</code>
        <router-link :to="{ path: route.path }">显示全部</router-link>
      </div>
    </div>
    <section class="panel resource-table-panel" v-loading="loading">
      <el-empty
        v-if="!loading && !error && visibleResources.length === 0"
        :description="
          resourceFocus
            ? '关联资源不存在或已被移除，请显示全部或返回刷新容器详情'
            : '没有可显示的资源'
        "
      />
      <el-table v-else :data="visibleResources" row-key="id">
        <el-table-column prop="name" label="名称" min-width="220" show-overflow-tooltip>
          <template #default="scope">
            <el-button v-if="isImages" link type="primary" @click="inspecting = scope.row"
              >镜像详情</el-button
            >
            {{ scope.row.name }}
          </template>
        </el-table-column>
        <el-table-column prop="type" label="类型" min-width="150" />
        <el-table-column prop="state" label="状态" min-width="120"
          ><template #default="scope"
            ><el-tag effect="plain">{{ scope.row.state }}</el-tag></template
          ></el-table-column
        >
        <el-table-column label="版本 / 镜像" min-width="220" show-overflow-tooltip>
          <template #default="scope">
            {{ isImages ? scope.row.version.slice(0, 19) : scope.row.version }}
          </template>
        </el-table-column>
        <el-table-column v-if="isImages || isNetworks || isVolumes" label="详情" min-width="260">
          <template #default="scope">
            <template v-if="isImages">
              {{ scope.row.attributes.containerCount || '0' }} 个引用 ·
              {{ formatBytes(scope.row.attributes.sizeBytes, '容量未知') }}
              <small v-if="scope.row.attributes.tags" class="resource-detail-time">{{
                scope.row.attributes.tags.split(',').slice(0, 3).join('、')
              }}</small>
              <small v-if="scope.row.attributes.tags?.split(',').length > 3"
                >更多标签见镜像详情。</small
              >
              <small v-if="scope.row.attributes.createdAtUtc" class="resource-detail-time">
                · {{ new Date(scope.row.attributes.createdAtUtc).toLocaleDateString() }}
              </small>
            </template>
            <template v-else-if="isNetworks">
              {{ scope.row.attributes.containerCount || '0' }} 个容器 ·
              {{ scope.row.attributes.internal === 'true' ? '内部网络' : '外部网络' }}
            </template>
            <template v-else>
              {{ scope.row.attributes.referenceCount || '0' }} 个引用 ·
              {{ formatBytes(scope.row.attributes.sizeBytes, '容量未知') }}
            </template>
          </template>
        </el-table-column>
        <el-table-column label="保护" width="110"
          ><template #default="scope"
            ><el-tag :type="scope.row.isProtected ? 'warning' : 'info'" effect="light">{{
              scope.row.isProtected ? '受保护' : '普通'
            }}</el-tag></template
          ></el-table-column
        >
        <el-table-column
          v-if="isSystemd || isImages || isNetworks || isVolumes"
          label="操作"
          :min-width="isImages ? 320 : 210"
          :fixed="wide ? 'right' : false"
        >
          <template #default="scope">
            <el-button
              v-if="isImages"
              text
              type="primary"
              :disabled="scope.row.isProtected"
              @click="tagging = scope.row"
              >添加标签</el-button
            >
            <el-button
              v-if="isImages && scope.row.attributes.moreTags !== 'true'"
              text
              type="primary"
              :disabled="scope.row.isProtected || !scope.row.attributes.tags"
              @click="pushing = scope.row"
              >推送</el-button
            >
            <el-button
              v-if="isImages && scope.row.attributes.moreTags !== 'true'"
              text
              type="primary"
              :disabled="!scope.row.attributes.tags"
              @click="checking = scope.row"
              >检查更新</el-button
            >
            <router-link
              v-if="isImages || isNetworks || isVolumes"
              :to="{ path: '/containers', query: { resourceId: scope.row.id } }"
              >关联容器</router-link
            >
            <el-button
              v-if="actionsFor(scope.row).includes('systemd-start')"
              text
              type="primary"
              :loading="actionRunning === `${scope.row.id}:start`"
              @click="changeSystemd(scope.row, 'start')"
              ><el-icon><VideoPlay /></el-icon>启动</el-button
            >
            <el-button
              v-if="actionsFor(scope.row).includes('systemd-stop')"
              text
              type="danger"
              :loading="actionRunning === `${scope.row.id}:stop`"
              @click="changeSystemd(scope.row, 'stop')"
              ><el-icon><VideoPause /></el-icon>停止</el-button
            >
            <el-button
              v-if="actionsFor(scope.row).includes('systemd-restart')"
              text
              type="primary"
              :loading="actionRunning === `${scope.row.id}:restart`"
              @click="changeSystemd(scope.row, 'restart')"
              ><el-icon><RefreshRight /></el-icon>重启</el-button
            >
            <el-button
              v-if="isNetworks"
              text
              type="danger"
              :disabled="scope.row.isProtected || scope.row.attributes.containerCount !== '0'"
              @click="deleteNetwork(scope.row)"
              ><el-icon><Delete /></el-icon>删除</el-button
            >
            <el-button
              v-if="isVolumes"
              text
              type="danger"
              :disabled="scope.row.isProtected || scope.row.state !== 'Orphaned'"
              @click="deleteVolume(scope.row)"
              ><el-icon><Delete /></el-icon>删除</el-button
            >
          </template>
        </el-table-column>
      </el-table>
    </section>
    <el-dialog
      v-model="cleanupVisible"
      title="清理悬空镜像"
      width="min(680px, 92vw)"
      destroy-on-close
    >
      <template v-if="cleanup">
        <p>{{ cleanup.changes.length > 1 ? cleanup.changes[0] : '没有可清理的悬空镜像。' }}</p>
        <p v-for="warning in cleanup.warnings" :key="warning">{{ warning }}</p>
        <ul v-if="cleanup.changes.length > 1" class="cleanup-ids" aria-label="待清理镜像">
          <li v-for="id in cleanup.changes.slice(1)" :key="id">
            <code>{{ id }}</code>
          </li>
        </ul>
        <p v-if="cleanup.changes.length > 1">仅删除清单中的镜像。共享存储层可能仍被占用。</p>
      </template>
      <template #footer>
        <el-button @click="cleanup = null">关闭</el-button>
        <el-button
          v-if="cleanup && cleanup.changes.length > 1"
          type="danger"
          @click="confirmCleanup"
          >确认清理</el-button
        >
      </template>
    </el-dialog>
    <ImageBuildDialog
      v-if="isImages && buildDialogVisible"
      @submitted="buildSubmitted"
      @close="buildDialogVisible = false"
    />
    <LocalImageDetails
      v-if="isImages && inspecting"
      :key="inspecting.id"
      :image="inspecting"
      @close="inspecting = null"
      @push="pushing = $event"
      @check="checking = $event"
    />
    <ImageUpdateDialog
      v-if="isImages && checking"
      :image="checking"
      :pulling="pulling"
      @pull="reviewPull"
      @close="checking = null"
    />
    <ImageTagDialog
      v-if="isImages && pushing"
      push
      :image="pushing"
      @submitted="showImageJob"
      @close="pushing = null"
    />
    <ImageTagDialog
      v-if="isImages && tagging"
      :image="tagging"
      @submitted="showImageJob"
      @close="tagging = null"
    />
    <el-dialog v-model="pullDialogVisible" title="拉取 OCI 镜像" width="min(520px, 92vw)">
      <template v-if="pinnedPull">
        <p>只下载以下摘要对应的镜像。现有标签和容器保持不变。</p>
        <code style="overflow-wrap: anywhere">{{ pinnedPull }}</code>
      </template>
      <el-form v-else label-position="top" @submit.prevent="pullImage">
        <el-form-item label="镜像名称">
          <el-input
            v-model="imageReference"
            placeholder="例如：docker.io/library/nginx:1.27-alpine"
            autocomplete="off"
            :disabled="pulling"
          />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="pullDialogVisible = false">{{ pulling ? '关闭' : '取消' }}</el-button>
        <el-button type="primary" :loading="pulling" @click="pullImage">提交拉取</el-button>
      </template>
    </el-dialog>
    <el-dialog v-model="networkDialogVisible" title="创建自定义网络" width="min(520px, 92vw)">
      <el-form label-position="top" @submit.prevent="createNetwork">
        <el-form-item label="网络名称">
          <el-input v-model="networkForm.name" placeholder="team-apps" autocomplete="off" />
        </el-form-item>
        <el-form-item label="内部网络">
          <el-switch v-model="networkForm.internal" />
          <span class="form-hint">开启后，容器不能通过此网络访问外部网络。</span>
        </el-form-item>
        <el-form-item label="允许手动接入">
          <el-switch v-model="networkForm.attachable" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="networkDialogVisible = false">取消</el-button>
        <el-button
          type="primary"
          :loading="actionRunning === 'network-create'"
          @click="createNetwork"
          >预检并创建</el-button
        >
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.image-job {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: center;
  padding: 10px 14px;
  border-radius: var(--el-border-radius-base);
  background: var(--el-fill-color-light);
  font-size: var(--el-font-size-base);
}
.image-job span {
  flex: 1 1 220px;
  overflow-wrap: anywhere;
}
.image-job a {
  color: var(--el-color-primary);
}

.cleanup-ids {
  max-height: 35vh;
  overflow: auto;
  overflow-wrap: anywhere;
  list-style: none;
  padding: 0;
}
.cleanup-ids li {
  padding: 6px 0;
  border-bottom: 1px solid var(--el-border-color-lighter);
}

.resource-page {
  display: grid;
  gap: 18px;
  min-width: 0;
}
.resource-filter,
.resource-focus {
  display: grid;
  gap: 8px;
  min-width: 0;
}
.resource-filter > .el-input {
  max-width: 420px;
}
.resource-focus {
  font-size: 12px;
  overflow-wrap: anywhere;
}
.resource-focus code {
  white-space: normal;
}
.resource-page a {
  color: var(--el-color-primary);
}
.resource-table-panel {
  min-height: 280px;
  padding: 14px;
}
.heading-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.heading-actions .el-button + .el-button {
  margin-left: 0;
}
.resource-detail-time {
  color: var(--el-text-color-secondary);
  font-size: 12px;
}
</style>
