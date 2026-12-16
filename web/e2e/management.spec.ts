import { platformSessionResponse } from './fixtures/platformSession.mjs'
import { expect, test } from '@playwright/test'

const action =
  'exec_start: dotnet WhaleDeck.Worker.dll --healthcheck ' + 'long-argument-'.repeat(15)
const core = {
  id: 'core',
  name: 'whaledeck-worker',
  image: 'whaledeck-worker:dev',
  state: 'running',
  status: 'Up 2 hours (healthy)',
  isProtected: true,
  protectionLevel: 'ControlPlane',
  labels: { 'com.docker.compose.project': 'whaledeck' },
  ports: [],
  addresses: ['172.19.0.4'],
}
const ordinary = {
  ...core,
  id: 'demo',
  name: 'demo-web',
  isProtected: false,
  labels: { 'com.docker.compose.project': 'whaledeck-app-demo' },
  ports: ['0.0.0.0:8088 → 8080/tcp'],
}
const fixtures: Record<string, unknown> = {
  'containers/usage': {
    items: [],
    sampledAtUtc: new Date().toISOString(),
    isStale: false,
    isTruncated: false,
    skippedCount: 0,
    totalCount: 2,
    intervalSeconds: 6,
  },
  containers: [core, ordinary],
  'containers/core/inspect': {
    id: 'core',
    name: core.name,
    image: core.image,
    environmentNames: [],
    command: [],
    entrypoint: [],
    labels: {},
    ports: [],
    volumes: [],
    networks: ['whaledeck'],
    restartPolicy: 'unless-stopped',
    cpus: 1,
    memoryMb: 512,
    healthCommand: [],
    healthIntervalSeconds: 30,
    healthTimeoutSeconds: 5,
    healthRetries: 3,
  },
  'containers/core/logs': { lines: ['worker ready'], truncated: false },
  'containers/core/stats': { values: {} },
  'containers/update-history': [],
  'containers/events': [
    {
      fingerprint: 'event-1',
      occurredAtUtc: '2026-10-12T08:00:00Z',
      eventType: 'container',
      action,
      image: core.image,
    },
  ],
  applications: [
    {
      id: 'compose:whaledeck',
      name: 'whaledeck',
      type: 'ComposeProject',
      state: 'Running',
      version: core.image,
      isProtected: true,
      attributes: { containerCount: '3' },
    },
    {
      id: 'application:demo',
      name: 'demo',
      type: 'ComposeApplication',
      state: 'Running',
      version: 'nginxinc/nginx-unprivileged:alpine',
      isProtected: false,
      attributes: { composeProject: 'whaledeck-app-demo', containerCount: '1' },
    },
  ],
  'applications/popular': {
    applications: [
      {
        id: 'demo',
        name: 'Demo Web',
        image: 'nginxinc/nginx-unprivileged:alpine',
        version: 'alpine',
        description: '轻量 Web 应用',
        installed: true,
      },
    ],
    isStale: false,
  },
  'applications/installations': [],
}

for (const width of [1440, 320]) {
  for (const colorScheme of ['light', 'dark'] as const) {
    test(`${width}px ${colorScheme}: management controls and full event actions`, async ({
      page,
    }) => {
      const errors: string[] = []
      page.on('pageerror', (error) => errors.push(error.message))
      await page.setViewportSize({ width, height: 1000 })
      await page.emulateMedia({ colorScheme })
      await page.addInitScript(() =>
        sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
      )
      await page.route('**/api/v1/**', (route) =>
        route.fulfill({
          json:
            platformSessionResponse(route.request().url()) ??
            fixtures[new URL(route.request().url()).pathname.replace('/api/v1/', '')] ??
            [],
        }),
      )
      await page.goto('/applications')
      await expect(page.locator('.installed-row')).toHaveCount(2)
      const protectedCard = page.locator('.installed-row').filter({ hasText: '受保护' })
      await expect(protectedCard.getByRole('button')).toHaveCount(1)
      await page.getByRole('textbox', { name: '搜索应用' }).fill('missing')
      await expect(page.getByText('没有匹配的应用')).toBeVisible()
      await page.getByRole('textbox', { name: '搜索应用' }).fill('')
      await page.locator('.app-toolbar .el-radio-button').filter({ hasText: '热门目录' }).click()
      await expect(page.locator('.catalog-card')).toHaveCount(1)
      await page.locator('.app-toolbar .el-radio-button').filter({ hasText: '待更新' }).click()
      await expect(page.getByText('暂无已确认的版本变更')).toBeVisible()
      await page.locator('.app-toolbar .el-radio-button').filter({ hasText: '已安装' }).click()
      await page.screenshot({ path: `test-results/apps-${width}-${colorScheme}.png`, scale: 'css' })
      await page
        .locator('.installed-row')
        .filter({ hasText: 'demo' })
        .getByRole('button', { name: '关联容器', exact: true })
        .click()
      await expect(page.locator('.container-card')).toHaveCount(1)
      await page.goto('/containers')
      await expect(page.locator('.container-card')).toHaveCount(2)
      await expect(
        page
          .locator('.container-card')
          .filter({ has: page.getByText(core.name, { exact: true }) })
          .getByRole('button'),
      ).toHaveCount(1)
      await page.getByRole('textbox', { name: '搜索容器' }).fill('demo-web')
      await expect(page.locator('.container-card')).toHaveCount(1)
      await page.getByRole('textbox', { name: '搜索容器' }).fill('')
      await page.locator('.container-filters .el-radio-button').filter({ hasText: '列表' }).click()
      await expect(page.locator('.container-table .el-table__body-wrapper tr')).toHaveCount(2)
      await page.screenshot({
        path: `test-results/container-list-${width}-${colorScheme}.png`,
        scale: 'css',
      })
      await expect
        .poll(() =>
          page.evaluate(
            () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
          ),
        )
        .toBeLessThanOrEqual(1)
      await page.locator('.container-filters .el-radio-button').filter({ hasText: '卡片' }).click()
      await page
        .locator('.container-card')
        .filter({ has: page.getByText(core.name, { exact: true }) })
        .getByRole('button', { name: '详情', exact: true })
        .click()
      const actionButton = page.locator('.docker-event-action')
      const detail = page.locator('.container-detail')
      await expect(detail).toBeVisible()
      // Visibility can precede the drawer's final transform, including the
      // initial frame with reduced motion. Keep the strict viewport limits.
      await expect
        .poll(() =>
          detail.evaluate((element, viewportWidth) => {
            const bounds = element.getBoundingClientRect()
            const buttons = [...element.querySelectorAll('.container-detail__actions button')]
            return (
              bounds.width > 0 &&
              bounds.x >= 0 &&
              bounds.right <= viewportWidth &&
              buttons.length > 0 &&
              buttons.every((button) => {
                const rect = button.getBoundingClientRect()
                return rect.left >= 0 && rect.right <= viewportWidth
              })
            )
          }, width),
        )
        .toBe(true)
      const details = await page.locator('.container-detail').boundingBox()
      const actionBounds = await page
        .locator('.container-detail__actions button')
        .evaluateAll((elements) =>
          elements.map((element) => ({
            left: element.getBoundingClientRect().left,
            right: element.getBoundingClientRect().right,
          })),
        )
      expect(actionBounds.every((bounds) => bounds.left >= 0 && bounds.right <= width)).toBe(true)
      expect(details!.x).toBeGreaterThanOrEqual(0)
      expect(details!.x + details!.width).toBeLessThanOrEqual(width)
      const labels = await page
        .locator('.container-detail .el-descriptions__label')
        .evaluateAll((elements) =>
          elements.map((element) => ({
            x: element.getBoundingClientRect().x,
            width: element.getBoundingClientRect().width,
          })),
        )
      expect(labels.every((label) => label.x >= 0 && label.width >= 60)).toBe(true)
      await actionButton.scrollIntoViewIfNeeded()
      await expect(actionButton).toHaveAttribute('title', action)
      expect(await actionButton.evaluate((element) => getComputedStyle(element).textOverflow)).toBe(
        'ellipsis',
      )
      await actionButton.click()
      await expect(page.locator('.docker-event-action-full')).toHaveText(action)
      const popup = await page.locator('.el-popover:visible').boundingBox()
      expect(popup!.x).toBeGreaterThanOrEqual(0)
      expect(popup!.x + popup!.width).toBeLessThanOrEqual(width)
      await page.screenshot({
        path: `test-results/events-${width}-${colorScheme}.png`,
        scale: 'css',
      })
      expect(errors).toEqual([])
    })
  }
}

const bundledPurchase = {
  id: 'purchase-list-generator',
  name: '采购单生成器',
  description: '创建采购清单并导出 XLSX；默认使用保留的独立数据卷。',
  image: 'sha256:' + '1'.repeat(64),
  version: '1',
  installed: false,
  source: 'bundled',
  templateId: 'bundled-purchase-list-generator',
  templateVersion: '1',
  available: true,
  defaultPorts: '127.0.0.1:18766:18766/tcp',
  persistentDataTarget: '/var/lib/purchase-list-generator',
}

for (const width of [1440, 390]) {
  for (const available of [true, false]) {
    test(`${width}px bundled procurement: ${available ? 'controlled install' : 'missing image refusal'}`, async ({
      page,
    }) => {
      const errors: string[] = []
      const writes: { path: string; body: Record<string, unknown> }[] = []
      page.on('pageerror', (error) => errors.push(error.message))
      await page.setViewportSize({ width, height: 1000 })
      await page.emulateMedia({ colorScheme: width === 390 ? 'dark' : 'light' })
      await page.addInitScript(() =>
        sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
      )
      await page.route('**/api/v1/**', async (route) => {
        const request = route.request()
        const path = new URL(request.url()).pathname.replace('/api/v1/', '')
        if (request.method() === 'POST') {
          writes.push({ path, body: request.postDataJSON() })
          if (path === 'applications/install/plan')
            return route.fulfill({
              json: {
                planHash: 'fixed-plan',
                changes: ['创建独立应用数据卷'],
                warnings: ['失败后保留数据以供修复'],
                expiresAtUtc: new Date(Date.now() + 60_000).toISOString(),
              },
            })
          if (path === 'applications/install')
            return route.fulfill({ status: 202, json: { id: 'bundled-install-job' } })
          return route.fulfill({ status: 500, json: { title: 'Unexpected mutation' } })
        }
        return route.fulfill({
          json:
            platformSessionResponse(request.url()) ??
            (path === 'applications/popular'
              ? {
                  applications: [
                    {
                      ...bundledPurchase,
                      available,
                      unavailableReason: available
                        ? null
                        : '本机缺少随包镜像，请完成同版本的完整安装。',
                    },
                  ],
                  isStale: true,
                }
              : (fixtures[path] ?? [])),
        })
      })
      await page.goto('/applications')
      await page.locator('.app-toolbar .el-radio-button').filter({ hasText: '热门目录' }).click()
      const card = page.locator('.catalog-card').filter({ hasText: '采购单生成器' })
      await expect(card.getByText('随包应用', { exact: true })).toBeVisible()
      await expect(card).not.toContainText(bundledPurchase.image)
      const install = card.getByRole('button', { name: '安装', exact: true })
      if (available) {
        await install.click()
        const dialog = page.getByRole('dialog', { name: '安装应用', exact: true })
        await expect(dialog.getByText('随包版本使用固定镜像，自动创建独立数据卷。')).toBeVisible()
        await expect(dialog.getByText('OCI 镜像', { exact: true })).toHaveCount(0)
        await expect(dialog.getByText('自动更新', { exact: true })).toHaveCount(0)
        const field = (label: string) =>
          dialog
            .locator('.el-form-item')
            .filter({ has: page.locator('.el-form-item__label', { hasText: label }) })
            .getByRole('textbox')
        await field('应用标识').fill('purchase-team')
        await expect(field('端口映射')).toHaveValue(bundledPurchase.defaultPorts)
        await page.screenshot({
          path: `test-results/bundled-purchase-${width}-install.png`,
          scale: 'css',
        })
        await dialog.getByRole('button', { name: '预检并安装', exact: true }).click()
        await expect(page.getByText('创建独立应用数据卷')).toBeVisible()
        expect(writes.map((write) => write.path)).toEqual(['applications/install/plan'])
        await page
          .locator('.el-message-box')
          .getByRole('button', { name: '安装', exact: true })
          .click()
        await expect(page.getByText('安装任务已提交：bundled-install-job')).toBeVisible()
        await expect(dialog).not.toBeVisible()
        expect(writes.map((write) => write.path)).toEqual([
          'applications/install/plan',
          'applications/install',
        ])
        expect(writes[0]!.body.parameters).toEqual(
          expect.objectContaining({
            slug: 'purchase-team',
            catalogAppId: 'purchase-team',
            image: bundledPurchase.image,
            templateId: bundledPurchase.templateId,
            templateVersion: '1',
            ports: bundledPurchase.defaultPorts,
            autoupdate: 'false',
          }),
        )
        expect(writes[1]!.body).toEqual(
          expect.objectContaining({
            parameters: writes[0]!.body.parameters,
            confirmed: true,
            planHash: 'fixed-plan',
          }),
        )
      } else {
        await expect(card.getByRole('status')).toContainText('本机缺少随包镜像')
        await expect(install).toBeDisabled()
        await expect(page.getByRole('dialog', { name: '安装应用', exact: true })).toHaveCount(0)
        await page.screenshot({
          path: `test-results/bundled-purchase-${width}-unavailable.png`,
          scale: 'css',
        })
        expect(writes).toEqual([])
      }
      expect(
        await page.evaluate(
          () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
        ),
      ).toBeLessThanOrEqual(1)
      expect(errors).toEqual([])
    })
  }
}

for (const width of [1440, 390]) {
  test(`${width}px local site example uses pinned image, resource limits and staged settings`, async ({
    page,
  }) => {
    const entry = {
      id: 'packing-node',
      name: '装箱计算器 · Node / Vue',
      description: '网站示例',
      source: 'site-example',
      templateId: 'bundled-packing-node',
      version: '24.15.0',
      templateVersion: '24.15.0',
      image: 'sha256:' + '2'.repeat(64),
      installed: false,
      available: true,
      defaultPorts: '127.0.0.1:18772:8080/tcp',
      defaultCpus: 0.5,
      defaultMemoryMiB: 192,
    }
    const writes: { path: string; body: Record<string, unknown> }[] = []
    await page.setViewportSize({ width, height: 960 })
    await page.emulateMedia({ colorScheme: width === 390 ? 'dark' : 'light' })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    await page.route('**/api/v1/**', async (route) => {
      const request = route.request()
      const path = new URL(request.url()).pathname.replace('/api/v1/', '')
      if (request.method() === 'POST') {
        writes.push({ path, body: request.postDataJSON() })
        if (path === 'secrets/stage') return route.fulfill({ json: { token: 'example-ticket' } })
        if (path === 'applications/install/plan')
          return route.fulfill({
            json: { planHash: 'example-plan', changes: ['仅本机访问'], warnings: [] },
          })
        if (path === 'applications/install')
          return route.fulfill({ status: 202, json: { id: 'example-job' } })
        return route.fulfill({ status: 500, json: { title: 'Unexpected mutation' } })
      }
      return route.fulfill({
        json:
          platformSessionResponse(request.url()) ??
          (path === 'applications/popular'
            ? {
                applications: [
                  entry,
                  {
                    ...entry,
                    id: 'unavailable',
                    name: '未安装镜像',
                    available: false,
                    unavailableReason: '缺少示例镜像',
                  },
                ],
                isStale: false,
              }
            : (fixtures[path] ?? [])),
      })
    })
    await page.goto('/applications')
    await page.locator('.app-toolbar .el-radio-button').filter({ hasText: '热门目录' }).click()
    await expect(
      page.locator('.catalog-card').filter({ hasText: '未安装镜像' }).getByRole('button'),
    ).toBeDisabled()
    const card = page.locator('.catalog-card').filter({ hasText: entry.name })
    await expect(card).not.toContainText(entry.image)
    await card.getByRole('button', { name: '安装' }).click()
    const dialog = page.getByRole('dialog', { name: '安装应用' })
    await expect(dialog).not.toContainText('数据卷')
    await expect(dialog).not.toContainText('环境变量')
    await expect(dialog).not.toContainText('自动更新')
    const number = (label: string) =>
      dialog.locator('.el-form-item').filter({ hasText: label }).getByRole('spinbutton')
    const submit = dialog.getByRole('button', { name: '预检并安装' })
    await expect(number('本机端口')).toHaveValue('18772')
    await number('本机端口').fill('8081')
    await number('本机端口').blur()
    await expect(submit).toBeDisabled()
    for (const [field, value] of [
      ['本机端口', '28772'],
      ['每箱件数', '25'],
      ['CPU 上限', '0.75'],
      ['内存上限', '256'],
    ] as const) {
      await number(field).fill(value)
      await number(field).blur()
    }
    await expect(submit).toBeEnabled()
    expect(await dialog.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBeTruthy()
    await page.screenshot({ path: test.info().outputPath('runtime-install.png'), scale: 'css' })
    await submit.click()
    await page.locator('.el-message-box').getByRole('button', { name: '安装', exact: true }).click()
    await expect(page.getByText('安装任务已提交：example-job')).toBeVisible()
    expect(writes.map((write) => write.path)).toEqual([
      'secrets/stage',
      'applications/install/plan',
      'applications/install',
    ])
    expect(writes[0]!.body).toEqual({
      value: 'BOX_CAPACITY=25',
      generate: false,
      kind: 'environment',
    })
    expect(writes[1]!.body.parameters).toEqual(
      expect.objectContaining({
        slug: entry.id,
        image: entry.image,
        ports: '127.0.0.1:28772:8080/tcp',
        cpus: '0.75',
        memoryMb: '256',
        templateId: entry.templateId,
        templateVersion: entry.version,
        inputTicket: 'example-ticket',
        inputKind: 'environment',
        autoupdate: 'false',
      }),
    )
    expect(writes[2]!.body).toEqual(
      expect.objectContaining({
        parameters: writes[1]!.body.parameters,
        planHash: 'example-plan',
        confirmed: true,
      }),
    )
    expect(JSON.stringify(writes.slice(1))).not.toContain('BOX_CAPACITY')
  })
}

test('closing an install discards its late preview without disturbing the next form', async ({
  page,
}) => {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  let release!: () => void
  const gate = new Promise<void>((resolve) => {
    release = resolve
  })
  const installs: string[] = []
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname.split('/api/v1/')[1]!
    if (path === 'applications/install/plan') {
      const slug = request.postDataJSON().parameters.slug
      if (slug === 'first') await gate
      return route.fulfill({ json: { planHash: slug, changes: [slug], warnings: [] } })
    }
    if (path === 'applications/install') {
      installs.push(request.postDataJSON().parameters.slug)
      return route.fulfill({ status: 202, json: { id: 'new-install' } })
    }
    return route.fulfill({
      json:
        platformSessionResponse(request.url()) ??
        (path === 'applications/popular' ? { applications: [], isStale: false } : []),
    })
  })
  await page.goto('/applications')
  const dialog = page.getByRole('dialog', { name: '安装应用' })
  const open = async (slug: string) => {
    await page.getByRole('button', { name: '自定义安装' }).click()
    await dialog.getByPlaceholder('my-app', { exact: true }).fill(slug)
    await dialog.getByLabel('OCI 镜像').fill('nginx:alpine')
  }
  const submit = dialog.getByRole('button', { name: '预检并安装' })
  await open('first')
  const pending = page.waitForRequest('**/applications/install/plan')
  await submit.click()
  await pending
  await expect(dialog.getByPlaceholder('my-app', { exact: true })).toBeDisabled()
  await dialog.getByRole('button', { name: '取消' }).click()
  await expect(dialog).not.toBeVisible()
  await open('second')
  await expect(submit).toBeEnabled()
  const done = page.waitForResponse('**/applications/install/plan')
  release()
  await done
  await submit.click()
  const confirm = page.locator('.el-message-box')
  await expect(confirm).toContainText('second')
  await confirm.getByRole('button', { name: '安装', exact: true }).click()
  await expect(dialog).not.toBeVisible()
  expect(installs).toEqual(['second'])
})
