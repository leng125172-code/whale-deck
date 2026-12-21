<script setup lang="ts">
import { watch } from 'vue'
import { useRouter } from 'vue-router'
import { authSession } from '@/services/authSession'
import { rememberFileBrowserLocation } from '@/services/fileBrowserLocation'
import { mutationLabel, mutationState } from '@/services/fileMutations'
import { createWebsiteContent, type WebsiteContentTarget } from '@/services/websiteContent'

const props = defineProps<{ target: WebsiteContentTarget; disabled: boolean }>()
const emit = defineEmits<{ locked: [value: boolean]; failure: [reason: unknown] }>()
const router = useRouter()
const content = createWebsiteContent(
  () => props.target,
  () => props.disabled,
  (reason) => emit('failure', reason),
)
const {
  candidate,
  plan,
  frozen,
  intent,
  observed,
  checked,
  busy,
  error,
  message,
  publicDirectory,
  publicPath,
  administrator,
  locked,
  expired,
  canConfirm,
} = content
watch(locked, (value) => emit('locked', value), { immediate: true, flush: 'sync' })
function openFiles(task = false, migration = false) {
  if (
    !administrator.value ||
    busy.value ||
    frozen.value ||
    plan.value ||
    (migration && (props.disabled || !observed.value.length || locked.value)) ||
    (!task && !migration && (!publicDirectory.value || locked.value))
  )
    return
  rememberFileBrowserLocation(authSession.user.value?.subject, {
    rootId: props.target.contentRootId,
    path: migration
      ? props.target.siteId.replace(/-/g, '')
      : publicDirectory.value
        ? publicPath.value
        : '',
  })
  void router.push(
    task && intent.value ? { path: '/files', query: { operationId: intent.value.id } } : '/files',
  )
}
</script>

<template>
  <section class="website-content-preparation" aria-label="内容准备">
    <h3>准备公开内容</h3>
    <p>{{ message }}</p>
    <p>
      新目录按确认的 0755 创建，首页可单独确认设为
      0644，允许本机其他用户读取公开内容。现有目录和其他文件的权限、所有者与内容均保留。
    </p>
    <el-alert v-if="error" :title="error" type="error" :closable="false" />
    <ul v-if="observed.length">
      <li v-for="item in observed" :key="item.path">
        <code>{{ item.path }}</code> · 当前权限 {{ item.entry.mode }}
      </li>
    </ul>
    <div class="website-content-actions">
      <el-button :disabled="!administrator || locked" :loading="busy" @click="content.probe()"
        >核对内容准备</el-button
      >
      <el-button v-if="candidate" :disabled="disabled || locked" @click="content.prepare()"
        >预览{{ mutationLabel(candidate.kind) }}</el-button
      >
      <el-button v-if="publicDirectory" :disabled="disabled || locked" @click="openFiles()"
        >打开网站内容目录</el-button
      >
      <el-button
        v-if="observed.length && target.contentRootId === 'whaledeck.files.sites'"
        :disabled="disabled || locked"
        @click="openFiles(false, true)"
        >迁移网站文件</el-button
      >
    </div>
    <section v-if="plan" aria-label="内容操作确认">
      <h4>{{ mutationLabel(plan.command.kind) }}预览</h4>
      <p>
        目标：<code>{{ plan.command.target?.path || plan.command.source?.path }}</code> · 权限
        {{ plan.command.mode }}
      </p>
      <p>{{ plan.warning }}</p>
      <p>
        目标条件：<code>{{
          plan.command.expectedVersion === 'ABSENT' ? '目标须不存在' : plan.command.expectedVersion
        }}</code>
      </p>
      <p>到期时间：{{ new Date(plan.expiresAtUtc).toLocaleString() }}</p>
      <p v-if="expired">计划已过期，不能再提交。</p>
      <el-checkbox v-if="!frozen" v-model="checked" :disabled="busy || expired"
        >确认只执行以上内容操作</el-checkbox
      >
      <div class="website-content-actions">
        <el-button v-if="!frozen" type="primary" :disabled="!canConfirm" @click="content.confirm()"
          >确认内容操作</el-button
        >
        <el-button v-if="!frozen" :disabled="busy" @click="content.dismiss()"
          >关闭内容预览</el-button
        >
        <template v-else
          ><p role="status">原内容操作确认未核实，请查询原登记；不会自动重发，也不能跳到下一步。</p>
          <el-button :disabled="busy" @click="content.resolve()"
            >查询原内容登记</el-button
          ></template
        >
      </div>
    </section>
    <section v-if="intent" aria-label="内容操作任务">
      <h4>{{ mutationLabel(intent.command.kind) }} · {{ mutationState(intent.state) }}</h4>
      <p>
        任务编号：<code>{{ intent.id }}</code>
      </p>
      <p v-if="intent.resultCode">结果代码：{{ intent.resultCode }}</p>
      <p v-if="intent.state === 'Unknown'">
        结果未知，保留原任务与锁；核实前不重新创建目录或修改权限。
      </p>
      <div class="website-content-actions">
        <el-button :disabled="busy" @click="content.query()">查询原内容任务</el-button
        ><el-button :disabled="busy || !!plan || !!frozen" @click="openFiles(true)"
          >在文件管理中查看原操作</el-button
        >
      </div>
    </section>
    <p>这些检查只核对文件元数据。公开站点的实际读取与 HTTP 可达性，仍须发布验收。</p>
  </section>
</template>

<style scoped>
.website-content-preparation {
  margin-top: 20px;
  border-top: 1px solid var(--el-border-color);
  overflow-wrap: anywhere;
}
.website-content-preparation p {
  color: var(--el-text-color-secondary);
  line-height: 1.7;
}
.website-content-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
}
.website-content-actions .el-button + .el-button {
  margin-left: 0;
}
</style>
