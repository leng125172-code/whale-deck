import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'

// Keeps one synthetic owner book for the driver's independent peer/revocation checks.
export async function verifyInstalledWorldBooks({ page, read, lab }) {
  const endpoint = '/api/v1/tavern/worldbooks'
  const returnUrl = page.url()
  const origin = new URL(returnUrl).origin
  const initial = await read(page, endpoint)
  assert.equal(initial.status, 200)
  assert.deepEqual(initial.data.items, [])
  await page.goto(origin + '/ai/worldbooks')
  await page.getByRole('button', { name: '新建世界书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByLabel('世界书名称', { exact: true }).fill('实装海湾世界书')
  await editor.getByLabel('世界书说明', { exact: true }).fill('真实来宾中保存的私有世界书')
  for (const [index, content] of ['潮汐的实装说明', '灯塔的实装说明'].entries()) {
    await editor.getByRole('button', { name: '添加世界书条目', exact: true }).click()
    await editor.getByLabel('条目标题 ' + (index + 1), { exact: true }).fill('实装条目 ' + (index + 1))
    await editor.getByLabel('条目内容 ' + (index + 1), { exact: true }).fill(content)
    const keys = editor.getByLabel('条目关键词 ' + (index + 1), { exact: true })
    await keys.fill('海湾关键词 ' + index); await keys.press('Enter')
  }
  await editor.getByRole('button', { name: '上移条目 2', exact: true }).click()
  let book = await save()
  assert.deepEqual(book.draft.entries.map(item => item.uid), [1, 0])
  await page.reload()
  await page.getByRole('button', { name: '实装海湾世界书', exact: true }).click()
  assert.equal(await editor.getByLabel('条目内容 1', { exact: true }).inputValue(), '灯塔的实装说明')
  const firstExport = await download()
  const document = JSON.parse(firstExport.toString())
  assert.equal(document.entries['1'].displayIndex, 0)
  assert.equal(document.entries['0'].displayIndex, 1)
  assert.equal(document.entries['1'].content, '灯塔的实装说明')
  document.vendor = { preserved: true }
  document.entries['1'].probability = 37
  const file = { name: 'installed-worldbook.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(document)) }
  await choose('导入世界书', file)
  const dialog = page.getByRole('dialog', { name: '导入世界书', exact: true })
  assert.equal(await dialog.getByRole('button', { name: '确认导入世界书', exact: true }).isEnabled(), false)
  await dialog.getByRole('button', { name: '取消导入', exact: true }).click()
  assert.equal((await read(page, endpoint)).data.items.length, 1)
  await choose('导入世界书', file)
  await dialog.getByLabel('导入后的名称', { exact: true }).fill('实装导入的世界书')
  await dialog.getByText('我已核对，确认导入', { exact: true }).click()
  await submitImport()
  const importedExport = JSON.parse((await download()).toString())
  assert.equal(importedExport.vendor.preserved, true)
  assert.equal(importedExport.entries['1'].probability, 37)
  await editor.getByLabel('条目内容 1', { exact: true }).fill('编辑后仍保留导入的其他字段')
  const importedBook = await save()
  const editedExport = JSON.parse((await download()).toString())
  assert.equal(editedExport.vendor.preserved, true)
  assert.equal(editedExport.entries['1'].probability, 37)
  assert.equal(editedExport.entries['1'].content, '编辑后仍保留导入的其他字段')
  const importedPath = endpoint + '/' + importedBook.id
  const beforeCancel = (await read(page, importedPath)).data.version
  await choose('用文件替换世界书', file)
  await dialog.getByRole('button', { name: '取消导入', exact: true }).click()
  assert.equal((await read(page, importedPath)).data.version, beforeCancel)
  await choose('用文件替换世界书', file)
  await dialog.getByText('我已核对，确认导入并替换当前世界书', { exact: true }).click()
  await submitImport()
  assert.equal((await read(page, importedPath)).data.version, beforeCancel + 1)
  assert.equal(await editor.getByLabel('条目内容 1', { exact: true }).inputValue(), '灯塔的实装说明')
  await page.screenshot({ path: lab + '/installed-tavern-worldbooks-1440-dark.png' })
  await page.setViewportSize({ width: 390, height: 844 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  await page.screenshot({ path: lab + '/installed-tavern-worldbooks-390-dark.png' })
  await page.setViewportSize({ width: 1440, height: 900 })
  await editor.getByRole('button', { name: '删除世界书', exact: true }).click()
  await page.getByRole('dialog', { name: '删除世界书', exact: true }).getByRole('button', { name: '删除', exact: true }).click()
  await editor.waitFor({ state: 'detached' })
  assert.equal((await read(page, importedPath)).status, 404)
  book = (await read(page, endpoint + '/' + book.id)).data
  assert.equal(book.draft.name, '实装海湾世界书')
  await page.goto(returnUrl)
  await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return { bookId: book.id, version: book.version, entriesPersisted: true, displayOrderRoundTrip: true,
    opaqueFieldsPreservedAfterEdit: true, explicitReplacement: true, cancellationWithoutWrite: true,
    deletion: true, exportSha256: createHash('sha256').update(firstExport).digest('hex'),
    scannerVerified: false, finalModelPromptVerified: false }

  async function save() {
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/tavern\/worldbooks\/[a-f0-9-]{36}$/.test(new URL(response.url()).pathname))
    await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
    const response = await pending; assert.equal(response.status(), 200)
    await page.getByText('世界书已保存。', { exact: true }).waitFor()
    return response.json()
  }
  async function download() {
    const pending = page.waitForEvent('download')
    await editor.getByRole('button', { name: '下载世界书 JSON', exact: true }).click()
    return readFile(await (await pending).path())
  }
  async function choose(button, file) {
    const pending = page.waitForEvent('filechooser')
    await page.getByRole('button', { name: button, exact: true }).click()
    await (await pending).setFiles(file)
    await page.getByRole('dialog', { name: '导入世界书', exact: true }).waitFor()
  }
  async function submitImport() {
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname.endsWith('/import'))
    await dialog.getByRole('button', { name: '确认导入世界书', exact: true }).click()
    assert.equal((await pending).status(), 200); await dialog.waitFor({ state: 'hidden' })
  }
}
