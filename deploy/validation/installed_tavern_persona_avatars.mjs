import assert from 'node:assert/strict'

// Follows the Persona core proof, which leaves its synthetic owner's list empty.
export async function verifyInstalledPersonaAvatars({ page, read, lab }) {
  const returnUrl = page.url()
  const origin = new URL(returnUrl).origin
  const endpoint = '/api/v1/tavern/personas'
  const before = await read(page, endpoint)
  assert.equal(before.status, 200)
  assert.deepEqual(before.data.draft.personas, [])
  const originalId = new URL(returnUrl).pathname.split('/').at(-1)
  const original = await read(page, '/api/v1/ai/conversations/' + originalId)
  assert.equal(original.status, 200)
  await page.goto(origin + '/ai/chat?characterId=' + original.data.conversation.characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('Persona 头像验收')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('heading', { name: 'Persona 头像验收', exact: true }).waitFor()
  const path = '/api/v1/ai/conversations/' + new URL(page.url()).pathname.split('/').at(-1)
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('实装头像旅人')
  await panel.getByLabel('Persona 描述 1', { exact: true }).fill('独立保存的描述')
  await save()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const choosing = page.waitForEvent('filechooser')
  await panel.getByRole('button', { name: '替换 Persona 头像 1', exact: true }).click()
  const reply = page.waitForResponse(response => response.request().method() === 'PUT' &&
    /^\/api\/v1\/tavern\/personas\/[a-f0-9-]{36}\/avatar\.png$/.test(new URL(response.url()).pathname))
  const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMQsUn5DwAC0AG0vqck9wAAAABJRU5ErkJggg==', 'base64')
  await (await choosing).setFiles({ name: 'persona.png', mimeType: 'image/png', buffer: png })
  const upload = await reply
  assert.equal(upload.status(), 200)
  const result = await upload.json()
  const persona = result.draft.personas[0]
  assert.equal(result.version, before.data.version + 2)
  assert.equal(persona.description, '独立保存的描述')
  assert.deepEqual(result.avatarIds, [persona.id])
  const image = panel.getByRole('img', { name: 'Persona 头像 1', exact: true })
  await image.waitFor()
  await page.waitForFunction(() => [...document.images].some(image => image.alt === 'Persona 头像 1' && image.complete && image.naturalWidth === 1))
  assert((await image.getAttribute('src')).includes('still=true'))
  await panel.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  const appended = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === path + '/messages')
  await record.getByLabel('发言', { exact: true }).fill('头像对应的私有发言')
  await record.getByRole('button', { name: '保存发言', exact: true }).click()
  assert.equal((await appended).status(), 200)
  const messageImage = record.getByRole('img', { name: '发言头像 实装头像旅人', exact: true })
  await messageImage.waitFor()
  await page.waitForFunction(() => [...document.images].some(image => image.alt === '发言头像 实装头像旅人' && image.complete && image.naturalWidth === 1))
  await page.reload()
  await messageImage.waitFor()
  await page.waitForFunction(() => [...document.images].some(image => image.alt === '发言头像 实装头像旅人' && image.complete && image.naturalWidth === 1))
  const saved = await read(page, endpoint)
  assert.equal(saved.data.version, result.version)
  assert.deepEqual(saved.data.avatarIds, [persona.id])
  await page.screenshot({ path: lab + '/installed-tavern-persona-avatar-1440-dark.png' })
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const removed = page.waitForResponse(response => response.request().method() === 'DELETE' &&
    new URL(response.url()).pathname === endpoint + '/' + persona.id + '/avatar.png')
  await panel.getByRole('button', { name: '移除 Persona 头像 1', exact: true }).click()
  assert.equal((await removed).status(), 200)
  await image.waitFor({ state: 'detached' })
  assert.equal(await panel.getByLabel('Persona 描述 1', { exact: true }).inputValue(), '独立保存的描述')
  await panel.getByRole('button', { name: '移除此 Persona 1', exact: true }).click()
  await save()
  await page.reload()
  const message = record.getByRole('listitem').filter({ hasText: '头像对应的私有发言' })
  await message.waitFor()
  assert.equal(await message.locator('strong').first().innerText(), '实装头像旅人')
  assert.equal(await messageImage.count(), 0)
  const empty = await read(page, endpoint)
  assert.deepEqual(empty.data.draft.personas, [])
  assert.deepEqual(empty.data.avatarIds, [])
  await page.goto(returnUrl)
  await record.waitFor()
  return { personaId: persona.id, persistedAfterReload: true, savedMessageAvatar: true,
    stillImageRequested: true, removalKeepsDescription: true, personaDeletionKeepsNames: true,
    avatarIdsEmptyAfterDeletion: true, finalModelPromptVerified: false }

  async function save() {
    const pending = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === endpoint)
    await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
    assert.equal((await pending).status(), 200)
    await panel.waitFor({ state: 'hidden' })
  }
}
