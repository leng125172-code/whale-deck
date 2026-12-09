import assert from 'node:assert/strict'

// The caller supplies a fresh synthetic owner in an isolated installed guest.
export async function verifyInstalledPrompts({ page, read, path, lab }) {
  const endpoint = '/api/v1/tavern/prompts'
  const before = await read(page, endpoint)
  assert.equal(before.status, 200)
  assert.equal(before.data.version, 0)
  assert.deepEqual(before.data.draft, { main: '', auxiliary: '', postHistory: '', modules: [] })
  await page.getByRole('button', { name: '提示词设置', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '我的提示词设置', exact: true })
  for (const [label, value] of [['主提示词', '实装主提示词'], ['辅助提示词', '实装辅助提示词'], ['历史后指令', '实装历史后指令']])
    await dialog.getByLabel(label, { exact: true }).fill(value)
  for (const [index, name, content] of [[1, '普通模块', '实装普通正文'], [2, '继续模块', '实装继续正文'], [3, '停用模块', '停用正文不应进入组合']]) {
    await dialog.getByRole('button', { name: '添加提示词模块', exact: true }).click()
    await dialog.getByLabel('模块名称 ' + index, { exact: true }).fill(name)
    await dialog.getByLabel('模块正文 ' + index, { exact: true }).fill(content)
    await dialog.getByRole('spinbutton', { name: '模块插入深度 ' + index, exact: true }).fill('1')
    await dialog.getByRole('spinbutton', { name: '模块插入深度 ' + index, exact: true }).blur()
  }
  const roles = dialog.getByRole('combobox', { name: '模块消息角色 2', exact: true })
  await roles.focus()
  await roles.press('ArrowDown')
  await page.getByRole('option', { name: '助手', exact: true }).click()
  const triggers = dialog.getByRole('group', { name: '模块触发场景 2', exact: true })
  await triggers.getByText('普通生成', { exact: true }).click()
  await triggers.getByText('继续', { exact: true }).click()
  await dialog.getByRole('switch', { name: '启用模块 3', exact: true }).press('Space')
  await dialog.getByRole('button', { name: '上移模块 2', exact: true }).click()
  const pending = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === endpoint)
  await dialog.getByRole('button', { name: '保存提示词', exact: true }).click()
  assert.equal((await pending).status(), 200)
  await page.getByText('提示词设置已保存。', { exact: true }).waitFor()
  await page.reload()
  await page.getByRole('button', { name: '提示词设置', exact: true }).click()
  await dialog.getByLabel('主提示词', { exact: true }).waitFor()
  assert.equal(await dialog.getByLabel('主提示词', { exact: true }).inputValue(), '实装主提示词')
  assert.equal(await dialog.getByLabel('模块名称 1', { exact: true }).inputValue(), '继续模块')
  await dialog.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  const saved = await read(page, endpoint)
  assert.equal(saved.status, 200)
  assert.equal(saved.data.version, 1)
  assert.deepEqual(saved.data.draft.modules.map(module => module.name), ['继续模块', '普通模块', '停用模块'])
  assert.equal(saved.data.draft.modules[2].enabled, false)
  const chat = await read(page, path)
  assert.equal(chat.status, 200)
  for (const [mode, contents] of [['normal', ['实装普通正文']], ['continue', ['实装继续正文']], ['quiet', []]]) {
    const result = await read(page, path + '/context?' + new URLSearchParams({ expectedVersion: String(chat.data.conversation.version), generationMode: mode }))
    assert.equal(result.status, 200)
    assert.equal(result.data.promptVersion, 1)
    assert.equal(result.data.generationMode, mode)
    const items = result.data.items
    assert.equal(items[0].content, '实装主提示词')
    assert.equal(items.at(-1).content, '实装历史后指令')
    assert.ok(items.some(item => item.content === '实装辅助提示词'))
    assert.deepEqual(items.filter(item => item.kind === 'prompt.module').map(item => item.content), contents)
    assert.equal(items.reduce((sum, item) => sum + item.textTokens, 0), result.data.textTokens)
    assert.ok(items.every(item => !item.content.includes('停用正文不应进入组合')))
  }
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const inspection = record.getByRole('region', { name: '基础上下文检查', exact: true })
  await inspection.getByText('实装主提示词', { exact: true }).waitFor()
  await inspection.getByText('实装普通正文', { exact: true }).waitFor()
  await page.screenshot({ path: lab + '/installed-tavern-prompts-1440-dark.png' })
  return { version: 1, modules: 3, ordered: true, disabledExcluded: true, persistedAfterReload: true,
    scenarioFilters: ['normal', 'continue', 'quiet'], finalModelPromptVerified: false }
}
