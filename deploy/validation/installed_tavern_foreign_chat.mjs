import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'

// Called only by the isolated guest acceptance harness after a real Authentik login.
// The caller owns the guest, browser, release identity, and private evidence directory.
export async function verifyInstalledForeignChat({ page, read, lab }) {
  const records = [
    ['ooba', 'Oobabooga JSON', { data_visible: [['迁移问候', '迁移回复']], custom: '保留字段' }],
    ['agnai', 'Agnai JSON', { messages: [{ userId: 'synthetic', msg: '迁移问候' }, { msg: '迁移回复' }], custom: '保留字段' }],
    ['risu', 'RisuAI JSON', { type: 'risuChat', data: { message: [{ role: 'user', data: '迁移问候', time: 1760000000123 }, { role: 'char', data: '迁移回复' }] }, custom: '保留字段' }],
    ['kobold', 'KoboldAI Lite JSON', { savedsettings: { chatname: '我', chatopponent: '角色' }, prompt: '{{[INPUT]}}迁移问候', actions: ['{{[OUTPUT]}}迁移回复'], custom: '保留字段' }],
    ['cai', 'Character.AI · CAI Tools JSON', { histories: { histories: [
      { msgs: [{ src: { is_human: true }, text: '未选择历史' }] },
      { msgs: [{ src: { is_human: true }, text: '迁移问候' }, { src: { is_human: false }, text: '迁移回复' }] },
    ] }, custom: '保留字段' }],
  ]
  const accepted = []
  for (const [format, label, payload] of records) {
    const selector = page.getByRole('combobox', { name: '聊天导入格式', exact: true })
    await selector.focus()
    await selector.press('ArrowDown')
    await page.getByRole('option', { name: label, exact: true }).click()
    if (format === 'cai') {
      const history = page.getByRole('spinbutton', { name: '要导入的历史序号', exact: true })
      await history.fill('2')
      await history.blur()
    }
    const importing = page.waitForResponse(response => response.request().method() === 'PUT' &&
      new URL(response.url()).pathname.endsWith('/archive.jsonl'))
    await page.getByLabel('选择聊天 JSON 文件', { exact: true }).setInputFiles({
      name: `${format}.json`, mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(payload)),
    })
    const response = await importing
    assert.equal(response.status(), 200, `Installed ${format} import status`)
    const conversation = await response.json()
    await page.waitForURL(url => url.pathname.endsWith('/' + conversation.id))
    await page.reload()
    const path = '/api/v1/ai/conversations/' + conversation.id
    const saved = await read(page, path)
    assert.equal(saved.status, 200)
    assert.deepEqual(saved.data.messages.map(message => [message.speaker, message.text]),
      [['user', '迁移问候'], ['character', '迁移回复']])
    const transcript = page.getByRole('region', { name: '聊天记录', exact: true })
    const downloading = page.waitForEvent('download')
    await transcript.getByRole('button', { name: '下载 JSONL', exact: true }).click()
    const download = await downloading
    const file = await download.path()
    assert.ok(file)
    const lines = (await readFile(file, 'utf8')).trim().split('\n').map(line => JSON.parse(line))
    const source = lines[0].chat_metadata.whaledeck_source
    assert.equal(source.format, format)
    assert.equal(source.metadata.custom, '保留字段')
    assert.equal(lines.length, 3)
    if (format === 'cai') {
      assert.equal(source.selection.history_index, 1)
      assert.equal(source.selection.history_count, 2)
    }
    accepted.push({ format, path, persistedMessages: saved.data.messages.length, exportedRecords: lines.length })
  }
  await page.screenshot({ path: lab + '/installed-tavern-foreign-chat-1440-dark.png' })
  return accepted
}
