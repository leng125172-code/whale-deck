<script setup lang="ts">
import type { SiteExampleForm } from './siteExampleForm'
defineProps<{ editing?: boolean }>()
const form = defineModel<SiteExampleForm>({ required: true })
</script>

<template>
  <el-form-item label="本机端口">
    <el-input-number
      controls-position="right"
      v-model="form.hostPort"
      :min="1024"
      :max="65535"
      :precision="0"
      aria-label="本机端口"
    />
    <small v-if="[8080, 8081, 18080, 18081].includes(form.hostPort)" role="alert" class="reserved">
      这个端口由面板使用，请换一个。
    </small>
    <small v-else>仅绑定 127.0.0.1。</small>
  </el-form-item>
  <el-form-item label="每箱件数">
    <el-input-number
      controls-position="right"
      v-model="form.capacity"
      :min="1"
      :max="999999"
      :precision="0"
      :placeholder="editing ? '保持原值' : ''"
      aria-label="每箱件数"
    />
    <small v-if="editing">留空不改，默认 12 件。</small>
  </el-form-item>
  <el-form-item label="CPU 上限（核）">
    <el-input-number
      controls-position="right"
      v-model="form.cpus"
      :min="0.25"
      :max="4"
      :step="0.25"
      step-strictly
      aria-label="CPU 上限"
    />
  </el-form-item>
  <el-form-item label="内存上限（MiB）">
    <el-input-number
      controls-position="right"
      v-model="form.memoryMb"
      :min="128"
      :max="4096"
      :step="64"
      :precision="0"
      aria-label="内存上限"
    />
  </el-form-item>
</template>

<style scoped>
small {
  display: block;
  width: 100%;
  margin-top: 4px;
  color: var(--el-text-color-secondary);
  line-height: 1.6;
}
small.reserved {
  color: var(--el-color-danger);
}
</style>
