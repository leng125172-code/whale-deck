import assert from 'node:assert/strict'

// Keeps synthetic targets alive for independent peer/denied/revocation checks.
export async function verifyInstalledWorldBookBindings({ page, read, lab, bookId }) {
  const returnUrl = page.url(), origin = new URL(returnUrl).origin
  const endpoint = '/api/v1/tavern/worldbooks'
  const book = await read(page, endpoint + '/' + bookId)
  assert.equal(book.status, 200)
  const name = book.data.draft.name
  await page.goto(origin + '/ai/worlds')
  await connect('全局世界书')
  await page.goto(origin + '/ai/characters')
  await page.getByRole('button', { name: '新建角色', exact: true }).click()
  await page.getByLabel('名称', { exact: true }).fill('实装世界书连接角色')
  const roleSaved = page.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/tavern\/characters\/[a-f0-9-]{36}$/.test(new URL(response.url()).pathname))
  await page.getByRole('button', { name: '保存角色', exact: true }).click()
  const roleResponse = await roleSaved; assert.equal(roleResponse.status(), 201)
  const role = await roleResponse.json()
  await connect('角色世界书')
  await page.getByRole('link', { name: '聊天档案', exact: true }).click()
  await page.getByLabel('新聊天标题', { exact: true }).fill('实装世界书四范围聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('heading', { name: '实装世界书四范围聊天', exact: true }).waitFor()
  const chatId = new URL(page.url()).pathname.split('/').at(-1)
  await connect('聊天世界书')
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const personas = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  await personas.getByRole('button', { name: '添加 Persona', exact: true }).click()
  await personas.getByLabel('Persona 名称 1', { exact: true }).fill('实装世界书连接者')
  const personaSaved = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === '/api/v1/tavern/personas')
  await personas.getByRole('button', { name: '保存 Persona', exact: true }).click()
  assert.equal((await personaSaved).status(), 200)
  await personas.waitFor({ state: 'hidden' })
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  await connect('Persona 世界书', personas)
  const settings = await read(page, '/api/v1/tavern/personas')
  assert.equal(settings.status, 200)
  const personaId = settings.data.draft.personas[0].id
  await personas.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  await page.reload()
  await record.waitFor()
  const targetIds = { global: '00000000-0000-0000-0000-000000000000', character: role.id, persona: personaId, chat: chatId }
  const versions = {}
  for (const [scope, target] of Object.entries(targetIds)) {
    const value = await read(page, endpoint + '/bindings/' + scope + '/' + target)
    assert.equal(value.status, 200); assert.deepEqual(value.data.bookIds, [bookId])
    if (scope === 'character') assert.equal(value.data.primaryBookId, bookId)
    versions[scope] = value.data.version
  }
  await page.getByRole('button', { name: '聊天世界书', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '聊天世界书', exact: true })
  await dialog.getByRole('list', { name: '世界书连接顺序', exact: true }).getByText(name, { exact: true }).waitFor()
  await page.screenshot({ path: lab + '/installed-worldbook-bindings-1440-dark.png' })
  await page.setViewportSize({ width: 390, height: 844 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  await page.screenshot({ path: lab + '/installed-worldbook-bindings-390-dark.png' })
  await page.setViewportSize({ width: 1440, height: 900 })
  await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  const inspected = page.waitForResponse(response => response.request().method() === 'GET' && new URL(response.url()).pathname.endsWith('/context'))
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const contextResponse = await inspected
  assert.equal(contextResponse.status(), 200)
  const context = await contextResponse.json()
  assert.equal(context.personaId, personaId)
  assert.equal(context.worldBooksApplied, false)
  assert.equal(context.worldBooks.length, 1)
  assert.equal(context.worldBooks[0].id, bookId)
  assert.equal(context.worldBooks[0].version, book.data.version)
  assert.equal(context.worldBooks[0].characterPrimary, true)
  assert.deepEqual(context.worldBooks[0].scopes, ['global', 'character', 'persona', 'chat'])
  assert.equal(context.worldBookScopes.length, 4)
  for (const scope of context.worldBookScopes) {
    assert.equal(scope.targetId, targetIds[scope.scope])
    assert.equal(scope.version, versions[scope.scope])
    assert.deepEqual(scope.bookIds, [bookId])
  }
  const sources = record.getByRole('region', { name: '世界书来源快照', exact: true })
  await sources.getByText(/尚未扫描关键词或注入提示词/).waitFor()
  assert.equal(await sources.getByRole('listitem').count(), 1)
  await sources.getByRole('listitem').filter({ hasText: name }).waitFor()
  await page.setViewportSize({ width: 390, height: 844 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  await page.screenshot({ path: lab + '/installed-worldbook-context-390-dark.png' })
  await page.setViewportSize({ width: 1440, height: 900 })
  await page.goto(returnUrl)
  await record.waitFor()
  return { bookId, targetIds, versions, fourScopesPersisted: true, reloadPreserved: true,
    consistentContextSources: true, sourceSnapshotHash: context.snapshotHash, scannerVerified: false, finalModelPromptVerified: false }

  async function connect(title, root = page) {
    await root.getByRole('button', { name: title, exact: true }).click()
    const dialog = page.getByRole('dialog', { name: title, exact: true })
    const select = dialog.getByRole('combobox', { name: '连接的世界书', exact: true })
      .and(dialog.locator(':enabled:not([aria-disabled="true"])'))
    await select.focus(); await select.press('ArrowDown')
    await page.getByRole('option', { name, exact: true }).click()
    await select.press('Escape')
    if (title === '角色世界书') {
      const primary = dialog.getByRole('combobox', { name: '主世界书', exact: true })
        .and(dialog.locator(':enabled:not([aria-disabled="true"])'))
      await primary.focus(); await primary.press('ArrowDown')
      await page.getByRole('listbox', { name: '主世界书', exact: true }).getByRole('option', { name, exact: true }).click()
    }
    const saved = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname.startsWith(endpoint + '/bindings/'))
    await dialog.getByRole('button', { name: '保存世界书绑定', exact: true }).click()
    assert.equal((await saved).status(), 200)
    await dialog.getByText('世界书绑定已保存。', { exact: true }).waitFor()
    await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  }
}
