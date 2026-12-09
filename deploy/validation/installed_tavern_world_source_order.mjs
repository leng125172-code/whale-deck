import assert from 'node:assert/strict'
import { normalizeInstalledWorldActivationSettings, saveInstalledWorldActivationSettings } from './installed_tavern_world_activation_settings.mjs'

const booksPath = '/api/v1/tavern/worldbooks'
const settingsPath = '/api/v1/tavern/worldbook-scan-settings'
const orders = [900, 700, 1, 500, 0]
const cases = [['character-first', [2, 4, 1, 0, 3]], ['global-first', [2, 4, 0, 3, 1]], ['evenly', [2, 4, 0, 1, 3]]]
const labels = { global: '全局世界书', character: '角色世界书', persona: 'Persona 世界书', chat: '聊天世界书' }

// Synthetic installed-owner proof. All writes are product UI actions; reads retain the normal BFF session.
export async function verifyInstalledWorldSourceOrder({ page, read, expect, lab, targetIds }) {
  const returnUrl = page.url(), origin = new URL(returnUrl).origin, viewport = page.viewportSize()
  const originalSettings = await read(page, settingsPath); assert.equal(originalSettings.status, 200)
  const originalDraft = normalizeInstalledWorldActivationSettings(originalSettings.data.draft)
  const originalBindings = {}
  for (const [scope, id] of Object.entries(targetIds)) {
    const stored = await read(page, booksPath + '/bindings/' + scope + '/' + id)
    assert.equal(stored.status, 200); originalBindings[scope] = stored.data
  }
  assert.deepEqual(Object.keys(originalBindings).sort(), ['character', 'chat', 'global', 'persona'])
  const role = await read(page, '/api/v1/tavern/characters/' + targetIds.character); assert.equal(role.status, 200)
  const personas = await read(page, '/api/v1/tavern/personas'); assert.equal(personas.status, 200)
  const personaIndex = personas.data.draft.personas.findIndex(item => item.id === targetIds.persona); assert.ok(personaIndex >= 0)
  const created = []
  for (let index = 0; index < 5; index++) {
    await page.goto(origin + '/ai/worlds')
    await page.getByRole('button', { name: '新建世界书', exact: true }).click()
    const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
    await editor.getByLabel('世界书名称', { exact: true }).fill('实装来源排序 ' + index)
    for (let uid = 0; uid < 2; uid++) {
      await editor.getByRole('button', { name: '添加世界书条目', exact: true }).click()
      await editor.getByLabel('条目标题 ' + (uid + 1), { exact: true }).fill('来源条目 ' + index + '.' + uid)
      await editor.getByLabel('条目内容 ' + (uid + 1), { exact: true }).fill('SOURCE_ORDER_PRIVATE_BODY_' + index + '.' + uid)
      await editor.getByText('常驻条目 ' + (uid + 1), { exact: true }).click()
      const order = editor.getByRole('spinbutton', { name: '插入顺序 ' + (uid + 1), exact: true })
      await expect(order).toBeEnabled(); await order.fill(String(orders[index])); await order.press('Tab')
    }
    await editor.getByRole('button', { name: '上移条目 2', exact: true }).click()
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/tavern\/worldbooks\/[a-f0-9-]{36}$/.test(new URL(response.url()).pathname))
    await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
    const response = await pending; assert.equal(response.status(), 200)
    const path = new URL(response.url()).pathname, stored = await read(page, path)
    assert.equal(stored.status, 200); assert.equal(stored.data.draft.name, '实装来源排序 ' + index)
    assert.deepEqual(stored.data.draft.entries.map(item => item.uid), [1, 0])
    assert.ok(stored.data.draft.entries.every(item => item.constant && item.order === orders[index]))
    created.push(stored.data)
  }
  await bind('global', [created[0].id, created[3].id])
  await bind('character', [created[1].id, created[3].id], created[1].id)
  await bind('chat', [created[2].id])
  await bind('persona', [created[4].id])
  let previous = null
  const strategies = []
  for (const [strategy, indices] of cases) {
    await page.goto(origin + '/ai/worlds')
    const saved = await saveInstalledWorldActivationSettings({ page, read, expect, values: { ...originalDraft, insertionStrategy: strategy } })
    if (previous) assert.equal((await read(page, previous.path + '&snapshot=' + previous.hash)).status, 409)
    if (strategy === 'evenly') await page.setViewportSize({ width: 390, height: 844 })
    await page.goto(origin + '/ai/chat/' + targetIds.chat)
    const record = page.getByRole('region', { name: '聊天记录', exact: true })
    const contextButton = record.getByRole('button', { name: '检查基础上下文', exact: true })
    await expect(contextButton).toBeEnabled()
    const contextPending = page.waitForResponse(response => response.request().method() === 'GET' && new URL(response.url()).pathname === '/api/v1/ai/conversations/' + targetIds.chat + '/context')
    await contextButton.click(); const contextResponse = await contextPending; assert.equal(contextResponse.status(), 200)
    const context = await contextResponse.json(); assert.equal(context.personaId, targetIds.persona)
    const panel = page.getByRole('region', { name: '世界书关键词检查', exact: true })
    const scanPending = page.waitForResponse(response => response.request().method() === 'GET' && new URL(response.url()).pathname === '/api/v1/ai/conversations/' + targetIds.chat + '/worldbook-scan')
    await panel.getByRole('button', { name: '检查已保存世界书关键词', exact: true }).click()
    const scanResponse = await scanPending; assert.equal(scanResponse.status(), 200)
    const url = new URL(scanResponse.url()), path = url.pathname + url.search
    const scanned = await read(page, path); assert.equal(scanned.status, 200)
    const scan = scanned.data; assert.equal(scan.settingsVersion, saved.version); assert.equal(scan.settings.insertionStrategy, strategy)
    assert.equal(scan.entries, 10); assert.equal(scan.matched, 10); assert.equal(scan.unresolved, 0)
    assert.equal(scan.activationEvaluated, false); assert.equal(scan.promptApplied, false)
    assert.equal(JSON.stringify(scan).includes('SOURCE_ORDER_PRIVATE_BODY_'), false)
    assert.deepEqual(scan.items.map(item => item.bookId), indices.flatMap(index => [created[index].id, created[index].id]))
    assert.deepEqual(scan.items.map(item => item.uid), indices.flatMap(() => [0, 1]))
    assert.ok(scan.items.every(item => item.bookVersion === created.find(book => book.id === item.bookId).version))
    assert.ok(scan.items.filter(item => item.bookId === created[3].id).every(item => item.sourceScope === 'global'))
    assert.ok(scan.items.filter(item => item.bookId === created[4].id).every(item => item.sourceScope === 'persona'))
    await expect(panel.getByRole('listitem')).toHaveCount(10)
    for (let index = 0; index < 10; index++) await expect(panel.getByRole('listitem').nth(index)).toContainText(scan.items[index].title)
    const firstUrl = new URL(url); firstUrl.searchParams.set('take', '3')
    const first = await read(page, firstUrl.pathname + firstUrl.search); assert.equal(first.status, 200); assert.equal(first.data.nextOffset, 3)
    const secondUrl = new URL(url); secondUrl.searchParams.set('offset', '3'); secondUrl.searchParams.set('take', '100'); secondUrl.searchParams.set('snapshot', first.data.snapshotHash)
    const second = await read(page, secondUrl.pathname + secondUrl.search); assert.equal(second.status, 200)
    assert.equal(first.data.snapshotHash, scan.snapshotHash); assert.equal(second.data.snapshotHash, scan.snapshotHash)
    assert.deepEqual([...first.data.items, ...second.data.items], scan.items)
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    await page.screenshot({ path: lab + '/installed-world-source-order-' + strategy + '.png' })
    strategies.push({ strategy, settingsVersion: saved.version, snapshotHash: scan.snapshotHash, entries: scan.entries })
    previous = { path, hash: scan.snapshotHash }
  }
  await page.setViewportSize(viewport)
  for (const [scope, original] of Object.entries(originalBindings)) await bind(scope, original.bookIds, original.primaryBookId ?? null)
  await page.goto(origin + '/ai/worlds')
  const restored = await saveInstalledWorldActivationSettings({ page, read, expect, values: originalDraft })
  assert.deepEqual(restored.draft, originalDraft)
  for (const book of created) {
    await page.goto(origin + '/ai/worlds')
    await page.getByRole('button', { name: book.draft.name, exact: true }).click()
    const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
    await editor.getByRole('button', { name: '删除世界书', exact: true }).click()
    await page.getByRole('dialog', { name: '删除世界书', exact: true }).getByRole('button', { name: '删除', exact: true }).click()
    await expect(editor).toBeHidden(); assert.equal((await read(page, booksPath + '/' + book.id)).status, 404)
  }
  for (const [scope, original] of Object.entries(originalBindings)) {
    const restoredBinding = await read(page, booksPath + '/bindings/' + scope + '/' + targetIds[scope]); assert.equal(restoredBinding.status, 200)
    assert.deepEqual(restoredBinding.data.bookIds, original.bookIds)
    if (scope === 'character') assert.equal(restoredBinding.data.primaryBookId ?? null, original.primaryBookId ?? null)
  }
  await page.goto(returnUrl)
  await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return { strategies, createdBookIds: created.map(item => item.id), allThreeStrategies: true,
    stableUidOrder: true, duplicateBookDedup: true, sameSnapshotPagination: true, staleSnapshotRejected: true,
    originalBindingsRestored: true, originalSettingsRestored: true, temporaryBooksDeleted: true,
    activationEvaluated: false, finalModelPromptVerified: false }

  async function bind(scope, ids, primary = null) {
    let parent = null
    if (scope === 'global') await page.goto(origin + '/ai/worlds')
    else if (scope === 'character') {
      await page.goto(origin + '/ai/characters')
      const library = page.getByRole('region', { name: '角色列表', exact: true })
      const search = library.getByRole('textbox', { name: '角色名称', exact: true })
      await expect(search).toBeEnabled(); await search.fill(role.data.draft.name)
      await library.getByRole('button', { name: '搜索', exact: true }).click()
      await page.getByRole('button', { name: role.data.draft.name, exact: true }).click()
    } else {
      await page.goto(origin + '/ai/chat/' + targetIds.chat)
      await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
      if (scope === 'persona') {
        const entry = page.getByRole('button', { name: /^我的 Persona/ }); await expect(entry).toBeEnabled(); await entry.click()
        parent = page.getByRole('dialog', { name: '我的 Persona', exact: true })
      }
    }
    const button = (parent ?? page).getByRole('button', { name: labels[scope], exact: true })
    await (scope === 'persona' ? button.nth(personaIndex) : button).click()
    const dialog = page.getByRole('dialog', { name: labels[scope], exact: true })
    const current = await read(page, booksPath + '/bindings/' + scope + '/' + targetIds[scope]); assert.equal(current.status, 200)
    const names = new Map(current.data.availableBooks.map(book => [book.id, book.name]))
    const select = dialog.getByRole('combobox', { name: '连接的世界书', exact: true }).and(dialog.locator(':enabled:not([aria-disabled="true"])'))
    await expect(select).toBeEnabled(); await select.focus(); await select.press('ArrowDown')
    for (const id of current.data.bookIds.filter(id => !ids.includes(id))) { assert.ok(names.has(id)); await page.getByRole('option', { name: names.get(id), exact: true }).click() }
    for (const id of ids.filter(id => !current.data.bookIds.includes(id))) { assert.ok(names.has(id)); await page.getByRole('option', { name: names.get(id), exact: true }).click() }
    if (await select.getAttribute('aria-expanded') === 'true') await select.press('Escape')
    await expect(select).toHaveAttribute('aria-expanded', 'false')
    if (scope === 'character' && primary) {
      const choice = dialog.getByRole('combobox', { name: '主世界书', exact: true }).and(dialog.locator(':enabled:not([aria-disabled="true"])'))
      await choice.focus(); await choice.press('ArrowDown')
      await page.getByRole('listbox', { name: '主世界书', exact: true }).getByRole('option', { name: names.get(primary), exact: true }).click()
      if (await choice.getAttribute('aria-expanded') === 'true') await choice.press('Escape')
      await expect(choice).toHaveAttribute('aria-expanded', 'false')
    }
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === booksPath + '/bindings/' + scope + '/' + targetIds[scope])
    await dialog.getByRole('button', { name: '保存世界书绑定', exact: true }).click(); assert.equal((await pending).status(), 200)
    await dialog.getByText('世界书绑定已保存。', { exact: true }).waitFor()
    const stored = await read(page, booksPath + '/bindings/' + scope + '/' + targetIds[scope]); assert.equal(stored.status, 200); assert.deepEqual(stored.data.bookIds, ids)
    if (scope === 'character') assert.equal(stored.data.primaryBookId ?? null, primary)
    await dialog.getByRole('button', { name: '关闭', exact: true }).click(); await expect(dialog).toBeHidden()
    if (parent) { await parent.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click(); await expect(parent).toBeHidden() }
  }
}
