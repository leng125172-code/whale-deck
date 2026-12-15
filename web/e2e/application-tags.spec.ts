import { expect, test, type Page } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

async function open(page: Page) {
  const writes: { path: string; image: string; planHash?: string }[] = []
  const queries: URLSearchParams[] = []
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', async (route) => {
    const req = route.request()
    const url = new URL(req.url())
    const path = url.pathname.split('/api/v1/')[1]
    if (path === 'applications/popular')
      return route.fulfill({
        json: {
          applications: [
            {
              id: 'library-nginx',
              name: 'nginx',
              image: 'library/nginx',
              source: 'xuanyuan',
              templateId: 'nginx-rootless',
              templateVersion: '1',
              version: 'latest',
              description: '',
              installed: false,
            },
          ],
          isStale: false,
        },
      })
    if (path === 'applications/catalog-tags') {
      const params = url.searchParams
      queries.push(params)
      expect(params.get('repository')).toBe('library/nginx')
      expect(params.get('id')).toBe('library-nginx')
      if (params.get('filter') === 'gone') return route.fulfill({ status: 404, json: {} })
      if (params.get('filter') === 'limited')
        return route.fulfill({ json: { status: 'limited', tags: [] } })
      if (params.get('source') === 'local')
        return route.fulfill({ json: { status: 'ok', tags: ['alpine', '1.28'], hasMore: false } })
      const more = params.get('page') === '1'
      return route.fulfill({
        json: {
          status: 'ok',
          tags: more ? ['1.29', '1.30', '1'.repeat(128)] : ['1.26'],
          hasMore: more,
        },
      })
    }
    if (path === 'applications/image-metadata')
      return route.fulfill({
        json: {
          image: req.postDataJSON().image,
          environment: ['SAMPLE_MODE=demo'],
          exposedPorts: ['80/tcp'],
          volumes: [],
          command: [],
          entrypoint: [],
        },
      })
    if (path === 'applications/install/plan' || path === 'applications/install') {
      const body = req.postDataJSON()
      expect(body.parameters.templateId).toBe('nginx-rootless')
      expect(body.parameters.templateVersion).toBe('1')
      writes.push({ path, image: body.parameters.image, planHash: body.planHash })
      return route.fulfill({
        json: path.endsWith('/plan')
          ? { planHash: 'a'.repeat(64), warnings: [], changes: ['安装 ' + body.parameters.image] }
          : { id: 'qa-tags' },
      })
    }
    return route.fulfill({ json: configurationResponse(req.url()) })
  })
  await page.goto('/applications')
  await page.getByText('热门目录', { exact: true }).click()
  await page.locator('.catalog-card').getByRole('button', { name: '安装', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '安装应用', exact: true })
  const image = dialog.locator('.el-form-item').filter({ hasText: 'OCI 镜像' }).getByRole('textbox')
  const click = async (name: string) => dialog.getByRole('button', { name, exact: true }).click()
  const filter = dialog.getByRole('textbox', { name: '筛选镜像标签' })
  return { dialog, image, filter, click, writes, queries }
}
for (const width of [1440, 390, 320])
  test('tag selection through plan and confirmation ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 960 })
    await page.emulateMedia({ colorScheme: width === 390 ? 'dark' : 'light' })
    const { dialog, image, click, writes, queries } = await open(page)
    await expect(image).toHaveValue('library/nginx')
    expect(queries).toHaveLength(0)
    await click('本机标签')
    await click('alpine')
    await expect(image).toHaveValue('library/nginx:alpine')
    expect(queries.map((p) => p.get('source'))).toEqual(['local'])
    await click('分析镜像')
    const env = dialog.getByPlaceholder('KEY=value')
    await expect(env).toHaveValue('SAMPLE_MODE=demo')
    await click('1.28')
    await expect(env).toHaveValue('')
    await expect(dialog.locator('.image-metadata')).toHaveCount(0)
    await env.fill('MANUAL=keep')
    await click('查询 Docker Hub')
    await expect(dialog.getByRole('button', { name: '1.30', exact: true })).toBeVisible()
    await page.screenshot({ path: test.info().outputPath('tags.png') })
    const overflows = await dialog.evaluate((el) =>
      [el, ...el.querySelectorAll('.tags, .tags .el-button')].some(
        (node) => node.scrollWidth > node.clientWidth + 1,
      ),
    )
    expect(overflows).toBe(false)
    await click('下一页')
    await click('1.26')
    await expect(env).toHaveValue('MANUAL=keep')
    await env.fill('')
    await expect(image).toHaveValue('library/nginx:1.26')
    expect(queries.map((p) => p.get('page'))).toEqual(['1', '1', '2'])
    await click('预检并安装')
    const confirmation = page.locator('.el-message-box')
    await expect(confirmation).toContainText('安装 library/nginx:1.26')
    await confirmation.getByRole('button', { name: '安装', exact: true }).click()
    await expect(dialog).not.toBeVisible()
    expect(writes.map((w) => w.image)).toEqual(['library/nginx:1.26', 'library/nginx:1.26'])
    expect(writes[1]?.planHash).toBe('a'.repeat(64))
  })
test('query failures keep selected image and let the operator edit it', async ({ page }) => {
  const { dialog, filter, image, queries, click } = await open(page)
  await click('本机标签')
  await click('alpine')
  await filter.fill('limited')
  await click('查询 Docker Hub')
  await expect(dialog).toContainText('查询次数已达上限')
  await filter.fill('gone')
  await click('查找标签')
  await expect(dialog).toContainText('目录已更新')
  await filter.fill('not/a/tag')
  await click('查找标签')
  await expect(dialog).toContainText('标签只能包含')
  expect(queries).toHaveLength(3)
  await expect(image).toHaveValue('library/nginx:alpine')
  await image.fill('library/nginx:manual')
  await expect(image).toHaveValue('library/nginx:manual')
})
