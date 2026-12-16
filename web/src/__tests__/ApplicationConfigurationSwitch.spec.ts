import { expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus, { ElMessageBox } from 'element-plus'
import Editor from '@/components/applications/ApplicationConfigurationEditor.vue'

const enqueue = vi.hoisted(() => vi.fn<() => Promise<{ id: string }>>())
vi.mock('@/services/authSession', () => ({
  authSession: { user: { value: { subject: 'owner', isAdministrator: true } } },
}))
vi.mock('@/services/operations', () => ({
  enqueueOperation: enqueue,
  stageSecret: async () => ({ token: 'test' }),
}))
vi.mock('@/services/apiClient', () => ({
  apiRequest: async (path: string) =>
    path.endsWith('/plan')
      ? { changes: ['test'], warnings: [], planHash: 'test' }
      : {
          resourceId: decodeURIComponent(path.split('=')[1]!),
          fingerprint: 'test',
          dependencies: [],
          environmentNames: [],
          services: [
            {
              name: 'app',
              image: 'example',
              ports: [],
              networks: [],
              mounts: [],
              cpus: 0.5,
              memoryMb: 192,
            },
          ],
          siteExample: { name: 'example', version: '1', hostPort: 18771, state: 'Stopped' },
        },
}))

it('a late submission cannot close another application or enable its pending submit button', async () => {
  const confirm = vi
    .spyOn(ElMessageBox, 'confirm')
    .mockResolvedValue('confirm' as Awaited<ReturnType<typeof ElMessageBox.confirm>>)
  const replies: Array<(job: { id: string }) => void> = []
  enqueue.mockImplementation(() => new Promise((resolve) => replies.push(resolve)))
  const wrapper = mount(Editor, {
    props: { resourceId: 'application:first', modelValue: true },
    global: {
      plugins: [ElementPlus],
      stubs: { ElDialog: { template: '<div><slot/><slot name="footer"/></div>' } },
    },
  })
  try {
    const button = () => wrapper.findAll('button').find((b) => b.text() === '预检并提交')!
    const submit = async () => {
      await flushPromises()
      await wrapper
        .findAll('.el-radio-button')
        .find((b) => b.text() === '保存并重部署')!
        .get('input')
        .setValue(true)
      await button().trigger('click')
      await flushPromises()
    }
    await submit()
    expect(replies.length).toBe(1)
    await wrapper.setProps({ resourceId: 'application:second' })
    await submit()
    expect(replies.length).toBe(2)
    replies[0]!({ id: 'old' })
    await flushPromises()
    expect(wrapper.emitted('submitted')).toBeUndefined()
    expect(wrapper.emitted('update:modelValue')).toBeUndefined()
    expect(button().classes()).toContain('is-loading')
    replies[1]!({ id: 'new' })
    await flushPromises()
    expect(wrapper.emitted('submitted')).toEqual([['new']])
  } finally {
    wrapper.unmount()
    confirm.mockRestore()
  }
})
