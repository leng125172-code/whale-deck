import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'

export async function verifyInstalledPersonaConversion({ page, read, lab }) {
  const endpoint = '/api/v1/tavern/personas'
  const returnUrl = page.url()
  const origin = new URL(returnUrl).origin
  const initial = await read(page, endpoint)
  assert.equal(initial.status, 200)
  assert.deepEqual(initial.data.draft.personas, [])
  await page.goto(origin + '/ai/characters')
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('实装 Persona 转换角色')
  await page.getByLabel('人物描述', { exact: true }).fill('{{char}} meets {{user}}; {{personaChar}} stays.')
  await page.getByLabel('场景设定', { exact: true }).fill('此场景不应复制到 Persona')
  const createdResponse = page.waitForResponse(response => response.request().method() === 'PUT' && /\/api\/v1\/tavern\/characters\/[a-f0-9-]{36}$/.test(new URL(response.url()).pathname))
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  const created = await createdResponse
  assert.equal(created.status(), 201)
  const character = await created.json()
  const rolePath = '/api/v1/tavern/characters/' + character.id
  await page.getByRole('button', { name: '实装 Persona 转换角色', exact: true }).waitFor()
  const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMQsUn5DwAC0AG0vqck9wAAAABJRU5ErkJggg==', 'base64')
  const pictureResponse = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === rolePath + '/avatar.png')
  await page.getByLabel('选择角色头像', { exact: true }).setInputFiles({ name: 'persona-source.png', mimeType: 'image/png', buffer: png })
  assert.equal((await pictureResponse).status(), 200)
  await page.getByText('角色头像已保存。', { exact: true }).waitFor()
  const before = (await read(page, rolePath)).data
  await page.getByLabel('人物描述', { exact: true }).fill('安装态编辑器中的未保存草稿')
  const show = () => page.getByRole('button', { name: '转换为 Persona', exact: true }).click()
  const panel = page.getByRole('dialog', { name: '角色转换为 Persona', exact: true })
  await show()
  assert.equal(await panel.locator('pre').textContent(), before.draft.description)
  assert.deepEqual(await panel.locator('code').allTextContents(), ['{{char}}', '{{user}}'])
  await panel.getByRole('button', { name: '取消转换', exact: true }).click()
  assert.equal((await read(page, endpoint)).data.version, initial.data.version)
  await show()
  await panel.getByText('我已核对转换内容', { exact: true }).click()
  const confirm = panel.getByRole('button', { name: '确认转换为 Persona', exact: true })
  assert.equal(await confirm.isEnabled(), false)
  await selectMacro('交换角色与用户宏')
  await submit()
  let settings = (await read(page, endpoint)).data
  const persona = settings.draft.personas[0]
  assert.equal(persona.name, before.draft.name)
  assert.equal(persona.description, '{{user}} meets {{char}}; {{personaChar}} stays.')
  assert.equal(persona.title, '')
  assert.equal(settings.draft.activeId, initial.data.draft.activeId)
  assert.deepEqual(settings.avatarIds, [persona.id])
  assert.equal(await page.getByLabel('人物描述', { exact: true }).inputValue(), '安装态编辑器中的未保存草稿')
  assert.deepEqual((await read(page, rolePath)).data, before)
  // Raw bytes are fetched within the same authenticated browser, never from a peer's image URL.
  const imageDigest = await page.evaluate(async ({ rolePath, personaPath }) => {
    const digest = async path => {
      const response = await fetch(path, { credentials: 'same-origin' })
      if (!response.ok) throw new Error('Private conversion image unavailable')
      return Array.from(new Uint8Array(await response.arrayBuffer()))
    }
    return { source: await digest(rolePath + '/avatar.png'), persona: await digest(personaPath) }
  }, { rolePath, personaPath: endpoint + '/' + persona.id + '/avatar.png' })
  assert.deepEqual(imageDigest.source, imageDigest.persona)
  await show()
  await panel.getByRole('combobox', { name: '转换 Persona 的目标', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: '替换已有 实装 Persona 转换角色（1）', exact: true }).click()
  await panel.getByText('我已核对转换内容，替换所选 Persona', { exact: true }).click()
  await selectMacro('保留原宏')
  await submit()
  settings = (await read(page, endpoint)).data
  assert.equal(settings.draft.personas.length, 1)
  assert.equal(settings.draft.personas[0].id, persona.id)
  assert.equal(settings.draft.personas[0].description, before.draft.description)
  await page.screenshot({ path: lab + '/installed-tavern-persona-conversion-1440-dark.png' })
  // Discard the editor draft and remove only this proof's synthetic source role.
  await page.getByRole('button', { name: '删除角色', exact: true }).click()
  await page.getByRole('dialog', { name: '删除角色', exact: true }).getByRole('button', { name: '删除', exact: true }).click()
  await page.goto(returnUrl)
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const personas = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  assert.equal(await personas.getByLabel('Persona 名称 1', { exact: true }).inputValue(), before.draft.name)
  await personas.getByRole('button', { name: '移除此 Persona 1', exact: true }).click()
  const saved = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === endpoint)
  await personas.getByRole('button', { name: '保存 Persona', exact: true }).click()
  assert.equal((await saved).status(), 200)
  await personas.waitFor({ state: 'hidden' })
  return { sourceCharacterId: character.id, personaId: persona.id, cancelledWithoutWrite: true,
    savedSourceOnly: true, sourceUnchanged: true, explicitMacroSwapAndKeep: true, explicitReplacement: true,
    copiedImageSha256: createHash('sha256').update(Buffer.from(imageDigest.persona)).digest('hex'),
    persistedAfterNavigation: true, finalModelPromptVerified: false }

  async function selectMacro(name) { const radio = panel.getByRole('radio', { name, exact: true }); await radio.focus(); await radio.press('Space') }
  async function submit() {
    const response = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === endpoint + '/characters/' + character.id + '/conversion')
    await confirm.click(); assert.equal((await response).status(), 200); await panel.waitFor({ state: 'hidden' })
  }
}
