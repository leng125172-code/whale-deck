import assert from 'node:assert/strict'

// Runs after verifyInstalledPrompts for the same synthetic owner in an isolated guest.
export async function verifyInstalledRolePrompts({ page, read, lab }) {
  const returnUrl = page.url()
  const origin = new URL(returnUrl).origin
  const before = await read(page, '/api/v1/tavern/prompts')
  assert.equal(before.status, 200)
  assert.equal(before.data.version, 1)
  assert.equal(before.data.draft.main, '实装主提示词')
  await page.getByRole('button', { name: '提示词设置', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '我的提示词设置', exact: true })
  await dialog.getByText('优先使用角色卡主提示词', { exact: true }).click()
  await dialog.getByText('优先使用角色卡历史后指令', { exact: true }).click()
  const saving = page.waitForResponse(response => response.request().method() === 'PUT' &&
    new URL(response.url()).pathname === '/api/v1/tavern/prompts')
  await dialog.getByRole('button', { name: '保存提示词', exact: true }).click()
  assert.equal((await saving).status(), 200)
  await page.getByText('提示词设置已保存。', { exact: true }).waitFor()
  await page.goto(origin + '/ai/characters')
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  const name = '角色提示词覆盖验收'
  await page.getByLabel('名称', { exact: true }).fill(name)
  await page.getByLabel('人物描述', { exact: true }).fill('独立验收角色')
  await page.getByLabel('角色主提示词覆盖', { exact: true }).fill('角色覆盖 {{original}}')
  await page.getByLabel('角色历史后指令覆盖', { exact: true }).fill('覆盖结尾 {{original}}')
  const created = page.waitForResponse(response => response.request().method() === 'PUT' &&
    /^\/api\/v1\/tavern\/characters\/[a-f0-9-]{36}$/.test(new URL(response.url()).pathname))
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  const response = await created
  assert.equal(response.status(), 201)
  const role = await response.json()
  const card = await read(page, '/api/v1/tavern/characters/' + role.id + '/card')
  assert.equal(card.status, 200)
  assert.equal(card.data.data.system_prompt, '角色覆盖 {{original}}')
  assert.equal(card.data.data.post_history_instructions, '覆盖结尾 {{original}}')
  await page.goto(origin + '/ai/chat?characterId=' + role.id)
  await page.getByLabel('新聊天标题', { exact: true }).fill('角色覆盖验收')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('heading', { name: '角色覆盖验收', exact: true }).waitFor()
  const chatUrl = page.url()
  const chatId = new URL(chatUrl).pathname.split('/').at(-1)
  const path = '/api/v1/ai/conversations/' + chatId
  let result = await inspect()
  assert.equal(result.items[0].kind, 'character.main-prompt')
  assert.equal(result.items[0].content, '角色覆盖 实装主提示词')
  assert.equal(result.items.at(-1).kind, 'character.post-history')
  assert.equal(result.items.at(-1).content, '覆盖结尾 实装历史后指令')
  const hash = result.snapshotHash
  await page.goto(origin + '/ai/characters')
  await page.getByLabel('角色名称', { exact: true }).fill(name)
  await page.getByRole('button', { name: '搜索', exact: true }).click()
  await page.getByRole('button', { name, exact: true }).click()
  await page.getByLabel('角色主提示词覆盖', { exact: true }).fill('')
  const clearing = page.waitForResponse(reply => reply.request().method() === 'PUT' &&
    new URL(reply.url()).pathname === '/api/v1/tavern/characters/' + role.id)
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  assert.equal((await clearing).status(), 200)
  await page.goto(chatUrl)
  result = await inspect()
  assert.equal(result.characterVersion, 2)
  assert.equal(result.promptVersion, 2)
  assert.equal(result.items[0].kind, 'prompt.main')
  assert.equal(result.items[0].content, '实装主提示词')
  assert.equal(result.items.at(-1).content, '覆盖结尾 实装历史后指令')
  assert.notEqual(result.snapshotHash, hash)
  const saved = await read(page, '/api/v1/tavern/prompts')
  assert.equal(saved.data.draft.main, before.data.draft.main)
  assert.equal(saved.data.draft.postHistory, before.data.draft.postHistory)
  assert.deepEqual(saved.data.draft.modules, before.data.draft.modules)
  assert.equal(saved.data.draft.preferCharacterMain, true)
  assert.equal(saved.data.draft.preferCharacterPostHistory, true)
  await page.screenshot({ path: lab + '/installed-tavern-role-prompts-1440-dark.png' })
  await page.goto(returnUrl)
  await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return { characterId: role.id, conversationId: chatId, promptVersion: 2, characterVersion: 2,
    rawTemplateExported: true, originalExpanded: true, independentFallback: true, defaultsUnchanged: true,
    finalModelPromptVerified: false }

  async function inspect() {
    const pending = page.waitForResponse(reply => reply.request().method() === 'GET' && new URL(reply.url()).pathname === path + '/context')
    await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
    const reply = await pending
    assert.equal(reply.status(), 200)
    return reply.json()
  }
}
