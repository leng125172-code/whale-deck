<script setup lang="ts">
import { computed } from 'vue'
import DOMPurify from 'dompurify'
import { marked } from 'marked'
import { tavernCreatorNotesLimit as limit } from '@/services/tavernCharacters'

const props = defineProps<{ source: string; label: string }>()
const html = computed(() => {
  const fragment = DOMPurify.sanitize(
    marked.parse(props.source.slice(0, limit), { async: false }),
    {
      RETURN_DOM_FRAGMENT: true,
      ALLOWED_TAGS: [
        'a',
        'blockquote',
        'br',
        'code',
        'del',
        'details',
        'div',
        'em',
        'h1',
        'h2',
        'h3',
        'h4',
        'h5',
        'h6',
        'hr',
        'i',
        'li',
        'ol',
        'p',
        'pre',
        's',
        'span',
        'strong',
        'summary',
        'table',
        'tbody',
        'td',
        'th',
        'thead',
        'tr',
        'u',
        'ul',
      ],
      ALLOWED_ATTR: ['href', 'title', 'start', 'open'],
      ALLOW_ARIA_ATTR: false,
      ALLOW_DATA_ATTR: false,
      ALLOWED_URI_REGEXP: /^https?:\/\//i,
    },
  )
  if (!fragment) return ''
  for (const link of fragment.querySelectorAll('a[href]')) {
    link.setAttribute('target', '_blank')
    link.setAttribute('rel', 'noopener noreferrer')
  }
  const output = document.createElement('div')
  output.append(fragment)
  return output.innerHTML
})
</script>

<template>
  <section class="tavern-notes-preview" :aria-label="label">
    <!-- Preview insertion uses only the sanitized fragment above. -->
    <!-- eslint-disable-next-line vue/no-v-html -->
    <div class="tavern-notes-preview__body" v-html="html" />
    <p v-if="source.length > limit" class="tavern-notes-preview__limit">
      预览显示前 {{ limit }} 个字符。
    </p>
  </section>
</template>

<style scoped>
.tavern-notes-preview {
  box-sizing: border-box;
  width: 100%;
  margin-top: 8px;
  padding: 12px;
  overflow-x: auto;
  overflow-wrap: anywhere;
  border: 1px solid var(--el-border-color);
  border-radius: var(--el-border-radius-base);
}
.tavern-notes-preview__body :deep(pre) {
  overflow: auto;
  background: var(--el-fill-color-light);
  padding: 8px;
}
.tavern-notes-preview__body :deep(a) {
  color: var(--el-color-primary);
  text-decoration: underline;
}
.tavern-notes-preview__limit {
  margin: 8px 0 0;
  color: var(--el-text-color-secondary);
}
</style>
