import assert from 'node:assert/strict'

// Only for a synthetic owner in an isolated installed guest. Mutations use the product UI.
// Persistent GETs verify state; captured responses are used only for status and resource URLs.
export async function configureInstalledWorldFilterEntry({
  page,
  expect,
  index,
  characters = [],
  tags = [],
  mapImported = false,
}) {
  const entry = page.getByRole('region', {
    name: '世界书条目 ' + index,
    exact: true,
  })
  const toggle = entry.getByRole('button', {
    name: '角色、标签与生成场景过滤 ' + index,
    exact: true,
  })
  if ((await toggle.getAttribute('aria-expanded')) !== 'true') await toggle.click()
  for (const name of characters) await select(page, expect, entry, '过滤角色 ' + index, name, true)
  for (const name of tags) await select(page, expect, entry, '过滤标签 ' + index, name, true)
  if (mapImported) {
    const label = '我已核对，使用以上本地条件映射导入过滤 ' + index
    const checkbox = entry.getByRole('checkbox', { name: label, exact: true })
    await expect(checkbox).toBeEnabled()
    if (!(await checkbox.isChecked())) await entry.getByText(label, { exact: true }).click()
    await expect(checkbox).toBeChecked()
  }
}

export async function changeInstalledWorldFilterTag({ page, expect, tag, replacement }) {
  const list = page.getByRole('region', { name: '角色列表', exact: true })
  const toggle = list.getByRole('button', { name: '管理标签', exact: true })
  await expect(toggle).toBeEnabled()
  if ((await toggle.getAttribute('aria-expanded')) !== 'true') await toggle.click()
  await select(page, expect, list, '当前标签', tag, true)
  if (replacement !== null) await list.getByLabel('新标签名称', { exact: true }).fill(replacement)
  const pending = page.waitForResponse(
    (response) =>
      response.request().method() === 'POST' &&
      new URL(response.url()).pathname === '/api/v1/tavern/characters/tags/change',
  )
  if (replacement !== null)
    await list.getByRole('button', { name: '重命名标签', exact: true }).click()
  else {
    await list.getByRole('button', { name: '从角色库移除', exact: true }).click()
    const dialog = page.getByRole('dialog', {
      name: '移除角色库标签',
      exact: true,
    })
    await dialog.getByRole('button', { name: '移除标签', exact: true }).click()
  }
  assert.equal((await pending).status(), 200)
  await page.getByText(/^已更新 \d+ 个角色的库标签。$/).waitFor()
  await expect(toggle).toBeEnabled()
}

export async function inspectInstalledWorldFilterMode({
  page,
  read,
  expect,
  mode,
  label,
  conversationId,
  verifyCleared = false,
}) {
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  const context = record.getByRole('region', {
    name: '基础上下文检查',
    exact: true,
  })
  await select(page, expect, context, '上下文生成场景', label)
  if (verifyCleared)
    await expect(
      context.getByRole('region', { name: '世界书关键词检查', exact: true }),
    ).toHaveCount(0)
  const path = '/api/v1/ai/conversations/' + conversationId
  const inspecting = page.waitForResponse(
    (response) =>
      response.request().method() === 'GET' &&
      new URL(response.url()).pathname === path + '/context',
  )
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const response = await inspecting
  assert.equal(response.status(), 200)
  assert.equal(new URL(response.url()).searchParams.get('generationMode'), mode)
  const panel = context.getByRole('region', {
    name: '世界书关键词检查',
    exact: true,
  })
  await expect(panel).toBeVisible()
  const pending = page.waitForResponse(
    (reply) =>
      reply.request().method() === 'GET' &&
      new URL(reply.url()).pathname === path + '/worldbook-scan',
  )
  await panel.getByRole('button', { name: '检查已保存世界书关键词', exact: true }).click()
  const scanned = await pending
  assert.equal(scanned.status(), 200)
  const url = new URL(scanned.url())
  assert.equal(url.searchParams.get('generationMode'), mode)
  const stored = await read(page, url.pathname + url.search)
  assert.equal(stored.status, 200)
  assert.equal(stored.data.generationMode, mode)
  assert.equal(stored.data.activationEvaluated, false)
  assert.equal(stored.data.promptApplied, false)
  return { result: stored.data, path: url.pathname + url.search }
}

async function select(page, expect, root, label, name, search = false) {
  const input = root
    .getByRole('combobox', { name: label, exact: true })
    .and(root.locator(':enabled:not([aria-disabled="true"])'))
  await input.focus()
  await input.press('ArrowDown')
  if (search) await input.fill(name)
  await page.getByRole('option', { name, exact: true }).click()
  // Searchable multiple selects keep the chosen keyword: Escape first clears it,
  // then closes the menu. Confirm closure before a later click can hit a moving popper.
  await input.press('Escape')
  await input.press('Escape')
  await expect(input).toHaveAttribute('aria-expanded', 'false')
}

export async function verifyInstalledWorldFilters({ page, read, lab, expect }) {
  const returnUrl = page.url(),
    origin = new URL(returnUrl).origin
  const rolesPath = '/api/v1/tavern/characters',
    booksPath = '/api/v1/tavern/worldbooks'
  const primaryName = '实装过滤主角',
    otherName = '实装过滤配角',
    title = '实装角色标签过滤书'
  const tagA = 'QA-world-filter-A',
    tagB = 'QA-world-filter-B'
  const privateBody = 'FILTER_PRIVATE_BODY_MUST_NOT_APPEAR_IN_SCAN'
  const primary = await createRole(primaryName, tagA),
    other = await createRole(otherName, tagB)
  const local = (characterIds, isExclude = false) => ({
    version: 1,
    isExclude,
    characterIds,
    tagIds: [],
    mappedUpstream: false,
  })
  const imported = {
    names: ['upstream-avatar-stem'],
    tags: ['upstream-local-tag-id'],
    isExclude: false,
  }
  const document = {
    name: title,
    filter_vendor: { preserved: true },
    entries: Object.fromEntries(
      Array.from({ length: 9 }, (_, uid) => [
        String(uid),
        {
          uid,
          key: [],
          keysecondary: [],
          comment: '过滤条目 ' + uid,
          content: privateBody,
          constant: true,
          disable: uid === 6,
          order: 100 + uid,
          displayIndex: uid,
          ...(uid === 0 || uid === 3 || uid === 6 ? { characterFilter: imported } : {}),
          ...(uid === 1 ? { whaledeckCharacterFilter: local([other.id]) } : {}),
          ...(uid === 2 ? { triggers: ['quiet'] } : {}),
          ...(uid === 5 ? { triggers: 'invalid-imported-trigger' } : {}),
          ...(uid === 7 ? { whaledeckCharacterFilter: local([primary.id], true) } : {}),
        },
      ]),
    ),
  }
  await page.goto(origin + '/ai/worlds')
  const chooser = page.waitForEvent('filechooser')
  await page.getByRole('button', { name: '导入世界书', exact: true }).click()
  await (
    await chooser
  ).setFiles({
    name: 'installed-world-filters.json',
    mimeType: 'application/json',
    buffer: Buffer.from(JSON.stringify(document)),
  })
  const dialog = page.getByRole('dialog', { name: '导入世界书', exact: true })
  await dialog.getByLabel('导入后的名称', { exact: true }).fill(title)
  await dialog.getByText('我已核对，确认导入', { exact: true }).click()
  const importing = page.waitForResponse(
    (response) =>
      response.request().method() === 'PUT' &&
      new URL(response.url()).pathname.startsWith(booksPath + '/') &&
      new URL(response.url()).pathname.endsWith('/import'),
  )
  await dialog.getByRole('button', { name: '确认导入世界书', exact: true }).click()
  const importedResponse = await importing
  assert.equal(importedResponse.status(), 200)
  const bookPath = new URL(importedResponse.url()).pathname.replace(/\/import$/, ''),
    bookId = bookPath.split('/').at(-1)
  await dialog.waitFor({ state: 'hidden' })
  const editor = page.getByRole('region', {
    name: '世界书编辑器',
    exact: true,
  })
  await configureInstalledWorldFilterEntry({
    page,
    expect,
    index: 1,
    characters: [primaryName],
    tags: [tagA],
    mapImported: true,
  })
  await configureInstalledWorldFilterEntry({
    page,
    expect,
    index: 5,
    tags: [tagB],
  })
  let book = await saveBook()
  const filter = (uid) =>
    book.draft.entries.find((entry) => entry.uid === uid).source.whaledeckCharacterFilter
  const aid = filter(0).tagIds[0],
    bid = filter(4).tagIds[0]
  assert.match(aid, /^[a-f0-9-]{36}$/)
  assert.match(bid, /^[a-f0-9-]{36}$/)
  assert.notEqual(aid, bid)
  assert.deepEqual(filter(0).characterIds, [primary.id])
  assert.equal(filter(0).mappedUpstream, true)
  assert.deepEqual(book.draft.entries[0].source.characterFilter, imported)
  assert.equal(book.draft.source.filter_vendor.preserved, true)
  await reopenBook()
  await page
    .getByRole('region', { name: '世界书条目 1', exact: true })
    .getByRole('button', { name: '角色、标签与生成场景过滤 1', exact: true })
    .click()
  await expect(
    page
      .getByRole('region', { name: '世界书条目 1', exact: true })
      .getByText(tagA, { exact: true }),
  ).toBeVisible()
  await page.goto(origin + '/ai/chat?characterId=' + primary.id)
  await page.getByLabel('新聊天标题', { exact: true }).fill('实装过滤检查聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('heading', { name: '实装过滤检查聊天', exact: true }).waitFor()
  const chatId = new URL(page.url()).pathname.split('/').at(-1),
    chatPath = '/api/v1/ai/conversations/' + chatId
  await page.getByRole('button', { name: '聊天世界书', exact: true }).click()
  const connection = page.getByRole('dialog', {
    name: '聊天世界书',
    exact: true,
  })
  await select(page, expect, connection, '连接的世界书', title)
  const binding = page.waitForResponse(
    (response) =>
      response.request().method() === 'PUT' &&
      new URL(response.url()).pathname === booksPath + '/bindings/chat/' + chatId,
  )
  await connection.getByRole('button', { name: '保存世界书绑定', exact: true }).click()
  assert.equal((await binding).status(), 200)
  await connection.getByText('世界书绑定已保存。', { exact: true }).waitFor()
  await connection.getByRole('button', { name: '关闭', exact: true }).click()
  const modes = [
    ['normal', '普通生成'],
    ['continue', '继续'],
    ['impersonate', '代写'],
    ['swipe', '候选回复'],
    ['regenerate', '重新生成'],
    ['quiet', '静默生成'],
  ]
  const normal = [
    'constant',
    'character-filtered',
    'generation-filtered',
    'requires-filter-mapping',
    'tag-filtered',
    'invalid-filter',
    'disabled',
    'character-filtered',
    'constant',
  ]
  const hashes = new Set()
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  for (const [mode, label] of modes) {
    const scan = await inspectInstalledWorldFilterMode({
      page,
      read,
      expect,
      conversationId: chatId,
      mode,
      label,
      verifyCleared: mode !== 'normal',
    })
    const expected = [...normal]
    if (mode === 'quiet') expected[2] = 'constant'
    verify(scan.result, expected)
    hashes.add(scan.result.snapshotHash)
  }
  assert.equal(hashes.size, 6)
  await page.setViewportSize({ width: 390, height: 844 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  await page.screenshot({
    path: lab + '/installed-world-filters-390-dark.png',
    fullPage: true,
  })
  await page.setViewportSize({ width: 1440, height: 900 })
  const beforeRename = await normalScan()
  await page.goto(origin + '/ai/characters')
  await changeInstalledWorldFilterTag({
    page,
    expect,
    tag: tagA,
    replacement: tagB,
  })
  book = await getBook()
  assert.equal(filter(0).tagIds[0], aid)
  assert.equal(filter(4).tagIds[0], bid)
  assert.deepEqual((await read(page, rolesPath + '/' + primary.id)).data.organization.tags, [tagB])
  const merged = await normalScan(),
    mergeExpected = [...normal]
  mergeExpected[4] = 'constant'
  verify(merged.result, mergeExpected)
  assert.notEqual(merged.result.snapshotHash, beforeRename.result.snapshotHash)
  assert.equal(
    (await read(page, beforeRename.path + '&snapshot=' + beforeRename.result.snapshotHash)).status,
    409,
  )
  await page.goto(origin + '/ai/characters')
  await changeInstalledWorldFilterTag({
    page,
    expect,
    tag: tagB,
    replacement: null,
  })
  const deleted = await normalScan(),
    deletedExpected = [...normal]
  deletedExpected[0] = 'tag-filtered'
  verify(deleted.result, deletedExpected)
  await page.goto(origin + '/ai/characters')
  const list = page.getByRole('region', { name: '角色列表', exact: true })
  await list.getByRole('textbox', { name: '角色名称', exact: true }).fill(primaryName)
  await list.getByRole('button', { name: '搜索', exact: true }).click()
  await list.getByRole('button', { name: primaryName, exact: true }).click()
  await assignInstalledWorldFilterTag({ page, tag: tagB })
  await reopenBook()
  await configureInstalledWorldFilterEntry({
    page,
    expect,
    index: 1,
    characters: [otherName],
  })
  await editor.getByRole('button', { name: '添加世界书条目', exact: true }).click()
  await editor.getByLabel('条目标题 10', { exact: true }).fill('明确新建的标签引用')
  await editor.getByLabel('条目内容 10', { exact: true }).fill(privateBody)
  await editor.getByText('常驻条目 10', { exact: true }).click()
  await configureInstalledWorldFilterEntry({
    page,
    expect,
    index: 10,
    tags: [tagB],
  })
  book = await saveBook()
  const recreatedId = filter(9).tagIds[0]
  assert.notEqual(recreatedId, aid)
  assert.notEqual(recreatedId, bid)
  assert.deepEqual(filter(0).tagIds, [aid])
  assert.deepEqual(filter(4).tagIds, [bid])
  assert.deepEqual(filter(0).characterIds, [primary.id, other.id])
  const recreated = await normalScan()
  verify(recreated.result, [...deletedExpected, 'constant'])
  const storedChat = await read(page, chatPath)
  assert.equal(storedChat.status, 200)
  await page.goto(returnUrl)
  await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return {
    bookId,
    characterId: primary.id,
    otherCharacterId: other.id,
    conversationId: chatId,
    conversationVersion: storedChat.data.conversation.version,
    oldTagIds: [aid, bid],
    recreatedTagId: recreatedId,
    generationModes: 6,
    importedMappingExplicit: true,
    rawImportPreserved: true,
    renameMergePreservesIds: true,
    deletionDoesNotRevive: true,
    sameLabelUsesNewId: true,
    unrelatedEditKeepsDeletedIds: true,
    staleSnapshotRejected: true,
    excludesBookBodies: true,
    activationEvaluated: false,
    finalModelPromptVerified: false,
  }

  async function createRole(name, tag) {
    await page.goto(origin + '/ai/characters')
    await page.getByRole('button', { name: '新建角色', exact: true }).click()
    await page.getByLabel('名称', { exact: true }).fill(name)
    const pending = page.waitForResponse(
      (response) =>
        response.request().method() === 'PUT' &&
        /^\/api\/v1\/tavern\/characters\/[a-f0-9-]{36}$/.test(new URL(response.url()).pathname),
    )
    await page.getByRole('button', { name: '保存角色', exact: true }).click()
    const response = await pending
    assert.equal(response.status(), 201)
    const path = new URL(response.url()).pathname
    await page.getByText('角色已保存。', { exact: true }).waitFor()
    await assignInstalledWorldFilterTag({ page, tag })
    const stored = await read(page, path)
    assert.equal(stored.status, 200)
    assert.deepEqual(stored.data.organization.tags, [tag])
    return stored.data
  }
  async function saveBook() {
    const pending = page.waitForResponse(
      (response) =>
        response.request().method() === 'PUT' && new URL(response.url()).pathname === bookPath,
    )
    await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
    assert.equal((await pending).status(), 200)
    await page.getByText('世界书已保存。', { exact: true }).waitFor()
    return getBook()
  }
  async function getBook() {
    const stored = await read(page, bookPath)
    assert.equal(stored.status, 200)
    return stored.data
  }
  async function reopenBook() {
    await page.goto(origin + '/ai/worlds')
    await page.getByRole('button', { name: title, exact: true }).click()
    await editor.getByLabel('世界书名称', { exact: true }).waitFor()
  }
  async function normalScan() {
    await page.goto(origin + '/ai/chat/' + chatId)
    await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
    return inspectInstalledWorldFilterMode({
      page,
      read,
      expect,
      conversationId: chatId,
      mode: 'normal',
      label: '普通生成',
    })
  }
  function verify(result, expected) {
    const entries = result.items
      .filter((entry) => entry.bookId === bookId)
      .sort((a, b) => a.uid - b.uid)
    assert.deepEqual(
      entries.map((entry) => entry.status),
      expected,
    )
    assert.equal(JSON.stringify(result).includes(privateBody), false)
    assert.equal(result.activationEvaluated, false)
    assert.equal(result.promptApplied, false)
  }
}

export async function assignInstalledWorldFilterTag({ page, tag }) {
  const input = page
    .getByRole('textbox', { name: '角色库标签', exact: true })
    .and(page.locator(':enabled:not([aria-disabled="true"])'))
  await input.fill(tag)
  await input.press('Enter')
  const pending = page.waitForResponse(
    (response) =>
      response.request().method() === 'PUT' &&
      new URL(response.url()).pathname.startsWith('/api/v1/tavern/characters/') &&
      new URL(response.url()).pathname.endsWith('/organization'),
  )
  await page.getByRole('button', { name: '保存标签', exact: true }).click()
  assert.equal((await pending).status(), 200)
  await page.getByText('角色库标签已保存。', { exact: true }).waitFor()
}
