import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'

export async function prepareInstalledCardImport({ page, expect }) {
  const label = page.getByText('导入前选择内嵌标签', { exact: true })
  const input = page.getByRole('checkbox', { name: '导入前选择内嵌标签', exact: true })
  // Element Plus keeps the native input at 0x0. Its label is the visible control.
  await label.waitFor()
  await expect(input).toBeEnabled()
  if (await input.isChecked()) await label.click()
  await expect(input).not.toBeChecked()
}

export async function importInstalledWorldBookCard({ page, read, expect, file, expectedName }) {
  const pending = page.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/tavern\/characters\/[a-f0-9-]{36}\/card(?:\.png|\.charx)?$/.test(new URL(response.url()).pathname))
  const chooser = page.waitForEvent('filechooser')
  await page.getByRole('button', { name: '导入角色卡', exact: true }).click()
  await (await chooser).setFiles(file)
  const response = await pending
  assert.equal(response.status(), 201)
  const resource = new URL(response.url()).pathname.replace(/\/card(?:\.png|\.charx)?$/, '')
  await expect(page.getByLabel('名称', { exact: true })).toHaveValue(expectedName)
  await expect(page.getByRole('link', { name: '聊天档案', exact: true })).toHaveAttribute('href',
    new RegExp('(?:\\?|&)characterId=' + resource.split('/').at(-1) + '(?:&|$)'))
  const stored = await read(page, resource)
  assert.equal(stored.status, 200)
  assert.equal(stored.data.id, resource.split('/').at(-1))
  assert.equal(stored.data.draft.name, expectedName)
  return stored.data
}

export async function verifyInstalledCharacterWorldBook({ page, read, lab, additionalBookId, expect }) {
  const returnUrl = page.url(), origin = new URL(returnUrl).origin
  const endpoint = '/api/v1/tavern/characters'
  const card = { spec: 'chara_card_v2', spec_version: '2.0', data: {
    name: '实装内嵌世界书角色', description: '已保存卡片描述', personality: '', scenario: '', first_mes: '', mes_example: '',
    extensions: { card_vendor: { preserved: true } }, character_book: {
      name: '实装原始内嵌书', extensions: { root_vendor: true }, token_budget: 345, entries: [
        { id: 9, keys: ['海湾'], content: '实装内嵌正文', enabled: true, insertion_order: 100, priority: 17,
          extensions: { vendor: { preserved: true }, probability: 37 } },
      ],
    },
  } }
  await page.goto(origin + '/ai/characters')
  await prepareInstalledCardImport({ page, expect })
  const imported = await upload({ name: 'embedded-worldbook.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(card)) })
  const rolePath = endpoint + '/' + imported.id
  const additional = await read(page, '/api/v1/tavern/worldbooks/' + additionalBookId)
  assert.equal(additional.status, 200)
  await page.getByRole('button', { name: '角色世界书', exact: true }).click()
  const links = page.getByRole('dialog', { name: '角色世界书', exact: true })
  const selection = links.getByRole('combobox', { name: '连接的世界书', exact: true }).and(links.locator(':enabled:not([aria-disabled="true"])'))
  await selection.focus(); await selection.press('ArrowDown')
  await page.getByRole('option', { name: additional.data.draft.name, exact: true }).click()
  await selection.press('Escape')
  const primary = links.getByRole('combobox', { name: '主世界书', exact: true }).and(links.locator(':enabled:not([aria-disabled="true"])'))
  await primary.focus(); await primary.press('ArrowDown')
  await page.getByRole('listbox', { name: '主世界书', exact: true }).getByRole('option', { name: additional.data.draft.name, exact: true }).click()
  await links.getByRole('button', { name: '保存世界书绑定', exact: true }).click()
  await links.getByText('世界书绑定已保存。', { exact: true }).waitFor()
  await links.getByRole('button', { name: '关闭', exact: true }).click()
  await page.getByLabel('人物描述', { exact: true }).fill('提取时必须保留的未保存描述')
  const panel = page.getByRole('dialog', { name: '提取内嵌世界书', exact: true })
  await page.getByRole('button', { name: '提取内嵌世界书', exact: true }).click()
  await panel.getByLabel('提取后的世界书名称', { exact: true }).waitFor()
  const before = await read(page, '/api/v1/tavern/worldbooks?take=100')
  await panel.getByRole('button', { name: '关闭', exact: true }).click()
  const cancelled = await read(page, '/api/v1/tavern/worldbooks?take=100')
  assert.deepEqual(cancelled.data, before.data)
  await page.getByRole('button', { name: '提取内嵌世界书', exact: true }).click()
  await panel.getByLabel('提取后的世界书名称', { exact: true }).fill('实装提取后的主书')
  await panel.getByText('确认新建世界书并设为主书', { exact: true }).click()
  const extraction = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === rolePath + '/embedded-worldbook')
  await panel.getByRole('button', { name: '确认提取世界书', exact: true }).click()
  const extractedResponse = await extraction
  assert.equal(extractedResponse.status(), 200)
  const result = await extractedResponse.json()
  await panel.getByText('世界书已新建并设为角色主书。原角色文字和附加连接已保留。', { exact: true }).waitFor()
  const binding = await read(page, '/api/v1/tavern/worldbooks/bindings/character/' + imported.id)
  assert.deepEqual(binding.data.bookIds, [additionalBookId, result.bookId])
  assert.equal(binding.data.primaryBookId, result.bookId)
  await page.setViewportSize({ width: 390, height: 844 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  await page.screenshot({ path: lab + '/installed-character-worldbook-390-dark.png' })
  await panel.getByRole('button', { name: '关闭', exact: true }).click()
  assert.equal(await page.getByLabel('人物描述', { exact: true }).inputValue(), '提取时必须保留的未保存描述')
  const downloadPaths = {}
  for (const [format, label] of [['json', 'JSON'], ['png', 'PNG'], ['charx', 'CHARX']]) {
    const pending = page.waitForEvent('download')
    await page.getByRole('button', { name: '下载 ' + label, exact: true }).click()
    const download = await pending
    assert.equal(await download.failure(), null)
    const path = lab + '/installed-character-worldbook.' + format
    await download.saveAs(path)
    downloadPaths[format] = path
  }
  const json = JSON.parse(await readFile(downloadPaths.json, 'utf8'))
  verifyCard(json)
  await page.getByRole('button', { name: '复制角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('实装主书角色副本')
  const copying = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === rolePath + '/copies')
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  const copiedResponse = await copying; assert.equal(copiedResponse.status(), 201)
  const copied = await copiedResponse.json()
  const copiedLinks = await read(page, '/api/v1/tavern/worldbooks/bindings/character/' + copied.id)
  assert.deepEqual(copiedLinks.data.bookIds, binding.data.bookIds)
  assert.equal(copiedLinks.data.primaryBookId, result.bookId)
  const roundTrips = []
  for (const format of ['json', 'png', 'charx']) {
    const value = await upload(downloadPaths[format])
    const preview = await read(page, endpoint + '/' + value.id + '/embedded-worldbook')
    assert.equal(preview.status, 200); assert.equal(preview.data.name, '实装提取后的主书')
    assert.equal(preview.data.entries, 1); assert.equal(preview.data.bindingVersion, 0)
    assert.equal(preview.data.primaryBookId, null)
    const exported = await read(page, endpoint + '/' + value.id + '/card')
    assert.equal(exported.status, 200); verifyCard(exported.data)
    roundTrips.push(value.id)
  }
  await page.setViewportSize({ width: 1440, height: 900 })
  await page.goto(returnUrl)
  await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return { characterId: imported.id, copiedCharacterId: copied.id, roundTripCharacterIds: roundTrips,
    bookId: result.bookId, cancelledWithoutWrite: true, separateDraftPreserved: true,
    primaryAndAdditionalPreserved: true, threeFormatRoundTrip: true, opaqueFieldsPreserved: true,
    copiedBindings: true, finalModelPromptVerified: false }

  async function upload(file) {
    return importInstalledWorldBookCard({ page, read, expect, file, expectedName: card.data.name })
  }
  function verifyCard(value) {
    const data = value.data, book = data.character_book
    assert.equal(data.extensions.card_vendor.preserved, true)
    assert.equal(book.name, '实装提取后的主书'); assert.equal(book.token_budget, 345)
    assert.equal(book.entries.length, 1); assert.equal(book.entries[0].content, '实装内嵌正文')
    assert.equal(book.entries[0].priority, 17); assert.equal(book.entries[0].extensions.vendor.preserved, true)
  }
}
