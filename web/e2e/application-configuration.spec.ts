import { expect, test } from '@playwright/test'
import { configurationResponse, configurationSnapshot } from './fixtures/configuration.mjs'

test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', (route) =>
    route.fulfill({ json: configurationResponse(route.request().url()) }),
  )
})

for (const width of [1440, 1045, 390, 320])
  for (const colorScheme of ['light', 'dark'] as const)
    test(`${width}px ${colorScheme}: configuration form, dense overrides and footer fit`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 1000 })
      await page.emulateMedia({ colorScheme })
      await page.goto('/applications?configure=application%3Ademo')
      const dialog = page.getByRole('dialog', { name: '应用参数', exact: true })
      await expect(dialog.getByRole('spinbutton', { name: 'app CPU 上限' })).toBeVisible()
      await dialog.getByRole('tab', { name: 'sidecar', exact: true }).click()
      await expect(dialog.getByRole('spinbutton', { name: 'sidecar CPU 上限' })).toBeVisible()
      await dialog.getByRole('tab', { name: 'app', exact: true }).click()
      await dialog.getByRole('button', { name: '添加挂载', exact: true }).first().click()
      await dialog.getByRole('button', { name: '添加环境覆盖', exact: true }).click()
      await dialog.getByRole('textbox', { name: '环境变量 1 名称' }).fill('NEW')
      await dialog.getByRole('textbox', { name: '环境变量 1 新值' }).fill('value\nsecond line')
      await expect(dialog.getByRole('button', { name: '预检并提交', exact: true })).toBeVisible()
      const bounds = await dialog.evaluate((element) => ({
        right: element.getBoundingClientRect().right,
        left: element.getBoundingClientRect().left,
        bodyScroll: element.querySelector('.configuration-editor')!.scrollWidth,
        bodyWidth: element.querySelector('.configuration-editor')!.clientWidth,
        page: document.documentElement.scrollWidth,
        viewport: innerWidth,
      }))
      expect(bounds.left).toBeGreaterThanOrEqual(0)
      expect(bounds.right).toBeLessThanOrEqual(width + 1)
      expect(bounds.bodyScroll).toBeLessThanOrEqual(bounds.bodyWidth + 1)
      expect(bounds.page).toBeLessThanOrEqual(bounds.viewport + 1)
      await dialog.getByRole('button', { name: '取消', exact: true }).click()
      await expect(dialog).not.toBeVisible()
      expect(
        await page
          .locator('.installed-row')
          .last()
          .getByRole('button', { name: '参数', exact: true })
          .count(),
      ).toBe(0)
    })

for (const apply of [false, true])
  test(`${apply ? 'redeploy' : 'save only'}: confirmed submission stages the full candidate, not job plaintext`, async ({
    page,
  }) => {
    let candidate: Record<string, unknown> | null = null
    let queued: Record<string, unknown> | null = null
    await page.route('**/api/v1/secrets/stage', (route) => {
      candidate = JSON.parse(route.request().postDataJSON().value)
      return route.fulfill({ json: configurationResponse(route.request().url()) })
    })
    await page.route('**/api/v1/applications/configure', (route) => {
      queued = route.request().postDataJSON()
      return route.fulfill({ json: configurationResponse(route.request().url()) })
    })
    await page.goto('/applications?configure=application%3Ademo')
    const dialog = page.getByRole('dialog', { name: '应用参数', exact: true })
    await dialog.getByRole('spinbutton', { name: 'app CPU 上限' }).fill('1.5')
    await dialog.getByRole('button', { name: '添加环境覆盖', exact: true }).click()
    await dialog.getByRole('textbox', { name: '环境变量 1 名称' }).fill('LITERAL')
    await dialog.getByRole('textbox', { name: '环境变量 1 新值' }).fill('$BASE "quote"\n中文')
    if (apply) await dialog.getByText('保存并重部署', { exact: true }).click()
    await dialog.getByRole('button', { name: '预检并提交', exact: true }).click()
    const confirmation = page.getByRole('dialog', {
      name: apply ? '保存配置并重部署' : '仅保存配置',
      exact: true,
    })
    await expect(confirmation).toBeVisible()
    expect(queued).toBeNull()
    await confirmation.getByRole('button', { name: '确认提交', exact: true }).click()
    await expect(dialog).not.toBeVisible()
    expect(candidate).toMatchObject({
      services: { app: { cpus: 1.5 } },
      environment: { set: { LITERAL: '$BASE "quote"\n中文' } },
      apply,
    })
    expect(queued).toMatchObject({
      parameters: {
        slug: 'demo',
        inputTicket: 'b'.repeat(64),
        inputKind: 'environment',
        expectedFingerprint: 'a'.repeat(64),
      },
      confirmed: true,
      planHash: 'c'.repeat(64),
    })
    expect(JSON.stringify(queued)).not.toContain('LITERAL')
    expect(JSON.stringify(queued)).not.toContain('cpus')
  })

test('canceling confirmation never enqueues and reopening clears entered values', async ({
  page,
}) => {
  let queued = 0
  page.on('request', (request) => {
    if (request.url().endsWith('/applications/configure')) queued++
  })
  await page.goto('/applications?configure=application%3Ademo')
  const dialog = page.getByRole('dialog', { name: '应用参数', exact: true })
  await dialog.getByRole('button', { name: '添加环境覆盖', exact: true }).click()
  await dialog.getByRole('textbox', { name: '环境变量 1 名称' }).fill('FRESH')
  await dialog.getByRole('textbox', { name: '环境变量 1 新值' }).fill('not-retained')
  await dialog.getByRole('button', { name: '预检并提交', exact: true }).click()
  await page
    .getByRole('dialog', { name: '仅保存配置', exact: true })
    .getByRole('button', { name: '取消', exact: true })
    .click()
  expect(queued).toBe(0)
  await dialog.getByRole('button', { name: '取消', exact: true }).click()
  await page.getByRole('button', { name: '参数', exact: true }).click()
  await expect(dialog.getByRole('textbox', { name: '环境变量 1 新值' })).toHaveCount(0)
})

test('failed preflight remains editable, permission loss closes and clears', async ({ page }) => {
  await page.route('**/api/v1/applications/configuration/plan', (route) =>
    route.fulfill({ status: 409, json: { title: '配置已变化，请重新读取' } }),
  )
  await page.goto('/applications?configure=application%3Ademo')
  const dialog = page.getByRole('dialog', { name: '应用参数', exact: true })
  await dialog.getByRole('button', { name: '预检并提交', exact: true }).click()
  await expect(dialog.getByRole('alert').filter({ hasText: '配置已变化' })).toBeVisible()
  await page.route('**/api/v1/applications/configuration?*', (route) =>
    route.fulfill({ status: 403, json: { title: '管理权限失效' } }),
  )
  await dialog.getByRole('button', { name: '重新读取配置', exact: true }).click()
  await expect(dialog).not.toBeVisible()
})

for (const width of [1440, 390, 320]) {
  test(`${width}px site example shows live settings separately and stages only edits`, async ({
    page,
  }) => {
    const saved = configurationSnapshot
    const staged: Record<string, unknown>[] = []
    const queued: Record<string, unknown>[] = []
    await page.route('**/api/v1/applications/configuration?*', (route) =>
      route.fulfill({
        json: {
          ...saved,
          services: [
            {
              ...saved.services[0],
              name: 'app',
              image: 'sha256:' + 'a'.repeat(64),
              cpus: 0.5,
              memoryMb: 192,
              ports: ['127.0.0.1:18772:8080/tcp'],
            },
          ],
          environmentNames: ['BOX_CAPACITY'],
          siteExample: {
            name: '装箱计算器 · Node / Vue',
            version: '24.15.0',
            hostPort: 18772,
            state: 'Healthy',
            running: { hostPort: 29772, cpus: 0.75, memoryMb: 256, matchesSaved: false },
          },
        },
      }),
    )
    await page.route('**/api/v1/secrets/stage', (route) => {
      staged.push(JSON.parse(route.request().postDataJSON().value))
      return route.fulfill({ json: configurationResponse(route.request().url()) })
    })
    await page.route('**/api/v1/applications/configure', (route) => {
      queued.push(route.request().postDataJSON())
      return route.fulfill({ json: configurationResponse(route.request().url()) })
    })
    await page.emulateMedia({ colorScheme: width === 390 ? 'dark' : 'light' })
    await page.setViewportSize({ width, height: 960 })
    await page.goto('/applications?configure=application%3Ademo')
    const dialog = page.getByRole('dialog', { name: '应用参数' })
    const status = dialog.getByRole('region', { name: '示例运行情况' })
    await expect(status).toContainText('运行正常')
    await expect(status).toContainText('29772')
    await expect(status).toContainText('0.75 核')
    await expect(status).toContainText('256 MiB')
    await expect(status).toContainText('与已保存的配置不同')
    await expect(dialog).not.toContainText('BOX_CAPACITY')
    for (const label of [
      '数据挂载',
      '自动更新',
      'Cmd 覆盖',
      '环境覆盖',
      'Entrypoint',
      '批准网络',
      'sha256:',
    ])
      await expect(dialog).not.toContainText(label)
    const number = (name: string) => dialog.getByRole('spinbutton', { name, exact: true })
    await expect(number('本机端口')).toHaveValue('18772')
    await expect(number('每箱件数')).toHaveValue('')
    await expect(number('内存上限')).toHaveValue('192')
    await expect(number('CPU 上限')).toHaveValue('0.5')
    expect(
      await dialog
        .locator('.configuration-editor')
        .evaluate((el) => el.scrollWidth <= el.clientWidth + 1),
    ).toBeTruthy()
    await page.screenshot({ path: test.info().outputPath('settings.png'), scale: 'css' })
    const submit = dialog.getByRole('button', { name: '预检并提交' })
    await expect(submit).toBeDisabled()
    await expect(dialog).toContainText('要启用上次保存的配置')
    await number('每箱件数').fill('20')
    await number('每箱件数').blur()
    await expect(submit).toBeEnabled()
    await number('每箱件数').fill('')
    await number('每箱件数').blur()
    await expect(submit).toBeDisabled()
    await number('本机端口').fill('18080')
    await number('本机端口').blur()
    await expect(submit).toBeDisabled()
    await number('本机端口').fill('28772')
    await number('本机端口').blur()
    if (width !== 320) {
      await number('每箱件数').fill('37')
      await number('每箱件数').blur()
      await dialog.getByText('保存并重部署', { exact: true }).click()
    }
    await submit.click()
    const confirmation = page.getByRole('dialog', {
      name: width === 320 ? '仅保存配置' : '保存配置并重部署',
    })
    await expect(confirmation).toBeVisible()
    expect(queued).toHaveLength(0)
    expect(staged).toEqual([
      {
        services: { app: { ports: ['127.0.0.1:28772:8080/tcp'] } },
        ...(width === 320 ? {} : { environment: { set: { BOX_CAPACITY: '37' } } }),
        apply: width !== 320,
      },
    ])
    await confirmation.getByRole('button', { name: '确认提交' }).click()
    await expect(dialog).not.toBeVisible()
    expect(queued).toHaveLength(1)
    expect(JSON.stringify(queued)).not.toContain('BOX_CAPACITY')
    expect(JSON.stringify(queued)).not.toContain('28772')
  })
}

test('unresolved memory is blank and an unedited override is preserved', async ({ page }) => {
  const staged: Record<string, unknown>[] = []
  await page.route('**/api/v1/applications/configuration?*', (route) =>
    route.fulfill({
      json: {
        ...configurationSnapshot,
        services: configurationSnapshot.services.map((service) => ({
          ...service,
          memoryMb: 0,
          memoryLimitUnresolved: true,
        })),
      },
    }),
  )
  await page.route('**/api/v1/secrets/stage', (route) => {
    staged.push(JSON.parse(route.request().postDataJSON().value))
    return route.fulfill({ json: configurationResponse(route.request().url()) })
  })
  await page.goto('/applications?configure=application%3Ademo')
  const dialog = page.getByRole('dialog', { name: '应用参数' })
  await expect(dialog.getByRole('spinbutton', { name: 'app 内存上限' })).toHaveValue('')
  await expect(dialog.getByText('无法换算当前内存上限。留空保留原设置。').first()).toBeVisible()
  await dialog.getByRole('spinbutton', { name: 'app CPU 上限' }).fill('1.25')
  await dialog.getByRole('button', { name: '预检并提交' }).click()
  const confirmation = page.getByRole('dialog', { name: '仅保存配置' })
  await expect(confirmation).toBeVisible()
  expect(staged).toEqual([{ services: { app: { cpus: 1.25 } }, apply: false }])
  await confirmation.getByRole('button', { name: '取消' }).click()
})

test('stopped site example does not show saved limits as live settings', async ({ page }) => {
  await page.route('**/api/v1/applications/configuration?*', (route) =>
    route.fulfill({
      json: {
        ...configurationSnapshot,
        services: [configurationSnapshot.services[0]],
        siteExample: {
          name: '装箱计算器 · Python',
          version: '3.12.16',
          hostPort: 18773,
          state: 'Stopped',
          running: null,
        },
      },
    }),
  )
  await page.goto('/applications?configure=application%3Ademo')
  const status = page.getByRole('region', { name: '示例运行情况' })
  await expect(status).toContainText('已停止')
  await expect(status).not.toContainText('18773')
  await expect(page.getByRole('spinbutton', { name: '本机端口' })).toHaveValue('18773')
})

test('redeploys saved example settings without restaging unchanged values', async ({ page }) => {
  const staged: unknown[] = []
  await page.route('**/api/v1/applications/configuration?*', (route) =>
    route.fulfill({
      json: {
        ...configurationSnapshot,
        services: [{ ...configurationSnapshot.services[0], name: 'app', cpus: 0.5, memoryMb: 192 }],
        siteExample: {
          name: '装箱计算器 · Python',
          version: '3.12.16',
          hostPort: 18773,
          state: 'Healthy',
          running: { hostPort: 29773, cpus: 0.75, memoryMb: 256, matchesSaved: false },
        },
      },
    }),
  )
  await page.route('**/api/v1/secrets/stage', (route) => {
    staged.push(JSON.parse(route.request().postDataJSON().value))
    return route.fulfill({ json: configurationResponse(route.request().url()) })
  })
  const target = '使用已保存的配置。本机端口 18773，CPU 上限 0.5 核，内存上限 192 MiB。'
  await page.route('**/api/v1/applications/configuration/plan', (route) =>
    route.fulfill({
      json: {
        ...configurationResponse(route.request().url()),
        changes: [target, '保存配置并重部署服务'],
      },
    }),
  )
  await page.setViewportSize({ width: 320, height: 740 })
  await page.goto('/applications?configure=application%3Ademo')
  const editor = page.getByRole('dialog', { name: '应用参数' })
  const submit = editor.getByRole('button', { name: '预检并提交' })
  await expect(editor).toContainText('要启用上次保存的配置')
  await expect(submit).toBeDisabled()
  await editor.getByText('保存并重部署', { exact: true }).click()
  await expect(submit).toBeEnabled()
  await submit.click()
  const confirm = page.getByRole('dialog', { name: '保存配置并重部署' })
  await expect(confirm).toContainText(target)
  await expect(confirm).not.toContainText('29773')
  expect(staged).toEqual([{ services: {}, apply: true }])
  await confirm.getByRole('button', { name: '取消' }).click()
  await editor.getByText('仅保存', { exact: true }).click()
  await expect(submit).toBeDisabled()
})
