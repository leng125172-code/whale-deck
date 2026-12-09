import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'

// Run after the independent Persona binding proof has removed its synthetic identities.
export async function verifyInstalledPersonaBackups({ page, read, lab }) {
  const endpoint = '/api/v1/tavern/personas'
  const returnUrl = page.url()
  const origin = new URL(returnUrl).origin
  const initial = await read(page, endpoint)
  assert.equal(initial.status, 200)
  assert.deepEqual(initial.data.draft.personas, [])
  // Create a real private book through the product before testing reference-only configuration backup.
  await page.goto(origin + '/ai/worlds')
  await page.getByRole('button', { name: '新建世界书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByLabel('世界书名称', { exact: true }).fill('Persona 备份临时专属书')
  await editor.getByRole('button', { name: '添加世界书条目', exact: true }).click()
  await editor.getByLabel('条目内容 1', { exact: true }).fill('此正文不能出现在 Persona 配置备份')
  const bookSaved = page.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/tavern\/worldbooks\/[a-f0-9-]{36}$/.test(new URL(response.url()).pathname))
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  const bookResponse = await bookSaved
  assert.equal(bookResponse.status(), 200)
  const book = await bookResponse.json()
  const source = await read(page, '/api/v1/ai/conversations/' + new URL(returnUrl).pathname.split('/').at(-1))
  assert.equal(source.status, 200)
  await page.goto(origin + '/ai/chat?characterId=' + source.data.conversation.characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('Persona 备份实装验收')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('heading', { name: 'Persona 备份实装验收', exact: true }).waitFor()
  const chatPath = '/api/v1/ai/conversations/' + new URL(page.url()).pathname.split('/').at(-1)
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  const show = () => page.getByRole('button', { name: /^我的 Persona/ }).click()
  await show()
  await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('实装备份者')
  await panel.getByLabel('Persona 描述 1', { exact: true }).fill('真实来宾中往返的 Persona 描述')
  await panel.getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true }).click()
  await save()
  await show()
  await toggleBook()
  await panel.getByRole('button', { name: '绑定当前聊天到已保存 Persona', exact: true }).click()
  await panel.getByRole('button', { name: '解除当前聊天绑定', exact: true }).waitFor()
  const downloadPromise = page.waitForEvent('download')
  await panel.getByRole('button', { name: '下载 Persona 配置备份', exact: true }).click()
  const download = await downloadPromise
  assert.equal(download.suggestedFilename(), 'whaledeck-personas.json')
  const bytes = await readFile(await download.path())
  const backup = JSON.parse(bytes.toString())
  assert.equal(backup.format, 'whaledeck.personas')
  assert.equal(backup.schemaVersion, 2)
  assert.equal(backup.draft.personas[0].name, '实装备份者')
  assert.equal(backup.draft.characterConnections.length, 1)
  assert.deepEqual(Object.keys(backup).sort(), ['draft', 'format', 'schemaVersion', 'worldBooks'])
  assert.deepEqual(backup.worldBooks, [{ personaId: backup.draft.personas[0].id, bookId: book.id }])
  assert.equal(bytes.toString().includes('此正文不能出现在 Persona 配置备份'), false)
  const bindingPath = '/api/v1/tavern/worldbooks/bindings/persona/' + backup.draft.personas[0].id
  await toggleBook()
  assert.deepEqual((await read(page, bindingPath)).data.bookIds, [])
  const before = (await read(page, chatPath)).data.conversation
  assert.equal(before.personaId, backup.draft.personas[0].id)
  assert.equal(bytes.toString().includes(before.id), false)
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('备份之后修改')
  await save()
  await show()
  const input = panel.getByLabel('Persona 备份文件', { exact: true })
  const file = { name: 'whaledeck-personas.json', mimeType: 'application/json', buffer: bytes }
  await input.setInputFiles(file)
  const confirmation = panel.getByRole('region', { name: '确认恢复 Persona 配置', exact: true })
  await confirmation.waitFor()
  assert.equal(await confirmation.getByRole('button', { name: '确认恢复 Persona 配置', exact: true }).isEnabled(), false)
  await page.screenshot({ path: lab + '/installed-tavern-persona-backup-review-1440-dark.png' })
  const beforeCancel = (await read(page, endpoint)).data.version
  await confirmation.getByRole('button', { name: '取消恢复 Persona 配置', exact: true }).click()
  assert.equal((await read(page, endpoint)).data.version, beforeCancel)
  assert.deepEqual((await read(page, bindingPath)).data.bookIds, [])
  await input.setInputFiles(file)
  await confirmation.getByText('我已核对，替换当前 Persona 配置', { exact: true }).click()
  const restoredResponse = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === endpoint + '/restore')
  await confirmation.getByRole('button', { name: '确认恢复 Persona 配置', exact: true }).click()
  assert.equal((await restoredResponse).status(), 200)
  await panel.waitFor({ state: 'hidden' })
  const restored = (await read(page, endpoint)).data
  assert.deepEqual(restored.draft, backup.draft)
  assert.deepEqual((await read(page, bindingPath)).data.bookIds, [book.id])
  const after = (await read(page, chatPath)).data.conversation
  assert.equal(after.version, before.version)
  assert.equal(after.personaId, before.personaId)
  await page.reload()
  await page.getByRole('button', { name: '我的 Persona：实装备份者', exact: true }).waitFor()
  await show()
  assert.equal(await panel.getByLabel('Persona 描述 1', { exact: true }).inputValue(), backup.draft.personas[0].description)
  await page.screenshot({ path: lab + '/installed-tavern-persona-backup-restored-1440-dark.png' })
  await panel.getByRole('button', { name: '移除此 Persona 1', exact: true }).click()
  await save()
  assert.equal((await read(page, bindingPath)).status, 404)
  await page.goto(origin + '/ai/worlds')
  await page.getByRole('button', { name: book.draft.name, exact: true }).click()
  await editor.getByRole('button', { name: '删除世界书', exact: true }).click()
  await page.getByRole('dialog', { name: '删除世界书', exact: true }).getByRole('button', { name: '删除', exact: true }).click()
  await editor.waitFor({ state: 'detached' })
  assert.equal((await read(page, '/api/v1/tavern/worldbooks/' + book.id)).status, 404)
  await page.goto(returnUrl)
  await record.waitFor()
  return { conversationId: before.id, backupSha256: createHash('sha256').update(bytes).digest('hex'),
    configurationRoundTrip: true, characterConnections: true, cancellationPreservesVersion: true,
    existingChatBindingPreserved: true, excludesImagesAndChatBindings: true, persistedAfterReload: true,
    worldBookReferencesRoundTrip: true, excludesWorldBookBodies: true, removedIdentityClearsWorldBook: true,
    finalModelPromptVerified: false }

  async function save() {
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === endpoint)
    await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
    assert.equal((await pending).status(), 200)
    await panel.waitFor({ state: 'hidden' })
  }

  async function toggleBook() {
    await panel.getByRole('button', { name: 'Persona 世界书', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: 'Persona 世界书', exact: true })
    const select = dialog.getByRole('combobox', { name: '连接的世界书', exact: true })
      .and(dialog.locator(':enabled:not([aria-disabled="true"])'))
    await select.focus(); await select.press('ArrowDown')
    await page.getByRole('option', { name: book.draft.name, exact: true }).click()
    await select.press('Escape')
    const updated = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname.startsWith('/api/v1/tavern/worldbooks/bindings/persona/'))
    await dialog.getByRole('button', { name: '保存世界书绑定', exact: true }).click()
    assert.equal((await updated).status(), 200)
    await dialog.getByText('世界书绑定已保存。', { exact: true }).waitFor()
    await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  }
}
