import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash, randomUUID } from 'node:crypto'

const endpoint = '/api/v1/tavern/worldbooks'
const numbers = [['触发概率（%）', 'probability', 37.125], ['包含组权重', 'groupWeight', 0.125],
  ['递归延迟层级', 'delayUntilRecursion', 2], ['持续消息数', 'sticky', 3], ['冷却消息数', 'cooldown', 4], ['延迟消息数', 'delay', 5]]
const flags = [['按概率触发', 'useProbability'], ['忽略世界书预算限制', 'ignoreBudget'],
  ['阻止内容触发递归', 'preventRecursion'], ['不参与递归扫描', 'excludeRecursion'], ['组内优先项', 'groupOverride']]

// The same code runs in production fixture QA and with real Authentik in a frozen installed guest.
// Every write, including the competing version, uses product UI; readbacks are same-origin GETs.
export async function verifyInstalledWorldEntryOptions({ page, read, expect, lab }) {
  const returnUrl = page.url(), origin = new URL(returnUrl).origin, viewport = page.viewportSize()
  const name = '实装条目激活配置 ' + randomUUID()
  await page.goto(origin + '/ai/worldbooks')
  await page.getByRole('button', { name: '新建世界书', exact: true }).click()
  const editor = page.getByRole('region', { name: '世界书编辑器', exact: true })
  await editor.getByLabel('世界书名称', { exact: true }).fill(name)
  await editor.getByLabel('世界书说明', { exact: true }).fill('实装条目配置的合成数据')
  await editor.getByRole('button', { name: '添加世界书条目', exact: true }).click()
  await editor.getByLabel('条目标题 1', { exact: true }).fill('配置条目')
  await editor.getByLabel('条目内容 1', { exact: true }).fill('实装正文 {{char}}')
  const first = await save(page, editor)
  const bookPath = endpoint + '/' + first.id
  const exported = JSON.parse((await download(page, editor)).toString())
  Object.assign(exported.entries['0'], { position: 7, useProbability: false, probability: 'ignored-opaque-value',
    delayUntilRecursion: true, sticky: false, cooldown: 0, delay: null, group: 'legacy', groupWeight: 1e-7,
    useGroupScoring: null, outletName: 'CaseSlot', vendor: { preserved: '<img src=x onerror=alert(1)>' } })
  const selecting = page.waitForEvent('filechooser')
  await editor.getByRole('button', { name: '用文件替换世界书', exact: true }).click()
  await (await selecting).setFiles({ name: 'installed-entry-options.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(exported)) })
  const importing = page.getByRole('dialog', { name: '导入世界书', exact: true })
  await expect(importing).toBeVisible()
  await importing.getByText('我已核对，确认导入并替换当前世界书', { exact: true }).click()
  const replaced = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === bookPath + '/import')
  await importing.getByRole('button', { name: '确认导入世界书', exact: true }).click()
  assert.equal((await replaced).status(), 200); await expect(importing).toBeHidden()
  const imported = await read(page, bookPath); assert.equal(imported.status, 200)
  const legacy = imported.data.draft.entries[0].source
  assert.equal(imported.data.draft.entries[0].position, 7)
  assert.equal(legacy.sticky, false); assert.equal(legacy.delayUntilRecursion, true)
  assert.equal(legacy.groupWeight, 1e-7); assert.equal(legacy.useGroupScoring, null)
  await expand(editor)
  await expect(editor.getByRole('spinbutton', { name: '递归延迟层级 1', exact: true })).toHaveValue('1')
  await expect(editor.getByRole('spinbutton', { name: '持续消息数 1', exact: true })).toHaveValue('0')
  await editor.getByLabel('条目内容 1', { exact: true }).fill('其他编辑保持旧配置 {{char}}')
  const unrelated = await save(page, editor)
  assert.deepEqual(unrelated.draft.entries[0].source, legacy)
  for (const [label] of flags) {
    const checkbox = editor.getByRole('checkbox', { name: label + ' 1', exact: true })
    if (!await checkbox.isChecked()) await editor.getByText(label + ' 1', { exact: true }).click()
    await expect(checkbox).toBeChecked()
  }
  for (const [label, , value] of numbers) await fill(editor, label, value)
  await editor.getByRole('textbox', { name: '包含组 1', exact: true }).fill('alpha, beta')
  const scoring = editor.getByRole('combobox', { name: '包含组评分 1', exact: true })
  await scoring.focus(); await scoring.press('ArrowDown')
  await page.getByRole('option', { name: '开启', exact: true }).click()
  if (await scoring.getAttribute('aria-expanded') === 'true') await scoring.press('Escape')
  await expect(scoring).toHaveAttribute('aria-expanded', 'false')
  const expected = { ...legacy, ...Object.fromEntries(flags.map(([, key]) => [key, true])),
    ...Object.fromEntries(numbers.map(([, key, value]) => [key, value])), group: 'alpha, beta', useGroupScoring: true }
  const saved = await save(page, editor)
  assert.deepEqual(saved.draft.entries[0].source, expected)
  const bytes = await download(page, editor), finalExport = JSON.parse(bytes.toString()).entries['0']
  for (const [key, value] of Object.entries(expected)) assert.deepEqual(finalExport[key], value)
  assert.equal(finalExport.position, 7); assert.equal(finalExport.outletName, 'CaseSlot')
  await page.reload(); await page.getByRole('button', { name, exact: true }).click(); await expand(editor)
  for (const [label, , value] of numbers) await expect(editor.getByRole('spinbutton', { name: label + ' 1', exact: true })).toHaveValue(String(value))
  await expect(editor.getByRole('textbox', { name: '命名插槽名称 1', exact: true })).toHaveValue('CaseSlot')
  await expect(editor.locator('img')).toHaveCount(0)
  assert.equal(await editor.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true }).evaluate(input => input.validity.valid), true)
  await fill(editor, '触发概率（%）', 12.75)
  const other = await page.context().newPage()
  try {
    await other.goto(origin + '/ai/worldbooks'); await other.getByRole('button', { name, exact: true }).click()
    const second = other.getByRole('region', { name: '世界书编辑器', exact: true })
    await second.getByLabel('世界书说明', { exact: true }).fill('通过第二个真实标签页保存的新版本')
    const concurrent = await save(other, second)
    assert.equal(concurrent.version, saved.version + 1)
  } finally { await other.close() }
  const conflict = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === bookPath)
  await editor.getByRole('button', { name: '保存世界书', exact: true }).click()
  assert.equal((await conflict).status(), 409)
  await expect(page.getByText('世界书已变化。草稿和文件保留，请核对已保存结果后重试。', { exact: true })).toBeVisible()
  await expect(editor.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true })).toHaveValue('12.75')
  const reread = editor.getByRole('button', { name: '重新读取（放弃草稿）', exact: true })
  const discard = page.getByRole('dialog', { name: '放弃世界书草稿', exact: true })
  await reread.click(); await discard.getByRole('button', { name: '保留草稿', exact: true }).click()
  await expect(editor.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true })).toHaveValue('12.75')
  await reread.click(); await discard.getByRole('button', { name: '放弃修改', exact: true }).click()
  await expect(editor.getByRole('spinbutton', { name: '触发概率（%） 1', exact: true })).toHaveValue('37.125')
  await expect(editor.getByLabel('世界书说明', { exact: true })).toHaveValue('通过第二个真实标签页保存的新版本')
  assert.deepEqual((await read(page, bookPath)).data.draft.entries[0].source, expected)
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 900 })
    try {
      await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    } catch (error) {
      const diagnostic = await page.evaluate(() => ({ viewport: innerWidth, document: document.documentElement.scrollWidth,
        nodes: [...document.querySelectorAll('*')].map(element => ({ tag: element.tagName, classes: element.getAttribute('class'),
          text: element.textContent?.slice(0, 100), left: element.getBoundingClientRect().left,
          right: element.getBoundingClientRect().right, width: element.getBoundingClientRect().width }))
          .filter(element => element.right > innerWidth + 0.5 || element.width > innerWidth + 0.5).slice(0, 200) }))
      await writeFile(lab + '/overflow-' + width + '.json', JSON.stringify(diagnostic, null, 2) + '\n', { mode: 0o600 })
      throw error
    }
    await page.screenshot({ path: lab + '/installed-world-entry-options-' + width + '.png' })
  }
  const removing = page.waitForResponse(response => response.request().method() === 'DELETE' && new URL(response.url()).pathname === bookPath)
  await editor.getByRole('button', { name: '删除世界书', exact: true }).click()
  await page.getByRole('dialog', { name: '删除世界书', exact: true }).getByRole('button', { name: '删除', exact: true }).click()
  assert.equal((await removing).status(), 204); await expect(editor).toBeHidden()
  assert.equal((await read(page, bookPath)).status, 404)
  if (viewport) await page.setViewportSize(viewport)
  await page.goto(returnUrl)
  if (new URL(returnUrl).pathname.startsWith('/ai/chat')) await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return { bookId: first.id, legacyMetadataPreserved: true, fractionalOptionsPersisted: true, namedOutletSaved: true,
    reloadedValuesVerified: true, competingTabVersionConflictVerified: true, conflictDraftRetained: true,
    explicitKeepAndDiscardVerified: true, exportSha256: createHash('sha256').update(bytes).digest('hex'),
    temporaryBookDeleted: true, runtimeTimedStateVerified: false, finalModelPromptVerified: false, completePermissionsVerified: false }

  async function expand(target) {
    const input = target.getByRole('spinbutton', { name: '包含组权重 1', exact: true })
    if (!await input.isVisible()) await target.getByRole('button', { name: '条目激活与预算 1', exact: true }).click()
    await expect(input).toBeEnabled()
  }
  async function fill(target, label, value) {
    const input = target.getByRole('spinbutton', { name: label + ' 1', exact: true })
    await expect(input).toBeEnabled(); await input.fill(String(value)); await input.press('Tab')
  }
  async function save(targetPage, target) {
    const waiting = targetPage.waitForResponse(response => response.request().method() === 'PUT' && /^\/api\/v1\/tavern\/worldbooks\/[a-f0-9-]{36}$/.test(new URL(response.url()).pathname))
    await target.getByRole('button', { name: '保存世界书', exact: true }).click()
    const response = await waiting; assert.equal(response.status(), 200)
    await targetPage.getByText('世界书已保存。', { exact: true }).waitFor()
    return response.json()
  }
  async function download(targetPage, target) {
    const waiting = targetPage.waitForEvent('download')
    await target.getByRole('button', { name: '下载世界书 JSON', exact: true }).click()
    return readFile(await (await waiting).path())
  }
}
