<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { ApiError, apiRequest } from '@/services/apiClient'
import type { ManagedResource } from '@/services/contracts'
import { enqueueOperation, planOperation, type OperationPlan } from '@/services/operations'

const emit = defineEmits<{ close: []; submitted: [id: string, target: string] }>()
const recipes = ref<ManagedResource[]>([])
const recipeId = ref('')
const selected = computed(() => recipes.value.find((item) => item.id === recipeId.value))
const target = ref('')
const preview = ref<OperationPlan | null>(null)
const error = ref('')
const loading = ref(true)
const busy = ref(false)
const controller = new AbortController()
onBeforeUnmount(() => controller.abort())
onMounted(async () => {
  try {
    recipes.value = await apiRequest<ManagedResource[]>('images/builds', {
      signal: controller.signal,
    })
    recipeId.value = recipes.value[0]?.id ?? ''
  } catch {
    error.value = '无法读取构建包列表，请检查 Agent 是否可用。'
  } finally {
    loading.value = false
  }
})

async function submit() {
  if (busy.value || !selected.value || !target.value.trim()) return
  const source = selected.value
  const params = { target: target.value.trim() }
  busy.value = true
  error.value = ''
  try {
    const plan = preview.value
    if (!plan) {
      const next = await planOperation('containers', 'image-build', source.id, params)
      if (!next.planHash || !next.changes.length || !(Date.parse(next.expiresAtUtc) > Date.now())) {
        error.value = '没有收到有效的构建计划，请重新检查。'
        return
      }
      preview.value = next
      return
    }
    if (!(Date.parse(plan.expiresAtUtc) > Date.now())) {
      preview.value = null
      error.value = '计划已过期，请重新检查。'
      return
    }
    const job = await enqueueOperation(
      'containers',
      'image-build',
      source.id,
      params,
      true,
      plan.planHash,
    )
    if (!controller.signal.aborted) {
      emit('submitted', job.id, params.target)
      emit('close')
    }
  } catch (reason) {
    error.value = preview.value
      ? '未能确认任务是否已提交，请先查看任务记录。'
      : reason instanceof ApiError && reason.problem.code === 'AGENT_PRECONDITION_FAILED'
        ? '本地已有这个标签，请换一个版本号。'
        : '无法生成构建计划，请核对标签、构建包和 SHA-256。'
    preview.value = null
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <el-dialog
    :model-value="true"
    title="构建镜像"
    width="min(560px,94vw)"
    :close-on-click-modal="false"
    @close="emit('close')"
  >
    <div class="build-preview">
      <p v-if="loading">正在读取构建包…</p>
      <p v-else-if="!recipes.length && !error">
        没有可用的构建包。请先在主机上登记构建包及其 SHA-256。
      </p>
      <el-form v-else-if="recipes.length" label-position="top" @submit.prevent>
        <el-form-item label="构建包">
          <el-select v-model="recipeId" aria-label="构建包" :disabled="busy || !!preview">
            <el-option v-for="item in recipes" :key="item.id" :label="item.name" :value="item.id" />
          </el-select>
        </el-form-item>
        <el-form-item label="本地标签">
          <el-input
            v-model="target"
            :disabled="busy || !!preview"
            maxlength="255"
            placeholder="例如 team/site:1.0"
          />
        </el-form-item>
        <template v-if="preview">
          <p v-for="line in [...preview.changes, ...preview.warnings]" :key="line">{{ line }}</p>
        </template>
        <p v-else-if="selected">
          构建包 SHA-256<br /><code>{{ selected.version }}</code>
        </p>
      </el-form>
      <el-alert v-if="error" :title="error" type="error" :closable="false" />
    </div>
    <template #footer>
      <el-button v-if="preview" :disabled="busy" @click="preview = null">修改</el-button>
      <el-button v-else @click="emit('close')">关闭</el-button>
      <el-button
        v-if="selected"
        type="primary"
        :disabled="!target.trim()"
        :loading="busy"
        @click="submit"
        >{{ preview ? '确认构建' : '检查构建包' }}</el-button
      >
    </template>
  </el-dialog>
</template>
<style scoped>
.build-preview {
  overflow-wrap: anywhere;
}
</style>
