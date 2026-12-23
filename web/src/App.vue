<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { RouterView, useRouter } from 'vue-router'
import { ElConfigProvider } from 'element-plus'
import zhCn from 'element-plus/es/locale/lang/zh-cn'
import BootScreen from '@/components/BootScreen.vue'
import { authSession } from '@/services/authSession'

const minimumBootDuration = 3000
const router = useRouter()
const isBooting = ref(true)

const bootIssue = ref<'slow' | 'failed'>()
let slowTimer: number | undefined
let minimumTimer: number | undefined
function clearTimers() {
  window.clearTimeout(slowTimer)
  window.clearTimeout(minimumTimer)
}
onBeforeUnmount(clearTimers)

onMounted(async () => {
  slowTimer = window.setTimeout(() => (bootIssue.value = 'slow'), 15000)
  try {
    await Promise.all([
      authSession.initialize(),
      router.isReady(),
      new Promise<void>((resolve) => {
        minimumTimer = window.setTimeout(resolve, minimumBootDuration)
      }),
    ])
    isBooting.value = false
  } catch {
    bootIssue.value = 'failed'
  } finally {
    clearTimers()
  }
})
</script>

<template>
  <el-config-provider :locale="zhCn">
    <RouterView v-slot="{ Component }">
      <Transition name="boot-fade" mode="out-in">
        <BootScreen v-if="isBooting" key="boot" :issue="bootIssue" />
        <component :is="Component" v-else />
      </Transition>
    </RouterView>
  </el-config-provider>
</template>
