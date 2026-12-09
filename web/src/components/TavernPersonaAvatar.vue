<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { apiUrl } from '@/services/apiClient'

const props = defineProps<{
  id: string
  version: number
  enabled: boolean
  name: string
  alt: string
}>()
const media = window.matchMedia('(prefers-reduced-motion: reduce)')
const still = ref(media.matches)
const failed = ref(false)
function motion() {
  still.value = media.matches
}
media.addEventListener('change', motion)
onBeforeUnmount(() => media.removeEventListener('change', motion))
watch(
  () => [props.id, props.version, props.enabled, still.value],
  () => {
    failed.value = false
  },
)
const url = computed(() =>
  props.enabled &&
  props.version > 0 &&
  /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(props.id)
    ? apiUrl(
        '/tavern/personas/' +
          props.id +
          '/avatar.png?' +
          new URLSearchParams({ version: String(props.version), still: String(still.value) }),
      )
    : '',
)
function broken(event: Event) {
  if ((event.target as HTMLImageElement).getAttribute('src') === url.value) failed.value = true
}
</script>

<template>
  <span class="persona-avatar">
    <img
      v-if="url && !failed"
      :key="url"
      :src="url"
      :alt="alt"
      loading="lazy"
      decoding="async"
      @error="broken"
    />
    <span v-else aria-hidden="true">{{ Array.from(name.trim())[0] || '我' }}</span>
  </span>
</template>

<style scoped>
.persona-avatar {
  display: inline-flex;
  flex: 0 0 3rem;
  width: 3rem;
  height: 3rem;
  align-items: center;
  justify-content: center;
  overflow: hidden;
  border-radius: 50%;
  background: var(--el-fill-color);
  color: var(--el-text-color-secondary);
}
.persona-avatar img {
  width: 100%;
  height: 100%;
  object-fit: cover;
}
</style>
