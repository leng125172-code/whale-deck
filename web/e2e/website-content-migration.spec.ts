import { readFile } from 'node:fs/promises'
import { installTreePackingFixture } from './fixtures/tree-packings.mjs'
import { expect, test, type Page } from '@playwright/test'
import { installTreeUnpackingFixture } from './fixtures/tree-unpackings.mjs'

const site = '123456781234423489011234567890ab'
const rootId = 'whaledeck.files.sites'
const archive = 'website-' + 'b'.repeat(32) + '-00000000-0000-4000-8000-000000000001.tar.gz'

const siteId = '12345678-1234-4234-8901-1234567890ab'
const draft = {
  siteId,
  contentRootId: rootId,
  version: 7,
  displayName: '测试站',
  routing: {
    listeners: [{ address: '127.0.0.1', port: 8088 }],
    hostnames: ['sample.test'],
    isDefault: false,
  },
}

async function setup(
  page: Page,
  names: string[],
  partial = false,
  writable = true,
  packing = false,
) {
  const control = packing
    ? await installTreePackingFixture(page)
    : await installTreeUnpackingFixture(page)
  await page.route('**/api/v1/websites/' + siteId, (route) => route.fulfill({ json: { draft } }))
  await page.addInitScript(
    ({ rootId, site }) =>
      sessionStorage.setItem(
        'whaledeck-files-location-v1',
        JSON.stringify({ schema: 1, subject: 'preview-user', rootId, path: site }),
      ),
    { rootId, site },
  )
  await page.route('**/api/v1/files/roots', (route) =>
    route.fulfill({
      json: [
        {
          id: rootId,
          name: '网站文件',
          actions: [
            'files-list',
            'files-download',
            'files-stat',
            'files-archive',
            'files-upload',
            'files-tree-pack',
            'files-tree-unpack',
            ...(writable ? ['files-mutate'] : []),
          ],
        },
      ],
    }),
  )
  await page.route('**/api/v1/files/entries?**', (route) =>
    route.fulfill({
      json: {
        entries: names.map((name) => ({
          name,
          kind: name === 'public' ? 'Directory' : 'File',
          version: 'F'.repeat(64),
          mode: '0755',
          sizeBytes: 32,
          modifiedAtUnixMs: 1792150000000,
          isProtected: false,
        })),
        version: 'A'.repeat(64),
        nextCursor: partial ? 'more' : '',
      },
    }),
  )
  await page.goto('/files')
  await expect(page.getByRole('region', { name: '迁移网站文件' })).toBeVisible()
  return control
}
for (const mode of ['pack', 'unpack']) {
  test(
    'website ' + mode + ' stays outside the live directory and needs confirmation',
    async ({ page }) => {
      const pack = mode === 'pack'
      const requests: unknown[] = []
      await page.setViewportSize({ width: 390, height: 900 })
      await setup(page, pack ? ['public', archive] : [archive])
      await page.route('**/api/v1/files/tree-' + mode + 'ings', (route) => {
        if (route.request().method() === 'POST') requests.push(route.request().postDataJSON())
        return route.fulfill({ status: 409, json: { code: 'FILES_TREE_CONFLICT' } })
      })
      if (pack) await expect(page.getByRole('button', { name: '恢复到 public' })).toHaveCount(0)
      await page.getByRole('button', { name: pack ? '打包公开目录' : '恢复到 public' }).click()
      const dialog = page.getByRole('dialog', { name: pack ? '压缩目录' : '解压归档至新目录' })
      const target = dialog.getByLabel('目标相对路径', { exact: true })
      await expect(target).toBeDisabled()
      const path = await target.inputValue()
      if (pack)
        expect(path).toMatch(
          new RegExp('^' + site + '/website-' + site + '-[a-f0-9-]{36}\\.tar\\.gz$'),
        )
      else expect(path).toBe(site + '/public')
      expect(requests).toEqual([])
      await dialog.getByRole('button', { name: '生成计划', exact: true }).click()
      await expect.poll(() => requests.length).toBe(1)
      expect(requests).toEqual([
        {
          source: { rootId, path: site + '/' + (pack ? 'public' : archive) },
          target: { rootId, path },
          format: 'tar.gz',
          expectedVersion: 'F'.repeat(64),
        },
      ])
    },
  )
}
for (const [label, partial, writable] of [
  ['partial', true, true],
  ['read only', false, false],
] as const) {
  test('website restore stays hidden for ' + label + ' folders', async ({ page }) => {
    await setup(page, [archive], partial, writable)
    await expect(page.getByRole('button', { name: '恢复到 public' })).toHaveCount(0)
  })
}

test('public restore requires the source checksum again after reload', async ({ page }) => {
  const control = await setup(page, [archive])
  await page.getByRole('button', { name: '恢复到 public' }).click()
  const dialog = page.getByRole('dialog', { name: '解压归档至新目录' })
  await dialog.getByRole('button', { name: '生成计划' }).click()
  const confirm = dialog.getByRole('button', { name: '确认解压' })
  const digest = dialog.getByRole('textbox', { name: '源站压缩包的 SHA-256' })
  await expect(digest).toBeVisible({ timeout: 15000 })
  await expect(confirm).toBeDisabled()
  await digest.fill('0'.repeat(64))
  await expect(dialog.getByText('校验值不一致', { exact: false })).toBeVisible()
  await expect(confirm).toBeDisabled()
  await digest.fill(control.digest.toLowerCase())
  await expect(confirm).toBeEnabled()
  await page.reload()
  await expect(digest).toHaveValue('', { timeout: 15000 })
  await expect(confirm).toBeDisabled()
  expect(control.state.writes).toHaveLength(1)
  await digest.fill(control.digest)
  await confirm.click()
  await expect
    .poll(() => control.state.writes.filter((w) => w.path.endsWith('/confirm')).length)
    .toBe(1)
})

test('migration manifest binds completed packing to unchanged draft', async ({ page }) => {
  const control = await setup(page, ['public'], false, true, true)
  await page.getByRole('button', { name: '打包公开目录' }).click()
  const dialog = page.getByRole('dialog', { name: '压缩目录' })
  await dialog.getByRole('button', { name: '生成计划' }).click()
  await dialog.getByRole('button', { name: '确认压缩' }).click()
  const download = dialog.getByRole('button', { name: '下载迁移清单' })
  const [file] = await Promise.all([page.waitForEvent('download'), download.click()])
  const text = await readFile(await file.path(), 'utf8')
  await file.delete()
  expect(JSON.parse(text)).toMatchObject({
    format: 'whaledeck.static-migration.v1',
    routing: { displayName: draft.displayName },
    archive: { sha256: control.digest, bytes: control.payload.length, draftVersion: 7 },
  })
  expect(text).not.toContain(siteId)
  expect(text).not.toContain(rootId)
  await page.route('**/api/v1/websites/' + siteId, (route) =>
    route.fulfill({ json: { draft: { ...draft, version: 8 } } }),
  )
  await download.click()
  await expect(dialog.getByText('无法确认草稿', { exact: false })).toBeVisible()
})

test('migration manifest prevents confirmation of a different archive', async ({ page }) => {
  const control = await setup(page, [archive])
  await page.evaluate(
    ({ site, size }) =>
      sessionStorage.setItem(
        'whaledeck-site-archive-bindings-v1',
        JSON.stringify({
          subject: 'preview-user',
          items: { [site]: { bytes: size, draftVersion: 7, sha256: 'B'.repeat(64) } },
        }),
      ),
    { site, size: control.payload.length },
  )
  await page.getByRole('button', { name: '恢复到 public' }).click()
  const dialog = page.getByRole('dialog', { name: '解压归档至新目录' })
  await dialog.getByRole('button', { name: '生成计划' }).click()
  await expect(dialog.getByText('压缩包与导入的迁移清单不符', { exact: false })).toBeVisible({
    timeout: 15000,
  })
  await dialog.getByRole('textbox', { name: '源站压缩包的 SHA-256' }).fill(control.digest)
  await expect(dialog.getByRole('button', { name: '确认解压' })).toBeDisabled()
  expect(control.state.writes).toHaveLength(1)
})
