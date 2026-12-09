import assert from 'node:assert/strict'

export async function verifyInstalledContext({ page, read, path, lab }) {
  const before = await read(page, path)
  assert.equal(before.status, 200)
  const excludedIds = before.data.messages.filter(message => message.excluded).map(message => message.id)
  const transcript = page.getByRole('region', { name: '聊天记录', exact: true })
  const draft = transcript.getByLabel('发言', { exact: true })
  const originalDraft = await draft.inputValue()
  const privateDraft = '上下文检查中尚未发送的草稿'
  await draft.fill(privateDraft)
  let result = await inspect(() => transcript.getByRole('button', { name: '检查基础上下文', exact: true }).click())
  assert.equal(result.conversationVersion, before.data.conversation.version)
  assert.equal(result.excludedMessages, excludedIds.length)
  assert.ok(result.textTokens > 0)
  assert.equal(result.items.reduce((sum, item) => sum + item.textTokens, 0), result.textTokens)
  assert.ok(result.items.every(item => !excludedIds.includes(item.messageId)))
  assert.ok(result.items.every(item => !item.content.includes(privateDraft)))
  const hash = result.snapshotHash
  const panel = transcript.getByRole('region', { name: '基础上下文检查', exact: true })
  const budget = panel.getByRole('spinbutton', { name: '本次文本 token 上限', exact: true })
  await budget.fill('1')
  await budget.blur()
  result = await inspect(() => panel.getByRole('button', { name: '重新检查上下文', exact: true }).click())
  assert.equal(result.maximumTextTokens, 1)
  assert.equal(result.fitsTextBudget, false)
  assert.equal(result.snapshotHash, hash)
  await panel.getByText('文本 token 已超过本次检查上限。', { exact: true }).waitFor()
  const encoding = panel.getByRole('combobox', { name: '上下文分词器', exact: true })
  await encoding.focus()
  await encoding.press('ArrowDown')
  await page.getByRole('option', { name: 'o200k_base', exact: true }).click()
  result = await inspect(() => panel.getByRole('button', { name: '重新检查上下文', exact: true }).click())
  assert.equal(result.tokenizer, 'o200k_base')
  assert.notEqual(result.snapshotHash, hash)
  assert.equal(await draft.inputValue(), privateDraft)
  await page.screenshot({ path: lab + '/installed-tavern-context-1440-dark.png' })
  await panel.getByRole('button', { name: '收起上下文', exact: true }).click()
  await draft.fill(originalDraft)
  return { path, conversationVersion: result.conversationVersion, characterVersion: result.characterVersion,
    excludedMessages: result.excludedMessages, textTokens: result.textTokens, tokenizer: result.tokenizer,
    draftPreserved: true, budgetChecked: true, finalModelPromptVerified: false }

  async function inspect(action) {
    const pending = page.waitForResponse(response => response.request().method() === 'GET' &&
      new URL(response.url()).pathname === path + '/context')
    await action()
    const response = await pending
    assert.equal(response.status(), 200)
    assert.match(response.headers()['cache-control'] ?? '', /no-store/)
    return response.json()
  }
}
