import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'

const endpoint = '/api/v1/tavern/regex'
const globalId = '00000000-0000-0000-0000-000000000000'

// Isolated synthetic owner only. Every write uses the product UI. The optional
// preparePage hook installs browser-fixture routes; it does not replace business steps.
export async function verifyInstalledRegex({ page, read, expect, lab, preparePage = async () => {} }) {
  await page.waitForURL(/\/ai\/chat\/[a-f0-9-]{36}(?:[?#].*)?$/)
  await expect(page.getByRole('button', { name: '检查基础上下文', exact: true })).toBeEnabled()
  const returnUrl = page.url(), viewport = page.viewportSize()
  const chatId = new URL(returnUrl).pathname.match(/^\/ai\/chat\/([a-f0-9-]{36})$/)?.[1]
  assert.ok(chatId, 'Start from a saved owned chat')
  const chatPath = '/api/v1/ai/conversations/' + chatId
  const beforeChat = await read(page, chatPath); assert.equal(beforeChat.status, 200)
  const roleId = beforeChat.data.conversation.characterId
  const role = await read(page, '/api/v1/tavern/characters/' + roleId); assert.equal(role.status, 200)
  const globalPath = endpoint + '/' + globalId, rolePath = endpoint + '/' + roleId
  const initialGlobal = (await get(globalPath)), initialRole = (await get(rolePath))
  // Refuse to replace any pre-existing scripts. This proof deliberately uses a fresh QA owner.
  assert.deepEqual(initialGlobal.scripts, []); assert.deepEqual(initialRole.scripts, [])
  assert.equal(initialRole.enabled, false)
  const dialog = await open(page)
  await setFlag(dialog, '启用我的正则扩展', true)
  await dialog.getByRole('button', { name: '新增正则规则', exact: true }).click()
  const longName = 'R'.repeat(120)
  await dialog.getByLabel('规则名称', { exact: true }).fill(longName)
  await dialog.getByLabel('查找表达式', { exact: true }).fill('/seed/g')
  await dialog.getByLabel('替换文本', { exact: true }).fill('stage')
  await setFlag(dialog, '限制最小深度', true)
  await dialog.getByRole('spinbutton', { name: '最小深度', exact: true }).fill('2')
  await dialog.getByRole('spinbutton', { name: '最小深度', exact: true }).press('Tab')
  await dialog.getByRole('button', { name: '新增移除片段', exact: true }).click()
  await dialog.getByLabel('移除片段 1', { exact: true }).fill('甲\n乙')
  const created = await save(page, dialog, globalPath)
  assert.equal(created.version, initialGlobal.version + 1)
  assert.equal(created.scripts[0].minDepth, 2); assert.deepEqual(created.scripts[0].trimStrings, ['甲\n乙'])
  const originalId = created.scripts[0].id
  await dialog.getByRole('button', { name: '复制当前规则', exact: true }).click()
  await dialog.getByLabel('规则名称', { exact: true }).fill('实装角色规则')
  await dialog.getByLabel('查找表达式', { exact: true }).fill('/stage/g')
  const replacement = '{{char}}:$0 <img src=x onerror=alert(1)>'
  await dialog.getByLabel('替换文本', { exact: true }).fill(replacement)
  await dialog.getByRole('button', { name: '上移规则', exact: true }).click()
  const reordered = await save(page, dialog, globalPath)
  assert.equal(reordered.scripts[1].id, originalId)
  const scopedId = reordered.scripts[0].id; assert.notEqual(scopedId, originalId)
  await dialog.getByRole('button', { name: '下移规则', exact: true }).click()
  const ordered = await save(page, dialog, globalPath)
  assert.deepEqual(ordered.scripts.map(rule => rule.id), [originalId, scopedId])
  const moving = response(page, 'POST', globalPath + '/move')
  await dialog.getByRole('button', { name: '移动到当前角色', exact: true }).click()
  await confirm(page)
  const moved = await result(moving, 200)
  assert.equal(moved.source.version, ordered.version + 1)
  assert.equal(moved.target.version, initialRole.version + 1)
  assert.equal(moved.target.enabled, false)
  assert.deepEqual(moved.source.scripts.map(rule => rule.id), [originalId])
  assert.deepEqual(moved.target.scripts.map(rule => rule.id), [scopedId])
  await dialog.getByRole('button', { name: '当前角色规则', exact: true }).click()
  await expect(dialog.getByLabel('规则名称', { exact: true })).toHaveValue('实装角色规则')
  const beforeExport = await download(page, dialog)
  const portable = JSON.parse(beforeExport.toString())
  portable.enabled = true
  portable.scripts[0].characterAllowed = true
  portable.scripts[0].vendor = { text: '<img src=x onerror=alert(1)>', legacy: null }
  const imported = await importFile(Buffer.from(JSON.stringify(portable)), 200)
  assert.equal(imported.enabled, false)
  assert.deepEqual(imported.scripts[0].source.vendor, portable.scripts[0].vendor)
  const exportedBytes = await download(page, dialog)
  const exported = JSON.parse(exportedBytes.toString())
  assert.deepEqual(exported.scripts[0].vendor, portable.scripts[0].vendor)
  assert.equal(exported.scripts[0].replaceString, replacement)
  await setFlag(dialog, '测试包含深度', true)
  await dialog.getByRole('spinbutton', { name: '测试深度', exact: true }).fill('2')
  await dialog.getByRole('spinbutton', { name: '测试深度', exact: true }).press('Tab')
  await dialog.getByLabel('正则测试输入', { exact: true }).fill('seed')
  const unconsented = await inspect()
  assert.equal(unconsented.result.text, 'stage')
  assert.ok(unconsented.result.decisions.some(row => row.scope === 'character' && row.status === 'scope-not-allowed'))
  await setFlag(dialog, '允许执行当前角色规则', true)
  await save(page, dialog, rolePath)
  const inspected = await inspect()
  const expectedText = role.data.draft.name + ':stage <img src=x onerror=alert(1)>'
  assert.equal(inspected.result.text, expectedText); assert.equal(inspected.persisted, false)
  assert.ok(inspected.result.decisions.some(row => row.scope === 'character' && row.status === 'applied'))
  await expect(dialog.getByLabel('正则测试输出', { exact: true })).toHaveText(expectedText)
  await expect(dialog.locator('img')).toHaveCount(0)
  const savedCard = await read(page, '/api/v1/tavern/characters/' + roleId)
  assert.equal(savedCard.status, 200); assert.ok(savedCard.data.version > 1)
  const cardPath = '/api/v1/tavern/characters/' + roleId + '/card?expectedVersion='
  const encoded = await read(page, cardPath + savedCard.data.version)
  assert.equal(encoded.status, 200)
  const embedded = encoded.data.data.extensions.regex_scripts
  assert.equal(embedded.length, 1); assert.equal(embedded[0].id, scopedId)
  assert.equal(embedded[0].replaceString, replacement)
  assert.deepEqual(embedded[0].vendor, portable.scripts[0].vendor)
  assert.equal((await read(page, cardPath + (savedCard.data.version - 1))).status, 409)
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 900 })
    const output = dialog.getByLabel('正则测试输出', { exact: true })
    await output.scrollIntoViewIfNeeded(); await expect(output).toBeVisible()
    await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    assert.equal(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth + 1), true)
    await page.screenshot({ path: lab + '/installed-regex-' + width + '.png' })
  }
  const beforeInvalid = await get(rolePath)
  await dialog.getByLabel('规则名称', { exact: true }).fill('无效文件后保留草稿')
  await importFile(Buffer.from('{}'), 400)
  await expect(dialog.getByLabel('规则名称', { exact: true })).toHaveValue('无效文件后保留草稿')
  assert.deepEqual(await get(rolePath), beforeInvalid)
  await dialog.getByRole('button', { name: '重新读取规则', exact: true }).click()
  await confirm(page)
  await expect(dialog.getByLabel('规则名称', { exact: true })).toHaveValue('实装角色规则')
  await dialog.getByLabel('替换文本', { exact: true }).fill('未保存的冲突草稿')
  const other = await page.context().newPage()
  let concurrent
  try {
    await preparePage(other); await other.goto(returnUrl)
    await other.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
    const second = await open(other)
    await second.getByRole('button', { name: '当前角色规则', exact: true }).click()
    await second.getByLabel('规则名称', { exact: true }).fill('第二个标签页已保存')
    concurrent = await save(other, second, rolePath)
  } finally { await other.close() }
  const conflicting = response(page, 'PUT', rolePath)
  await dialog.getByRole('button', { name: '保存正则规则', exact: true }).click()
  await result(conflicting, 409)
  await expect(dialog.getByLabel('替换文本', { exact: true })).toHaveValue('未保存的冲突草稿')
  await dialog.getByRole('button', { name: '保留正则草稿', exact: true }).click()
  await dialog.getByRole('button', { name: '放弃正则草稿并重载', exact: true }).click()
  await confirm(page, '取消')
  await expect(dialog.getByLabel('替换文本', { exact: true })).toHaveValue('未保存的冲突草稿')
  await dialog.getByRole('button', { name: '放弃正则草稿并重载', exact: true }).click()
  await confirm(page)
  await expect(dialog.getByLabel('规则名称', { exact: true })).toHaveValue('第二个标签页已保存')
  await expect(dialog.getByLabel('替换文本', { exact: true })).toHaveValue(replacement)
  assert.equal((await get(rolePath)).version, concurrent.version)
  await dialog.getByRole('button', { name: '移除当前规则', exact: true }).click()
  await setFlag(dialog, '允许执行当前角色规则', initialRole.enabled)
  await save(page, dialog, rolePath)
  await dialog.getByRole('button', { name: '我的全局规则', exact: true }).click()
  await dialog.getByRole('button', { name: '移除当前规则', exact: true }).click()
  await setFlag(dialog, '启用我的正则扩展', initialGlobal.enabled)
  await save(page, dialog, globalPath)
  const finalGlobal = await get(globalPath), finalRole = await get(rolePath)
  assert.deepEqual(finalGlobal.scripts, []); assert.deepEqual(finalRole.scripts, [])
  assert.equal(finalGlobal.enabled, initialGlobal.enabled); assert.equal(finalRole.enabled, initialRole.enabled)
  const restoredCard = await read(page, '/api/v1/tavern/characters/' + roleId)
  const restoredExport = await read(page, cardPath + restoredCard.data.version)
  assert.equal(restoredExport.status, 200); assert.deepEqual(restoredExport.data.data.extensions.regex_scripts, [])
  assert.deepEqual((await read(page, chatPath)).data, beforeChat.data)
  if (viewport) await page.setViewportSize(viewport)
  await page.goto(returnUrl)
  await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return { roleId, conversationId: chatId, createdCopiedReorderedAndDeleted: true,
    moveFencedBothVersions: true, importedScopeConsentPreserved: true, opaqueMetadataRoundTripped: true,
    readOnlyIdentityMacroComparison: true, literalOutputVerified: true, invalidImportAtomic: true,
    competingTabConflictVerified: true, explicitKeepCancelDiscardVerified: true, originalEmptyScopesRestored: true,
    chatAndHistoryUnchanged: true, cardScopeExportVerified: true, staleCardExportRejected: true, cardRulesClearedOnRestore: true, exportSha256: createHash('sha256').update(exportedBytes).digest('hex'),
    finalModelPromptVerified: false, stscriptIntegrationVerified: false, completePermissionsVerified: false }

  async function get(path) { const value = await read(page, path); assert.equal(value.status, 200); return value.data }
  async function importFile(bytes, status) {
    const waiting = response(page, 'PUT', rolePath + '/import')
    await dialog.getByLabel('导入正则文件', { exact: true }).setInputFiles({ name: 'installed-regex.json', mimeType: 'application/json', buffer: bytes })
    await confirm(page); return result(waiting, status)
  }
  async function inspect() {
    const waiting = response(page, 'POST', endpoint + '/test')
    await dialog.getByRole('button', { name: '运行正则对照', exact: true }).click()
    const value = await result(waiting, 200); assert.equal(value.persisted, false); return value
  }
  async function open(target) {
    await target.getByRole('button', { name: '正则规则', exact: true }).click()
    const value = target.getByRole('dialog', { name: '正则规则', exact: true })
    await expect(value.getByRole('button', { name: '新增正则规则', exact: true })).toBeEnabled()
    return value
  }
  async function setFlag(target, name, enabled) {
    const input = target.getByRole('checkbox', { name, exact: true })
    if (await input.isChecked() !== enabled) await target.getByText(name, { exact: true }).click()
    if (enabled) await expect(input).toBeChecked(); else await expect(input).not.toBeChecked()
  }
  async function confirm(target, name = '确认') {
    const modal = target.getByRole('dialog', { name: '确认操作', exact: true })
    await modal.getByRole('button', { name, exact: true }).click(); await expect(modal).toBeHidden()
  }
  function response(target, method, path) {
    return target.waitForResponse(value => value.request().method() === method && new URL(value.url()).pathname === path)
  }
  async function result(waiting, status) {
    const value = await waiting; assert.equal(value.status(), status); return value.json()
  }
  async function save(target, area, path) {
    const waiting = response(target, 'PUT', path)
    await area.getByRole('button', { name: '保存正则规则', exact: true }).click()
    const value = await result(waiting, 200)
    await expect(area.getByText('正则规则已保存。', { exact: true })).toBeVisible()
    return value
  }
  async function download(target, area) {
    const waiting = target.waitForEvent('download')
    await area.getByRole('button', { name: '导出已保存规则', exact: true }).click()
    return readFile(await (await waiting).path())
  }
}
