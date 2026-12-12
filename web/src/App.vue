<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { RouterView, useRouter } from 'vue-router'
import { ElConfigProvider } from 'element-plus'
import zhCn from 'element-plus/es/locale/lang/zh-cn'
import BootScreen from '@/components/BootScreen.vue'
import { authSession } from '@/services/authSession'

const minimumBootDuration = 3000
const router = useRouter()
const isBooting = ref(true)

onMounted(async () => {
  await Promise.all([
    authSession.initialize(),
    router.isReady(),
    new Promise((resolve) => window.setTimeout(resolve, minimumBootDuration)),
  ])

  isBooting.value = false
})
</script>

<template>
  <el-config-provider :locale="zhCn">
    <RouterView v-slot="{ Component }">
      <Transition name="boot-fade" mode="out-in">
        <BootScreen v-if="isBooting" key="boot" />
        <component :is="Component" v-else />
      </Transition>
    </RouterView>
  </el-config-provider>
</template>
