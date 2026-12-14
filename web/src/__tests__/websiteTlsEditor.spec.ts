import { afterEach, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import { mount, flushPromises } from '@vue/test-utils'
import { ElButton, ElCheckbox, ElFormItem, ElOption, ElSelect } from 'element-plus'
import WebsiteTlsEditor from '@/components/WebsiteTlsEditor.vue'

vi.mock('@/services/authSession', () => ({
  authSession: { authenticated: ref(true), user: ref({ subject: 'owner', isAdministrator: true }) },
}))
vi.mock('@/services/websiteCertificates', () => ({
  websiteCertificates: {
    list: vi.fn<typeof import('@/services/websiteCertificates').websiteCertificates.list>(
      async () => ({ items: [], nextAfter: null }),
    ),
  },
}))
const wrappers: ReturnType<typeof mount>[] = []
afterEach(() => wrappers.splice(0).forEach((wrapper) => wrapper.unmount()))
it('shows the saved HTTPS listener and emits a changed selection with the production component registrations', async () => {
  const http = { address: '127.0.0.1', port: 8088 }
  const https = { address: '127.0.0.1', port: 8443 }
  const selected = {
    certificateId: '33333333-3333-4333-8333-333333333333',
    certificateVersion: 2,
    listeners: [http],
  }
  const wrapper = mount(WebsiteTlsEditor, {
    props: { modelValue: selected, listeners: [http, https], supported: true, disabled: false },
    global: { components: { ElButton, ElCheckbox, ElFormItem, ElOption, ElSelect } },
  })
  wrappers.push(wrapper)
  await flushPromises()
  const choices = wrapper.findAll('input[type="checkbox"]')
  expect((choices[1]!.element as HTMLInputElement).checked).toBe(true)
  await choices[2]!.setValue(true)
  expect(wrapper.emitted('update:modelValue')?.[0]?.[0]).toEqual({
    ...selected,
    listeners: [http, https],
  })
})
