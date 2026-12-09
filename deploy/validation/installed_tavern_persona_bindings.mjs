import assert from 'node:assert/strict'

// Runs after the core and avatar proofs with the same isolated synthetic owner.
export async function verifyInstalledPersonaBindings({ page, read, lab }) {
  const returnUrl = page.url()
  const origin = new URL(returnUrl).origin
  const endpoint = '/api/v1/tavern/personas'
  const initial = await read(page, endpoint)
  assert.equal(initial.status, 200)
  assert.deepEqual(initial.data.draft.personas, [])
  const source = await read(page, '/api/v1/ai/conversations/' + new URL(returnUrl).pathname.split('/').at(-1))
  assert.equal(source.status, 200)
  await page.goto(origin + '/ai/chat?characterId=' + source.data.conversation.characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('Persona 绑定验收')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('heading', { name: 'Persona 绑定验收', exact: true }).waitFor()
  const path = '/api/v1/ai/conversations/' + new URL(page.url()).pathname.split('/').at(-1)
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  await show()
  for (const [index, name] of [[1, '实装绑定者'], [2, '实装默认者']]) {
    await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
    await panel.getByLabel('Persona 名称 ' + index, { exact: true }).fill(name)
  }
  await select('默认 Persona', '实装默认者')
  await save()
  await append('绑定前保留身份')
  await page.reload()
  await page.getByRole('button', { name: '我的 Persona：实装默认者', exact: true }).waitFor()
  let settings = (await read(page, endpoint)).data
  const firstId = settings.draft.personas[0].id
  const secondId = settings.draft.personas[1].id
  assert.equal(settings.draft.activeId, secondId)
  await show(); await select('当前 Persona', '实装绑定者')
  await panel.getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true }).click()
  await save(); await show()
  await panel.getByRole('button', { name: '绑定当前聊天到已保存 Persona', exact: true }).click()
  await panel.getByRole('button', { name: '解除当前聊天绑定', exact: true }).waitFor()
  await select('当前 Persona', '实装默认者')
  await panel.getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true }).click()
  await select('默认 Persona', '实装绑定者')
  await save()
  await append('临时身份的发言')
  await page.reload()
  await page.getByRole('button', { name: '我的 Persona：实装绑定者', exact: true }).waitFor()
  let chat = (await read(page, path)).data
  assert.equal(chat.conversation.personaId, firstId)
  assert.deepEqual(chat.messages.filter(item => item.speaker === 'user').map(item => item.identity.name), ['实装绑定者', '实装默认者'])
  await show()
  await panel.getByRole('button', { name: '解除当前聊天绑定', exact: true }).click()
  await panel.getByRole('button', { name: '绑定当前聊天到已保存 Persona', exact: true }).waitFor()
  await panel.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  await page.reload()
  await page.getByRole('button', { name: '我的 Persona：实装默认者', exact: true }).waitFor()
  await show(); await select('当前 Persona', '实装绑定者')
  await panel.getByText('允许一个角色连接多个 Persona', { exact: true }).click()
  await panel.getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true }).click()
  await save(); await page.reload()
  const choosing = panel.getByRole('region', { name: '选择聊天 Persona', exact: true })
  await choosing.waitFor()
  assert.equal(await record.getByRole('button', { name: '保存发言', exact: true }).isEnabled(), false)
  await panel.getByText('自动把选择绑定到聊天', { exact: true }).click()
  await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
  await choosing.waitFor()
  // The save includes a second chat-entry request. A visible choice region can
  // still contain disabled inputs; keyboard events do not wait for enablement.
  const radio = choosing.getByRole('radio', { name: '实装绑定者', exact: true })
    .and(choosing.locator(':enabled:not([aria-disabled="true"])'))
  await radio.focus(); await radio.press('Space')
  await choosing.getByRole('button', { name: '使用所选 Persona', exact: true }).click()
  await panel.waitFor({ state: 'hidden' })
  await page.reload()
  await page.getByRole('button', { name: '我的 Persona：实装绑定者', exact: true }).waitFor()
  assert.equal(await choosing.count(), 0)
  chat = (await read(page, path)).data
  assert.equal(chat.conversation.personaId, firstId)
  settings = (await read(page, endpoint)).data
  assert.equal(settings.draft.autoLock, true)
  assert.deepEqual(settings.draft.characterConnections.map(item => item.personaId).sort(), [firstId, secondId].sort())
  await page.screenshot({ path: lab + '/installed-tavern-persona-bindings-1440-dark.png' })
  // Leave the owner in a predictable state for the independent permission proofs.
  await show()
  await panel.getByText('自动把选择绑定到聊天', { exact: true }).click()
  await panel.getByRole('button', { name: '移除此 Persona 2', exact: true }).click()
  await panel.getByRole('button', { name: '移除此 Persona 1', exact: true }).click()
  await save()
  await page.goto(returnUrl)
  await record.waitFor()
  return { conversationId: chat.conversation.id, defaultSelectedOnReload: true, chatBeforeCharacter: true,
    characterBeforeDefault: true, temporaryIdentityPreserved: true, multipleChoices: true,
    autoLockBypassesRepeatedChoice: true, finalModelPromptVerified: false }

  async function show() { await page.getByRole('button', { name: /^我的 Persona/ }).click() }
  async function select(name, label) {
    // Keyboard focus is not an actionability wait. Parent refreshes can disable
    // these native inputs after a binding write; wait for an enabled target.
    const input = panel.getByRole('combobox', { name, exact: true })
      .and(panel.locator(':enabled:not([aria-disabled="true"])'))
    await input.focus(); await input.press('ArrowDown')
    await page.getByRole('option', { name: label, exact: true }).click()
  }
  async function save() {
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === endpoint)
    await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
    assert.equal((await pending).status(), 200)
    await panel.waitFor({ state: 'hidden' })
  }
  async function append(text) {
    await record.getByLabel('发言', { exact: true }).fill(text)
    const pending = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === path + '/messages')
    await record.getByRole('button', { name: '保存发言', exact: true }).click()
    assert.equal((await pending).status(), 200)
    await record.getByText(text, { exact: true }).waitFor()
  }
}
