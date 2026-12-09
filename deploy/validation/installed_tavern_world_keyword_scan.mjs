import assert from 'node:assert/strict'

// Run after the independent four-scope binding proof. All writes use the product UI and synthetic owner.
export async function verifyInstalledWorldKeywordScan({ page, read, lab, bookId, conversationId, expect }) {
  const returnUrl = page.url(), origin = new URL(returnUrl).origin
  const settingsPath = '/api/v1/tavern/worldbook-scan-settings'
  const original = await read(page, settingsPath)
  assert.equal(original.status, 200)
  const initial = original.data
  const book = await read(page, '/api/v1/tavern/worldbooks/' + bookId)
  assert.equal(book.status, 200)
  const key = book.data.draft.entries.find(entry => entry.uid === 0).keys[0]
  let inspectedPath = ''
  let saved = await settings({ ...initial.draft, depth: 1, includeNames: true, caseSensitive: false, wholeWords: false })
  await page.goto(origin + '/ai/chat/' + conversationId)
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByLabel('发言', { exact: true }).fill('实装关键词检查：' + key)
  const posting = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === '/api/v1/ai/conversations/' + conversationId + '/messages')
  await record.getByRole('button', { name: '保存发言', exact: true }).click()
  assert.equal((await posting).status(), 200)
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const panel = page.getByRole('region', { name: '世界书关键词检查', exact: true })
  const first = await inspect()
  assert.equal(first.settingsVersion, saved.version)
  assert.equal(first.entries, book.data.draft.entries.length)
  assert.equal(first.matched, 1)
  assert.equal(first.unresolved, 0)
  assert.equal(first.items.find(entry => entry.uid === 0).status, 'matched')
  assert.ok(first.items.every(entry => entry.bookId === bookId && entry.bookVersion === book.data.version))
  assert.equal(first.activationEvaluated, false)
  assert.equal(first.promptApplied, false)
  assert.equal('content' in first.items[0], false)
  const firstHash = first.snapshotHash
  const firstPath = inspectedPath
  await page.setViewportSize({ width: 390, height: 844 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  await page.screenshot({ path: lab + '/installed-world-keyword-scan-390-dark.png' })
  await page.setViewportSize({ width: 1440, height: 900 })
  saved = await settings({ ...initial.draft, depth: 0, includeNames: true, caseSensitive: false, wholeWords: false })
  await page.goto(origin + '/ai/chat/' + conversationId)
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const second = await inspect()
  assert.equal(second.settingsVersion, saved.version)
  assert.equal(second.matched, 0)
  assert.notEqual(second.snapshotHash, firstHash)
  const stale = await read(page, firstPath + '&snapshot=' + firstHash)
  assert.equal(stale.status, 409)
  await settings(initial.draft)
  await page.goto(returnUrl)
  await record.waitFor()
  return { bookId, conversationId, initialKeywordMatch: true, depthZeroSuppressesMatch: true,
    settingsPersisted: true, staleSnapshotRejected: true, excludesBookBodies: true,
    activationEvaluated: false, finalModelPromptVerified: false }

  async function settings(draft) {
    await page.goto(origin + '/ai/worlds')
    await page.getByRole('button', { name: '世界书扫描设置', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '世界书扫描设置', exact: true })
    const depth = dialog.getByRole('spinbutton', { name: '消息扫描深度', exact: true })
      .and(dialog.locator(':enabled:not([aria-disabled="true"])'))
    await depth.fill(String(draft.depth)); await depth.press('Tab')
    for (const [name, value] of [['扫描发言者名称', draft.includeNames], ['区分关键词大小写', draft.caseSensitive], ['匹配完整词', draft.wholeWords]]) {
      const input = dialog.getByRole('checkbox', { name, exact: true })
      await expect(input).toBeEnabled()
      if (await input.isChecked() !== value) await dialog.getByText(name, { exact: true }).click()
    }
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === settingsPath)
    await dialog.getByRole('button', { name: '保存扫描设置', exact: true }).click()
    assert.equal((await pending).status(), 200)
    await dialog.getByText('世界书扫描设置已保存。', { exact: true }).waitFor()
    const stored = await read(page, settingsPath)
    assert.equal(stored.status, 200)
    assert.deepEqual(stored.data.draft, draft)
    await dialog.getByRole('button', { name: '关闭', exact: true }).click()
    return stored.data
  }
  async function inspect() {
    const pending = page.waitForResponse(response => response.request().method() === 'GET' && new URL(response.url()).pathname === '/api/v1/ai/conversations/' + conversationId + '/worldbook-scan')
    await panel.getByRole('button', { name: '检查已保存世界书关键词', exact: true }).click()
    const response = await pending
    assert.equal(response.status(), 200)
    await expect(panel.getByRole('listitem')).toHaveCount(book.data.draft.entries.length)
    const url = new URL(response.url())
    assert.equal(url.origin, origin)
    inspectedPath = url.pathname + url.search
    const stored = await read(page, url.pathname + url.search)
    assert.equal(stored.status, 200)
    return stored.data
  }
}
