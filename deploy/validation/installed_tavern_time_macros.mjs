import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import vm from 'node:vm'
import { prepareInstalledCardImport, importInstalledWorldBookCard } from './installed_tavern_character_worldbook.mjs'
import { saveInstalledIdentityPromptSettings } from './installed_tavern_identity_macros.mjs'

const librarySha256 = '69ad644b0ab4b3c39486a909655430e53a3436ef05b207b127e74da669d97325'
const raw = '{{datetimeformat YYYY-MM-DD HH:mm:ss.SSS Z}}|{{datetimeformat x}}|{{date}}|{{time}}|{{weekday}}|{{isodate}}|{{isotime}}|{{time_UTC+5}}|{{timeDiff::Jan 2::2024-01-01}}|{{timeDiff::12:34::2024-01-01}}|{{idle_duration}}'

// Isolated synthetic owner only. All mutations go through the product UI.
// The reference is integrity-checked, fixed Moment source, never user code.
export async function verifyInstalledTimeMacros({ page, read, expect, lab, referenceLibrary }) {
  assert.equal(createHash('sha256').update(referenceLibrary).digest('hex'), librarySha256)
  const returnUrl = page.url(), origin = new URL(returnUrl).origin, viewport = page.viewportSize()
  const original = await get('/api/v1/tavern/prompts')
  const name = '实装冻结时间角色'
  const card = { spec: 'chara_card_v2', spec_version: '2.0', data: {
    name, description: '本次时间检查', personality: '', scenario: '', first_mes: '', mes_example: '', extensions: {},
    character_book: { name: '实装时间分页书', extensions: {}, entries: Array.from({ length: 34 }, (_, id) => ({
      id, keys: ['{{datetimeformat [clock]}}'], content: 'PRIVATE_TIME_WORLD_BODY',
      enabled: true, insertion_order: 100 + id,
    })) },
  } }
  await page.goto(origin + '/ai/characters')
  await prepareInstalledCardImport({ page, expect })
  const role = await importInstalledWorldBookCard({ page, read, expect, expectedName: name,
    file: { name: 'installed-time-macros.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(card)) } })
  const rolePath = '/api/v1/tavern/characters/' + role.id
  await page.getByRole('button', { name: '提取内嵌世界书', exact: true }).click()
  const extraction = page.getByRole('dialog', { name: '提取内嵌世界书', exact: true })
  await extraction.getByLabel('提取后的世界书名称', { exact: true }).fill('实装时间宏提取书')
  await extraction.getByText('确认新建世界书并设为主书', { exact: true }).click()
  const extracting = response('POST', rolePath + '/embedded-worldbook')
  await extraction.getByRole('button', { name: '确认提取世界书', exact: true }).click()
  await result(extracting)
  await extraction.getByText('世界书已新建并设为角色主书。原角色文字和附加连接已保留。', { exact: true }).waitFor()
  await extraction.getByRole('button', { name: '关闭', exact: true }).click()
  const binding = await get('/api/v1/tavern/worldbooks/bindings/character/' + role.id)
  const bookId = binding.primaryBookId; assert.ok(bookId)
  const storedBook = await get('/api/v1/tavern/worldbooks/' + bookId)
  await page.goto(origin + '/ai/chat?characterId=' + role.id)
  await page.getByLabel('新聊天标题', { exact: true }).fill('冻结时间与分页实装')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('heading', { name: '冻结时间与分页实装', exact: true }).waitFor()
  const chatId = new URL(page.url()).pathname.split('/').at(-1)
  const chatPath = '/api/v1/ai/conversations/' + chatId
  for (const text of ['clock first {{isotime}}', 'clock last {{isotime}}']) {
    const posting = response('POST', chatPath + '/messages')
    await record.getByLabel('发言', { exact: true }).fill(text)
    await record.getByRole('button', { name: '保存发言', exact: true }).click()
    await result(posting)
  }
  const saved = await get(chatPath)
  assert.deepEqual(saved.messages.map(message => message.text), ['clock first {{isotime}}', 'clock last {{isotime}}'])
  await savePrompts(raw, true, true)
  const contextReply = response('GET', chatPath + '/context')
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const actualReply = await contextReply
  assert.equal(actualReply.status(), 200)
  const context = await actualReply.json(), contextUrl = new URL(actualReply.url())
  assert.equal(context.macroProfile, 'identity-history-text-time-choice-v1')
  assert.ok(context.macroTime)
  assert.equal(contextUrl.searchParams.has('now'), false)
  const preferences = await page.evaluate(() => ({
    timeZoneId: Intl.DateTimeFormat().resolvedOptions().timeZone, locale: navigator.language,
  }))
  assert.equal(contextUrl.searchParams.get('timeZoneId'), preferences.timeZoneId)
  assert.equal(contextUrl.searchParams.get('locale'), preferences.locale)
  assert.equal(context.macroTime.timeZoneId, preferences.timeZoneId)
  const expected = reference(context.macroTime, saved.messages[0].createdAtUtc)
  assert.equal(context.items.find(item => item.kind === 'prompt.auxiliary').content, expected)
  assert.deepEqual(context.items.filter(item => item.kind === 'history').map(item => item.content), saved.messages.map(item => item.text))
  const panel = record.getByRole('region', { name: '基础上下文检查', exact: true })
  await expect(panel.getByText(expected, { exact: true })).toBeVisible()
  const time = panel.getByLabel('宏时间快照', { exact: true }).first()
  await expect(time.locator('time')).toHaveAttribute('datetime', context.macroTime.now)
  await expect(time).toContainText(context.macroTime.timeZoneId)
  await expect(time).toContainText(context.macroTime.locale)
  for (const width of [390, 768, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    await page.screenshot({ path: lab + '/installed-time-macros-' + width + '.png', fullPage: true })
  }
  const scanPanel = panel.getByRole('region', { name: '世界书关键词检查', exact: true })
  const firstScanReply = response('GET', chatPath + '/worldbook-scan')
  await scanPanel.getByRole('button', { name: '检查已保存世界书关键词', exact: true }).click()
  const firstResponse = await firstScanReply
  assert.equal(firstResponse.status(), 200)
  const first = await firstResponse.json()
  assert.ok(first.macroTime); assert.notEqual(first.nextOffset, null)
  const decisions = [...first.items]; let current = first, pages = 1, lastScanUrl = new URL(firstResponse.url())
  // A separate operation captures a later time; the existing UI scan must keep
  // its own captured time and snapshot across the following pagination.
  const fresh = await get(contextUrl.pathname + contextUrl.search)
  assert.notEqual(fresh.macroTime.now, first.macroTime.now)
  while (current.nextOffset !== null) {
    assert.ok(pages < 16, 'Bound installed pagination work')
    const waiting = response('GET', chatPath + '/worldbook-scan')
    await scanPanel.getByRole('button', { name: '下一页扫描结果', exact: true }).click()
    const reply = await waiting; assert.equal(reply.status(), 200)
    current = await reply.json(); lastScanUrl = new URL(reply.url())
    assert.equal(current.snapshotHash, first.snapshotHash)
    assert.deepEqual(current.macroTime, first.macroTime)
    assert.equal(lastScanUrl.searchParams.get('snapshot'), first.snapshotHash)
    decisions.push(...current.items); pages++
  }
  const own = decisions.filter(item => item.bookId === bookId)
  assert.equal(own.length, 34); assert.equal(new Set(own.map(item => item.uid)).size, 34)
  assert.ok(own.every(item => item.status === 'matched'))
  assert.ok(decisions.every(item => !('content' in item)))
  await expect(scanPanel.getByLabel('宏时间快照', { exact: true }).locator('time')).toHaveAttribute('datetime', first.macroTime.now)
  const changed = new URL(lastScanUrl); changed.searchParams.set('timeZoneId', first.macroTime.timeZoneId === 'UTC' ? 'America/New_York' : 'UTC')
  assert.equal((await read(page, changed.pathname + changed.search)).status, 409)
  const invalid = new URL(contextUrl); invalid.searchParams.set('timeZoneId', '../etc/passwd')
  assert.equal((await read(page, invalid.pathname + invalid.search)).status, 400)
  const forged = new URL(contextUrl); forged.searchParams.set('now', '1900-01-01T00:00:00Z')
  const ignored = await get(forged.pathname + forged.search)
  assert.ok(Date.parse(ignored.macroTime.now) >= Date.parse(context.macroTime.now))
  assert.deepEqual(await get(chatPath), saved)
  assert.deepEqual(await get('/api/v1/tavern/worldbooks/' + bookId), storedBook)
  assert.equal((await get('/api/v1/tavern/prompts')).draft.auxiliary, raw)
  await savePrompts(original.draft.auxiliary, original.draft.preferCharacterMain, original.draft.preferCharacterPostHistory)
  assert.deepEqual((await get('/api/v1/tavern/prompts')).draft, original.draft)
  if (viewport) await page.setViewportSize(viewport)
  await page.goto(returnUrl)
  await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return { characterId: role.id, bookId, conversationId: chatId, conversationVersion: saved.conversation.version,
    contextPath: contextUrl.pathname + contextUrl.search, scanPath: lastScanUrl.pathname + lastScanUrl.search,
    timeMacros: 11, referenceLibrarySha256: librarySha256, serverTimeUsed: true, browserClockNotSubmitted: true,
    contextReferenceMatched: true, savedHistoryLiteral: true, scanPages: pages, scannedTimeEntries: own.length,
    frozenTimeAndSnapshotAcrossPages: true, changedTimePreferenceRejected: true, invalidTimeZoneRejected: true,
    submittedClockIgnored: true, chatAndWorldBookUnchanged: true, originalPromptSettingsRestored: true,
    actualAccountPermissionReadsVerified: false, finalModelPromptVerified: false }

  async function get(path) { const reply = await read(page, path); assert.equal(reply.status, 200); return reply.data }
  function response(method, path) { return page.waitForResponse(reply => reply.request().method() === method && new URL(reply.url()).pathname === path) }
  async function result(pending) { const reply = await pending; assert.equal(reply.status(), 200); return reply.json() }
  async function savePrompts(auxiliary, preferMain, preferPost) {
    await saveInstalledIdentityPromptSettings({ page, expect, auxiliary, preferMain, preferPost })
  }
  function reference(snapshot, timestamp) {
    const previousZone = process.env.TZ
    try {
      process.env.TZ = snapshot.timeZoneId
      const sandbox = vm.createContext({ captured: snapshot.now, language: snapshot.locale, timestamp, console: { warn() {} } })
      vm.runInContext('const NativeDate=Date, capturedNow=NativeDate.parse(captured);globalThis.Date=class extends NativeDate{constructor(...args){super(...(args.length?args:[capturedNow]));}static now(){return capturedNow;}}', sandbox, { timeout: 1000 })
      vm.runInContext(referenceLibrary.toString(), sandbox, { timeout: 2000 })
      return vm.runInContext(`moment.suppressDeprecationWarnings=true;moment.locale(language);[
        moment().format('YYYY-MM-DD HH:mm:ss.SSS Z'),moment().format('x'),moment().format('LL'),moment().format('LT'),
        moment().format('dddd'),moment().format('YYYY-MM-DD'),moment().format('HH:mm'),moment().utc().utcOffset(5).format('LT'),
        moment.duration(moment('Jan 2').diff(moment('2024-01-01'))).humanize(true),
        moment.duration(moment('12:34').diff(moment('2024-01-01'))).humanize(true),
        moment.duration(moment().diff(moment(timestamp))).humanize()].join('|')`, sandbox, { timeout: 1000 })
    } finally {
      if (previousZone === undefined) delete process.env.TZ
      else process.env.TZ = previousZone
    }
  }
}
