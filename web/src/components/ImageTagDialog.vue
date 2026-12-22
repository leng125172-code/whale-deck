<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue'
import { ApiError } from '@/services/apiClient'
import type { ManagedResource } from '@/services/contracts'
import { enqueueOperation, planOperation, type OperationPlan } from '@/services/operations'

const props = defineProps<{ image: ManagedResource; push?: boolean }>()
const emit = defineEmits<{ close: []; submitted: [id: string, message: string] }>()
const action = props.push ? 'image-push' : 'image-tag'
const tags = (props.image.attributes.tags ?? '').split(',').filter(Boolean)
const target = ref(props.push ? (tags[0] ?? '') : '')
const preview = ref<OperationPlan | null>(null)
const error = ref('')
const busy = ref(false)
let active = true
onBeforeUnmount(() => {
  active = false
})
function tagFailure(reason: unknown) {
  if (reason instanceof ApiError) {
    switch (reason.problem.code) {
      case 'AGENT_INVALID_ARGUMENT':
        if (props.push) return '这个标签没有可用的推送配置。请核对 Agent 允许的仓库路径和凭据。'
        return '请检查仓库名和版本号。仓库名用小写，不能使用平台保留名称或未获准的镜像仓库。'
      case 'AGENT_PRECONDITION_FAILED':
        if (props.push) return '推送条件已变化，请刷新镜像列表后重新检查。'
        return '这个标签已被使用，请换一个版本号。'
      case 'AGENT_OPERATION_FORBIDDEN':
        return '源镜像已移除或受保护，请刷新镜像列表。'
    }
  }
  return reason instanceof Error ? reason.message : '添加标签失败，请查看任务记录。'
}
async function submit() {
  if (busy.value || props.image.isProtected) return
  const parameters = { target: target.value.trim() }
  if (!parameters.target) return
  busy.value = true
  error.value = ''
  try {
    const plan = preview.value
    if (!plan) {
      const response = await planOperation('containers', action, props.image.id, parameters)
      if (!response.planHash || !response.changes.length) throw new Error('未收到完整的标签预览。')
      if (active) preview.value = response
      return
    }
    if (!(Date.parse(plan.expiresAtUtc) > Date.now())) throw new Error('预览已过期，请重新检查。')
    const job = await enqueueOperation(
      'containers',
      action,
      props.image.id,
      parameters,
      true,
      plan.planHash,
    )
    if (active) {
      emit(
        'submitted',
        job.id,
        (props.push ? '已提交推送任务 · ' : '已提交标签任务 · ') + parameters.target,
      )
      emit('close')
    }
  } catch (reason) {
    if (active) {
      preview.value = null
      error.value = tagFailure(reason)
    }
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <el-dialog
    :model-value="true"
    :title="push ? '推送镜像' : '添加本地标签'"
    width="min(560px, 92vw)"
    :close-on-click-modal="false"
    :close-on-press-escape="!busy"
    :show-close="!busy"
    @close="emit('close')"
  >
    <div class="tag-summary">
      <p>{{ image.name }}</p>
      <code>{{ image.version }}</code>
      <el-form label-position="top" @submit.prevent>
        <el-form-item v-if="push" label="仓库和标签">
          <el-select v-model="target" :disabled="busy || !!preview" aria-label="仓库和标签">
            <el-option v-for="tag in tags" :key="tag" :value="tag" :label="tag" />
          </el-select>
          <code>{{ target }}</code>
        </el-form-item>
        <el-form-item v-else label="新标签">
          <el-input
            v-model="target"
            :disabled="busy || !!preview"
            maxlength="255"
            placeholder="例如 team/app:1.2.0"
          />
        </el-form-item>
      </el-form>
      <template v-if="preview">
        <p v-for="line in [...preview.changes, ...preview.warnings]" :key="line">{{ line }}</p>
      </template>
      <p v-else-if="push">请选择已配置的目标仓库标签。推送会上传整个镜像，可能覆盖远端同名标签。</p>
      <p v-else>输入仓库名和版本号。已使用的标签不能覆盖。</p>
      <el-alert v-if="error" type="error" :closable="false" :title="error" />
    </div>
    <template #footer>
      <el-button v-if="preview" :disabled="busy" @click="preview = null">修改</el-button>
      <el-button v-else :disabled="busy" @click="emit('close')">取消</el-button>
      <el-button type="primary" :disabled="!target.trim()" :loading="busy" @click="submit">{{
        push ? (preview ? '确认推送' : '检查推送目标') : preview ? '确认添加' : '检查标签'
      }}</el-button>
    </template>
  </el-dialog>
</template>
<style scoped>
.tag-summary {
  overflow-wrap: anywhere;
}
.tag-summary code {
  display: block;
  margin-bottom: 16px;
}
</style>
