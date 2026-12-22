import { readFile } from 'node:fs/promises'
import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

const id = 'cb2105f1-346f-4e16-a888-c761f8264ac9'
const records = [
  {
    id: '41d38c8a-4861-4002-a968-b1ea9fa40d7d',
    instanceResourceId: 'application:demo',
    policyId: null,
    jobId: id,
    status: 'Succeeded',
    startedAtUtc: '2026-10-13T01:20:00Z',
    verifiedAtUtc: '2026-10-13T01:21:00Z',
    sizeBytes: 1024 * 1024,
    checksumAlgorithm: 'SHA256',
    checksum: 'a'.repeat(64),
    relativePath: 'demo/' + id.replace(/-/g, '') + '.tar.gz',
    expiresAtUtc: null,
    errorCode: null,
  },
  {
    id: 'record-old',
    instanceResourceId: 'application:demo',
    policyId: 'policy',
    jobId: 'dd2105f1-346f-4e16-a888-c761f8264ac9',
    status: 'Expired',
    startedAtUtc: '2026-10-12T01:20:00Z',
    verifiedAtUtc: null,
    sizeBytes: null,
    checksum: null,
    errorCode: null,
  },
]
test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  await page.route('**/api/v1/**', (route) => {
    const key = route.request().url().split('/api/v1/')[1]?.split('?')[0] || ''
    if (key === 'backups/records') return route.fulfill({ json: records })
    if (key.endsWith('/plan'))
      return route.fulfill({
        json: {
          planHash: 'b'.repeat(64),
          changes: ['仅批准本应用私有归档'],
          warnings: ['保留最新一份，运行数据不受影响'],
        },
      })
    return route.fulfill({ json: configurationResponse(route.request().url()) })
  })
})
async function open(page: import('@playwright/test').Page) {
  await page.goto('/applications')
  await page
    .locator('.installed-row')
    .first()
    .getByRole('button', { name: '备份', exact: true })
    .click()
  const dialog = page.getByRole('dialog', { name: '应用备份', exact: true })
  await expect(dialog.getByText('最近 100 条备份记录')).toBeVisible()
  await expect(dialog.getByText(/1\.0 MiB/)).toBeVisible()
  return dialog
}
for (const width of [320, 390, 1045, 1440, 1920])
  for (const colorScheme of ['light', 'dark'] as const)
    test(`${width}px ${colorScheme}: archive controls, history and footer fit`, async ({
      page,
    }, info) => {
      await page.setViewportSize({ width, height: width <= 390 ? 844 : 1000 })
      await page.emulateMedia({ colorScheme })
      const dialog = await open(page)
      await expect(dialog.getByRole('button', { name: '立即备份', exact: true })).toBeVisible()
      await expect(dialog.getByRole('button', { name: '关闭', exact: true })).toBeInViewport()
      await expect(dialog.locator('.archive-row')).toHaveCount(2)
      await expect(dialog.locator('.archive-row').last().getByRole('button')).toBeDisabled()
      const guide = dialog.getByRole('button', { name: '隔离恢复说明' })
      await expect(guide).toHaveCount(1)
      await guide.click()
      const details = dialog.getByRole('region', { name: '隔离恢复说明' })
      const command =
        'python3 -IB /usr/local/libexec/whaledeck-restore-isolated.py "${folder:?请先指定备份副本目录}" demo ' +
        id.replace(/-/g, '') +
        ' ' +
        'a'.repeat(64)
      const shown = details.locator('code').last()
      const direct = command.replace(
        '"${folder:?请先指定备份副本目录}"',
        '--from-bundle "${bundle:?请先指定导出包路径}"',
      )
      await expect(shown).toHaveText(direct + ' --plan')
      await details.getByRole('button', { name: '2. 解包到新目录' }).click()
      await expect(shown).toHaveText(direct)
      await details.getByRole('button', { name: '已有两个文件' }).click()
      await expect(details).toContainText(id.replace(/-/g, '') + '.json')
      await expect(details).toContainText(id.replace(/-/g, '') + '.tar.gz')
      await expect(shown).toHaveText(command + ' --plan')
      await details.getByRole('button', { name: '从导出包导入' }).click()
      await expect(shown).toHaveText(
        command.replace(
          '"${folder:?请先指定备份副本目录}"',
          '--import-bundle "${bundle:?请先指定导出包路径}"',
        ),
      )
      await expect(shown).toBeInViewport({ ratio: 0.95 })
      await expect(details).toContainText('copyDirectory')
      await details.getByRole('button', { name: '已有两个文件' }).click()
      await details.getByRole('button', { name: '1. 检查备份' }).click()
      await expect(shown).toHaveText(command + ' --plan')
      await details.getByRole('button', { name: '2. 解包到新目录' }).click()
      await expect(shown).toHaveText(command)
      await guide.click()
      await guide.click()
      await expect(shown).toHaveText(direct + ' --plan')
      await expect(details.locator('code').last()).toBeInViewport({ ratio: 0.95 })
      const bounds = await dialog.evaluate((element) => ({
        left: element.getBoundingClientRect().left,
        right: element.getBoundingClientRect().right,
        scroll: element.querySelector('.application-backups')!.scrollWidth,
        width: element.querySelector('.application-backups')!.clientWidth,
        page: document.documentElement.scrollWidth,
        viewport: innerWidth,
      }))
      expect(bounds.left).toBeGreaterThanOrEqual(0)
      expect(bounds.right).toBeLessThanOrEqual(width + 1)
      expect(bounds.scroll).toBeLessThanOrEqual(bounds.width + 1)
      expect(bounds.page).toBeLessThanOrEqual(bounds.viewport + 1)
      await page.screenshot({ path: info.outputPath('archive.png'), scale: 'css' })
      await dialog.getByRole('button', { name: '关闭', exact: true }).click()
      await expect(dialog).not.toBeVisible()
      await expect(
        page.locator('.installed-row').last().getByRole('button', { name: '备份', exact: true }),
      ).toHaveCount(0)
    })

test('confirmed archive and cancellation keep the original job', async ({ page }) => {
  let payload: Record<string, unknown> | null = null
  let state = 'Queued'
  await page.route('**/api/v1/applications/backup', (route) => {
    payload = route.request().postDataJSON()
    return route.fulfill({ status: 202, json: { id, state, phase: 'Queued', progressPercent: 0 } })
  })
  await page.route(`**/api/v1/jobs/${id}`, (route) =>
    route.fulfill({ json: { id, state, phase: state, progressPercent: 0 } }),
  )
  await page.route(`**/api/v1/jobs/${id}/cancel`, (route) => {
    state = 'Canceled'
    return route.fulfill({ status: 202, body: '' })
  })
  const dialog = await open(page)
  await dialog.getByRole('button', { name: '立即备份', exact: true }).click()
  const confirmation = page.getByRole('dialog', { name: '确认应用备份', exact: true })
  await expect(confirmation).toBeVisible()
  expect(payload).toBeNull()
  await confirmation.getByRole('button', { name: '确认提交', exact: true }).click()
  await expect(dialog.getByRole('button', { name: '立即备份', exact: true })).toBeDisabled()
  expect(payload).toMatchObject({
    resourceId: 'application:demo',
    parameters: { consistency: 'quiesced' },
    confirmed: true,
    planHash: 'b'.repeat(64),
  })
  await dialog.getByRole('button', { name: '请求取消', exact: true }).click()
  await page
    .getByRole('dialog', { name: '确认取消任务', exact: true })
    .getByRole('button', { name: '请求取消', exact: true })
    .click()
  await expect(dialog.locator('.backup-job')).toContainText('已取消')
})

for (const action of ['verify-backup', 'cleanup-backups'] as const)
  test(`${action}: selected archive or retention is confirmed before queuing`, async ({ page }) => {
    let payload: Record<string, unknown> | null = null
    await page.route(`**/api/v1/applications/${action}`, (route) => {
      payload = route.request().postDataJSON()
      return route.fulfill({ status: 202, json: { id, state: 'Succeeded', phase: 'Completed' } })
    })
    const dialog = await open(page)
    await dialog
      .getByRole('button', {
        name: action === 'verify-backup' ? '校验此备份' : '预检并清理',
        exact: true,
      })
      .first()
      .click()
    const confirmation = page.getByRole('dialog', {
      name: action === 'verify-backup' ? '确认校验备份' : '确认清理旧备份',
      exact: true,
    })
    expect(payload).toBeNull()
    await confirmation.getByRole('button', { name: '确认提交', exact: true }).click()
    await expect.poll(() => payload).not.toBeNull()
    expect(payload).toMatchObject({
      confirmed: true,
      resourceId: 'application:demo',
      parameters:
        action === 'verify-backup'
          ? { backupId: id.replace(/-/g, '') }
          : { retentionDays: '14', retentionCount: '14' },
    })
  })

test('permission expiry clears archived metadata and disables new actions', async ({ page }) => {
  const dialog = await open(page)
  await page.route('**/api/v1/backups/records**', (route) =>
    route.fulfill({ status: 403, json: { title: '管理权限已失效' } }),
  )
  await dialog.getByRole('button', { name: '刷新历史', exact: true }).click()
  await expect(dialog.locator('.archive-row')).toHaveCount(0)
  await expect(dialog.getByRole('button', { name: '立即备份', exact: true })).toBeDisabled()
  await expect(dialog).toContainText('管理权限已失效')
})

test('service errors preserve previous history without pretending success', async ({ page }) => {
  const dialog = await open(page)
  await page.route('**/api/v1/backups/records**', (route) =>
    route.fulfill({ status: 503, json: { title: '备份服务暂不可用' } }),
  )
  await dialog.getByRole('button', { name: '刷新历史', exact: true }).click()
  await expect(dialog.locator('.archive-row')).toHaveCount(2)
  await expect(dialog).toContainText('备份服务暂不可用')
})

test('archive mode switches both ways and canceled confirmation never queues', async ({ page }) => {
  let mutations = 0
  await page.route('**/api/v1/applications/backup', (route) => {
    mutations++
    return route.fulfill({ status: 202, json: { id, state: 'Queued' } })
  })
  const dialog = await open(page)
  await dialog.locator('.backup-toolbar .el-select').click()
  await page.getByRole('option', { name: '实时归档 · 文件可能变化', exact: true }).click()
  await dialog.locator('.backup-toolbar .el-select').click()
  await page.getByRole('option', { name: '暂停归档 · 临时暂停应用', exact: true }).click()
  await dialog.getByRole('button', { name: '立即备份', exact: true }).click()
  await page
    .getByRole('dialog', { name: '确认应用备份', exact: true })
    .getByRole('button', { name: '取消', exact: true })
    .click()
  await expect(dialog.getByRole('button', { name: '立即备份', exact: true })).toBeEnabled()
  expect(mutations).toBe(0)
})

test('application policy form enforces gzip, verification and explicit enabling confirmation', async ({
  page,
}) => {
  let saved: Record<string, unknown> | null = null
  await page.route('**/api/v1/backups/policies', (route) => {
    if (route.request().method() === 'POST') {
      saved = route.request().postDataJSON()
      return route.fulfill({ json: { ...saved, id: 'policy', version: 1 } })
    }
    return route.fulfill({ json: [] })
  })
  await page.goto('/backups')
  await page.getByRole('button', { name: '新增策略', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '新增备份策略', exact: true })
  await dialog.getByRole('combobox').first().click()
  await page.getByRole('option', { name: 'demo', exact: true }).click()
  await expect(dialog.getByRole('combobox').nth(1)).toBeDisabled()
  await dialog.getByRole('button', { name: '保存', exact: true }).click()
  const confirmation = page.getByRole('dialog', { name: '启用应用备份策略', exact: true })
  await expect(confirmation).toBeVisible()
  expect(saved).toBeNull()
  await confirmation.getByRole('button', { name: '确认启用', exact: true }).click()
  await expect.poll(() => saved).not.toBeNull()
  expect(saved).toMatchObject({
    instanceResourceId: 'application:demo',
    compression: 'gzip',
    verifyAfterBackup: true,
    consistency: 'quiesced',
    confirmed: true,
  })
})

test('restore instructions disappear on history failure or access loss', async ({ page }) => {
  const dialog = await open(page)
  const guide = dialog.getByRole('button', { name: '隔离恢复说明' })
  await guide.click()
  const details = dialog.getByRole('region', { name: '隔离恢复说明' })
  await expect(details).toBeVisible()
  for (const status of [503, 403]) {
    await page.route('**/api/v1/backups/records**', (route) =>
      route.fulfill({ status, json: { title: '无法读取备份' } }),
    )
    await dialog.getByRole('button', { name: '刷新历史' }).click()
    await expect(details).toHaveCount(0)
    if (status === 503) await expect(guide).toBeDisabled()
    else await expect(guide).toHaveCount(0)
  }
})

test('restore refuses unrelated, unverified, expired or inconsistent records', async ({ page }) => {
  const changes = [
    { instanceResourceId: 'application:other' },
    { verifiedAtUtc: null },
    { expiresAtUtc: '2020-01-01T00:00:00Z' },
    { expiresAtUtc: 'invalid' },
    { status: 'Expired' },
    { relativePath: 'other/archive.tar.gz' },
    { checksumAlgorithm: 'MD5' },
    { checksum: 'a'.repeat(64) + ' extra' },
    { jobId: 'not-a-job' },
  ]
  await page.route('**/api/v1/backups/records**', (route) =>
    route.fulfill({
      json: changes.map((fields, index) => ({ ...records[0], ...fields, id: 'other-' + index })),
    }),
  )
  await page.goto('/applications')
  await page
    .locator('.installed-row')
    .first()
    .getByRole('button', { name: '备份', exact: true })
    .click()
  const dialog = page.getByRole('dialog', { name: '应用备份', exact: true })
  await expect(dialog.locator('.archive-row')).toHaveCount(changes.length)
  await expect(dialog.getByRole('button', { name: '隔离恢复说明' })).toHaveCount(0)
  await expect(dialog.getByRole('button', { name: '下载备份' })).toHaveCount(0)
})

test('open instructions close at expiration', async ({ page }) => {
  await page.clock.install()
  await page.route('**/api/v1/backups/records**', (route) =>
    route.fulfill({
      json: [{ ...records[0], expiresAtUtc: new Date(Date.now() + 60000).toISOString() }],
    }),
  )
  const dialog = await open(page)
  const guide = dialog.getByRole('button', { name: '隔离恢复说明' })
  await guide.click()
  const details = dialog.getByRole('region', { name: '隔离恢复说明' })
  await expect(details).toBeVisible()
  await page.clock.fastForward(61000)
  await expect(details).toHaveCount(0)
  await expect(guide).toHaveCount(0)
  await expect(dialog.getByRole('button', { name: '下载备份' })).toHaveCount(0)
})

test('download asks before requesting a single verified backup', async ({ page }) => {
  let calls = 0
  await page.route('**/api/v1/backups/records/*/download?*', (route) => {
    calls++
    return route.fulfill({
      body: 'fixture',
      contentType: 'application/octet-stream',
      headers: { 'Content-Disposition': 'attachment; filename="backup.tar"' },
    })
  })
  const dialog = await open(page)
  const button = dialog.getByRole('button', { name: '下载备份' })
  await expect(button).toHaveCount(1)
  await button.click()
  await page.getByRole('button', { name: '取消', exact: true }).click()
  await expect.poll(() => calls).toBe(0)
  await button.click()
  const event = page.waitForEvent('download')
  await page.getByRole('button', { name: '确认下载' }).click()
  const item = await event
  expect(new URL(item.url()).pathname).toBe(
    '/api/v1/backups/records/' + records[0]!.id + '/download',
  )
  expect(new URL(item.url()).searchParams.get('expectedVersion')).toBe('a'.repeat(64))
  expect(calls).toBe(1)
  expect(item.suggestedFilename()).toBe('backup.tar')
  expect(await item.failure()).toBeNull()
  expect(await readFile(await item.path(), 'utf8')).toBe('fixture')
  await item.delete()
})

test('confirmation cannot start a download after the selected backup expires', async ({ page }) => {
  await page.clock.install()
  let downloads = 0
  await page.route('**/api/v1/backups/records/*/download?*', (route) => {
    downloads++
    return route.abort()
  })
  await page.route('**/api/v1/backups/records?*', (route) =>
    route.fulfill({
      json: [{ ...records[0], expiresAtUtc: new Date(Date.now() + 60000).toISOString() }],
    }),
  )
  const dialog = await open(page)
  const button = dialog.getByRole('button', { name: '下载备份' })
  await button.click()
  const confirm = page.getByRole('button', { name: '确认下载' })
  await expect(confirm).toBeVisible()
  await page.clock.fastForward(61000)
  await expect(button).toHaveCount(0)
  await confirm.click()
  await expect(confirm).toHaveCount(0)
  await expect(dialog).toBeVisible()
  expect(downloads).toBe(0)
})

for (const scenario of ['confirm', 'cancel', 'expired'] as const)
  test(`trial restore: ${scenario}`, async ({ page }) => {
    await page.clock.install()
    const now = Date.now()
    await page.route('**/api/v1/backups/records**', (route) =>
      route.fulfill({
        json: [{ ...records[0], expiresAtUtc: new Date(now + 60000).toISOString() }, records[1]],
      }),
    )
    const requests: unknown[] = []
    await page.route('**/api/v1/applications/rehearse-restore', (route) => {
      requests.push(route.request().postDataJSON())
      return route.fulfill({
        status: 202,
        json: {
          id,
          jobType: 'applications.rehearse-restore',
          state: 'Succeeded',
          resultJson: JSON.stringify({
            recordId: records[0]!.id,
            backupId: id.replaceAll('-', ''),
            checksum: records[0]!.checksum,
            archiveBytes: records[0]!.sizeBytes,
            files: 4,
            bytes: 4096,
            namedVolumes: 1,
            temporaryFilesRemoved: true,
            applicationStarted: false,
            liveDataReplaced: false,
          }),
        },
      })
    })
    const dialog = await open(page)
    await dialog.getByRole('button', { name: '试恢复', exact: true }).click()
    const confirmation = page.getByRole('dialog', { name: '确认试恢复' })
    await expect(confirmation).toBeVisible()
    expect(requests).toHaveLength(0)
    if (scenario === 'expired') await page.clock.fastForward(61000)
    await confirmation
      .getByRole('button', { name: scenario === 'cancel' ? '取消' : '确认提交', exact: true })
      .click()
    await expect(confirmation).toBeHidden()
    if (scenario === 'confirm') {
      await expect(dialog.getByText(/试恢复完成，共 4 个文件/)).toBeVisible()
      expect(requests).toEqual([
        expect.objectContaining({
          confirmed: true,
          planHash: 'b'.repeat(64),
          resourceId: 'application:demo',
          parameters: {
            recordId: records[0]!.id,
            backupId: id.replace(/-/g, ''),
            checksum: 'a'.repeat(64),
            archiveBytes: '1048576',
          },
        }),
      ])
    } else {
      if (scenario === 'expired')
        await expect(dialog.getByText(/备份记录已变更或过期/)).toBeVisible()
      expect(requests).toHaveLength(0)
    }
  })

test('reopening backups resumes a trial and keeps the result on its original row', async ({
  page,
}) => {
  await page.clock.install()
  const trialId = 'af2105f1-346f-4e16-a888-c761f8264ac9'
  const source = records[0]!
  const trial = {
    id: trialId,
    jobType: 'applications.rehearse-restore',
    state: 'Running',
    phase: 'Running',
    progressPercent: 20,
    createdAtUtc: '2026-10-13T02:00:00Z',
  }
  const receipt = {
    recordId: source.id,
    backupId: id.replaceAll('-', ''),
    archiveBytes: source.sizeBytes,
    checksum: source.checksum,
    files: 4,
    bytes: 4000,
    namedVolumes: 1,
    temporaryFilesRemoved: true,
    applicationStarted: false,
    liveDataReplaced: false,
  }
  let done = false
  let swapped = false
  const status = () =>
    done
      ? {
          ...trial,
          state: 'Succeeded',
          progressPercent: 100,
          resultJson: JSON.stringify({
            ...receipt,
            checksum: swapped ? 'b'.repeat(64) : receipt.checksum,
          }),
        }
      : trial
  await page.route('**/api/v1/backups/records**', (route) =>
    route.fulfill({ json: [{ ...source, latestTrial: status() }, records[1]] }),
  )
  await page.route('**/api/v1/jobs/' + trialId, (route) => {
    done = true
    return route.fulfill({ json: status() })
  })
  const dialog = await open(page)
  await expect(dialog.locator('.backup-job')).toContainText('试恢复执行中')
  await expect(dialog.getByRole('button', { name: '立即备份' })).toBeDisabled()
  await page.clock.fastForward(6500)
  await expect(dialog.locator('.backup-job')).toContainText('试恢复完成，共 4 个文件')
  await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  await expect(dialog).toBeHidden()
  await page
    .locator('.installed-row')
    .first()
    .getByRole('button', { name: '备份', exact: true })
    .click()
  const rows = dialog.locator('.archive-row')
  await expect(rows.first()).toContainText('试恢复完成，共 4 个文件')
  await expect(rows.last()).not.toContainText('试恢复完成')
  swapped = true
  await dialog.getByRole('button', { name: '刷新历史' }).click()
  await expect(rows.first()).toContainText('无法核对试恢复结果')
  await expect(dialog.getByText(/试恢复完成/)).toHaveCount(0)
})

for (const valid of [true, false])
  test(`job details render a checked trial receipt only: ${valid}`, async ({ page }) => {
    const job = {
      id: 'af2105f1-346f-4e16-a888-c761f8264ac9',
      jobType: 'applications.rehearse-restore',
      state: 'Succeeded',
      phase: 'Completed',
      progressPercent: 100,
      errorCode: null,
      createdAtUtc: '2026-10-13T01:59:00Z',
      completedAtUtc: '2026-10-13T02:00:00Z',
      resultJson: JSON.stringify({
        recordId: records[0]!.id,
        backupId: id.replaceAll('-', ''),
        checksum: 'a'.repeat(64),
        archiveBytes: 1048576,
        files: 4,
        bytes: 4000,
        namedVolumes: 1,
        temporaryFilesRemoved: true,
        applicationStarted: false,
        liveDataReplaced: false,
        ...(!valid ? { unexpected: 'untrusted-test-value' } : {}),
      }),
    }
    await page.route('**/api/v1/jobs**', (route) => {
      const path = new URL(route.request().url()).pathname
      if (path.endsWith('/events'))
        return route.fulfill({ contentType: 'text/event-stream', body: ': history\n\n' })
      return route.fulfill({ json: path.endsWith('/jobs') ? [job] : job })
    })
    await page.goto('/jobs')
    await page.getByText('应用备份试恢复', { exact: true }).first().click()
    const panel = page.getByRole('dialog', { name: '任务详情' })
    await expect(panel).toContainText(valid ? '试恢复完成，共 4 个文件' : '无法核对试恢复结果')
    await expect(panel).not.toContainText('untrusted-test-value')
    await expect(panel).not.toContainText('temporaryFilesRemoved')
  })

for (const status of [503, 403])
  test(`trial tracking after a history error: ${status}`, async ({ page }) => {
    await page.clock.install()
    const trial = {
      id: 'af2105f1-346f-4e16-a888-c761f8264ac9',
      jobType: 'applications.rehearse-restore',
      state: 'Queued',
      progressPercent: 0,
    }
    let submissions = 0
    let polls = 0
    let failed = false
    await page.route('**/api/v1/applications/rehearse-restore', (route) => {
      submissions++
      return route.fulfill({ status: 202, json: trial })
    })
    await page.route('**/api/v1/backups/records**', (route) => {
      if (submissions && !failed) {
        failed = true
        return route.fulfill({ status, json: { title: '暂时无法获取备份历史' } })
      }
      return route.fulfill({ json: records })
    })
    await page.route('**/api/v1/jobs/' + trial.id, (route) => {
      polls++
      return route.fulfill({
        json: { ...trial, state: polls === 1 ? 'CancelRequested' : 'Canceled' },
      })
    })
    const dialog = await open(page)
    await dialog.getByRole('button', { name: '试恢复', exact: true }).click()
    await page.getByRole('button', { name: '确认提交', exact: true }).click()
    await expect(dialog.getByText('暂时无法获取备份历史')).toBeVisible()
    await page.clock.fastForward(6500)
    const job = dialog.locator('.backup-job')
    if (status === 403) {
      await expect(job).toHaveCount(0)
      await expect(dialog.locator('.archive-row')).toHaveCount(0)
      expect(polls).toBe(0)
    } else {
      await expect(job).toContainText('正在取消试恢复')
      await expect(job.getByRole('button', { name: '请求取消' })).toHaveCount(0)
      await expect(dialog.getByRole('button', { name: '立即备份' })).toBeDisabled()
      await page.clock.fastForward(6500)
      await expect(job).toContainText('试恢复已取消')
      await expect(dialog.getByRole('button', { name: '试恢复', exact: true })).toBeEnabled()
      await page.clock.fastForward(6500)
      expect(polls).toBe(2)
    }
    expect(submissions).toBe(1)
  })

test('job details keep a pending cancellation while old events replay', async ({ page }) => {
  const job = {
    id: 'af2105f1-346f-4e16-a888-c761f8264ac9',
    jobType: 'applications.rehearse-restore',
    state: 'CancelRequested',
    phase: 'Running',
    progressPercent: 20,
    createdAtUtc: '2026-10-13T01:59:00Z',
  }
  await page.route('**/api/v1/jobs**', (route) => {
    const path = new URL(route.request().url()).pathname
    if (path.endsWith('/events')) {
      const event = {
        sequence: 1,
        state: 'Queued',
        phase: 'Queued',
        progressPercent: 0,
        messageCode: 'TRIAL_QUEUED',
        occurredAtUtc: job.createdAtUtc,
      }
      return route.fulfill({
        contentType: 'text/event-stream',
        body: 'id: 1\nevent: progress\ndata: ' + JSON.stringify(event) + '\n\n',
      })
    }
    return route.fulfill({ json: path.endsWith('/jobs') ? [job] : job })
  })
  await page.goto('/jobs')
  await page.getByText('应用备份试恢复', { exact: true }).first().click()
  const panel = page.getByRole('dialog', { name: '任务详情' })
  await expect(panel).toContainText('TRIAL_QUEUED')
  await expect(panel).toContainText('正在取消试恢复')
  await expect(panel.getByRole('button', { name: '取消任务' })).toHaveCount(0)
})

for (const failure of ['RESTORE_TRIAL_HOST_RECORD_MISSING', 'AGENT_OPERATION_INTERRUPTED'])
  test(`waiting trial resumes without claiming cleanup: ${failure}`, async ({ page }) => {
    await page.clock.install()
    const trial = {
      id: 'af2105f1-346f-4e16-a888-c761f8264ac9',
      jobType: 'applications.rehearse-restore',
      state: 'Waiting',
      phase: 'Queued',
      progressPercent: 0,
      createdAtUtc: '2026-10-13T02:00:00Z',
    }
    let polls = 0
    const current = () =>
      polls ? { ...trial, state: 'Failed', errorCode: failure, resultJson: null } : trial
    await page.route('**/api/v1/backups/records**', (route) =>
      route.fulfill({ json: [{ ...records[0], latestTrial: current() }] }),
    )
    await page.route('**/api/v1/jobs/' + trial.id, (route) => {
      polls++
      return route.fulfill({ json: current() })
    })
    const dialog = await open(page)
    const job = dialog.locator('.backup-job')
    await expect(job).toContainText('试恢复排队中')
    await expect(dialog.getByRole('button', { name: '立即备份' })).toBeDisabled()
    await page.clock.fastForward(6500)
    await expect(job).toContainText(
      failure === 'AGENT_OPERATION_INTERRUPTED' ? '试恢复已中断' : '无法确认结果',
    )
    await expect(dialog).not.toContainText('临时文件已删除')
    await expect(dialog.getByRole('button', { name: '试恢复', exact: true })).toBeEnabled()
    await page.clock.fastForward(6500)
    expect(polls).toBe(1)
  })

for (const view of ['applications', 'jobs'])
  test(`${view}: accepted trial cancellation survives failed and stale reads`, async ({ page }) => {
    await page.clock.install()
    const trial = {
      id: 'af2105f1-346f-4e16-a888-c761f8264ac9',
      jobType: 'applications.rehearse-restore',
      state: 'Running',
      phase: 'Running',
      progressPercent: 20,
      createdAtUtc: '2026-10-13T01:59:00Z',
    }
    let cancels = 0
    let stale = false
    let failed = false
    await page.route('**/api/v1/backups/records**', (route) =>
      route.fulfill({ json: [{ ...records[0], latestTrial: trial }] }),
    )
    await page.route('**/api/v1/jobs**', (route) => {
      const path = new URL(route.request().url()).pathname
      if (path.endsWith('/events')) return route.fulfill({ status: 204 })
      if (path.endsWith('/cancel')) {
        cancels++
        return route.fulfill({ status: 202, body: '' })
      }
      if (cancels && !failed) {
        failed = true
        return route.fulfill({ status: 503, json: { title: '暂时无法读取任务' } })
      }
      if (cancels) stale = true
      return route.fulfill({ json: path.endsWith('/jobs') ? [trial] : trial })
    })
    const app = view === 'applications'
    if (app) await open(page)
    else {
      await page.goto('/jobs')
      await page.getByText('应用备份试恢复', { exact: true }).first().click()
    }
    const panel = app ? page.locator('.backup-job') : page.getByRole('dialog', { name: '任务详情' })
    const button = panel.getByRole('button', { name: app ? '请求取消' : '取消任务' })
    await button.click()
    await page.locator('.el-message-box').getByRole('button', { name: '请求取消' }).click()
    await expect.poll(() => failed).toBe(true)
    await expect(panel).toContainText('正在取消试恢复', { timeout: 3000 })
    await expect(button).toHaveCount(0)
    await page.clock.fastForward(6500)
    await expect.poll(() => stale).toBe(true)
    await expect(panel).toContainText('正在取消试恢复')
    await expect(button).toHaveCount(0)
    trial.state = 'Canceled'
    await page.clock.fastForward(6500)
    await expect(panel).toContainText('试恢复已取消')
    expect(cancels).toBe(1)
  })
