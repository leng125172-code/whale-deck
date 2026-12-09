import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'

// Requires an authenticated, authorized owner on a selected character's chat page.
export async function verifyInstalledSwipes({ page, read, lab }) {
  const input = [
    { chat_metadata: { whaledeck: { title: '真实候选往返' } } },
    { is_user: false, mes: '候选原文', swipes: ['候选原文', '候选备用', ''], swipe_id: 0,
      extra: { custom: '原字段' }, swipe_info: [{}, { extra: { custom: '备用字段' } }, {}] },
  ].map(value => JSON.stringify(value)).join('\n') + '\n'
  const importing = page.waitForResponse(response => response.request().method() === 'PUT' &&
    new URL(response.url()).pathname.endsWith('/archive.jsonl'))
  await page.getByLabel('选择聊天 JSONL 文件', { exact: true }).setInputFiles({
    name: 'swipes.jsonl', mimeType: 'application/x-ndjson', buffer: Buffer.from(input),
  })
  const response = await importing
  assert.equal(response.status(), 200)
  const conversation = await response.json()
  await page.waitForURL(url => url.pathname.endsWith('/' + conversation.id))
  const path = '/api/v1/ai/conversations/' + conversation.id
  const transcript = page.getByRole('region', { name: '聊天记录', exact: true })
  const controls = transcript.getByRole('group', { name: '候选回复', exact: true })
  await switchTo('下一个候选', '候选 2 / 3')
  await page.reload()
  const selected = await read(page, path)
  assert.equal(selected.status, 200)
  assert.equal(selected.data.messages[0].text, '候选备用')
  assert.deepEqual(selected.data.messages[0].swipes, { count: 3, selected: 1 })
  await transcript.getByRole('button', { name: '编辑', exact: true }).click()
  await transcript.getByLabel('编辑消息正文', { exact: true }).fill('编辑后的候选备用')
  await transcript.getByRole('button', { name: '保存消息', exact: true }).click()
  await transcript.getByText('编辑后的候选备用', { exact: true }).waitFor()
  await switchTo('上一个候选', '候选 1 / 3')
  await transcript.getByText('候选原文', { exact: true }).waitFor()
  await switchTo('下一个候选', '候选 2 / 3')
  await transcript.getByText('编辑后的候选备用', { exact: true }).waitFor()
  await switchTo('下一个候选', '候选 3 / 3')
  await transcript.getByRole('button', { name: '排除出上下文', exact: true }).click()
  await transcript.getByText('已排除出上下文', { exact: true }).waitFor()
  const downloading = page.waitForEvent('download')
  await transcript.getByRole('button', { name: '下载 JSONL', exact: true }).click()
  const download = await downloading
  const file = await download.path()
  assert.ok(file)
  const exported = JSON.parse((await readFile(file, 'utf8')).trim().split('\n')[1])
  assert.equal(exported.mes, '')
  assert.equal(exported.swipe_id, 2)
  assert.deepEqual(exported.swipes, ['候选原文', '编辑后的候选备用', ''])
  assert.equal(exported.extra.isSmallSys, true)
  const saved = await read(page, path)
  assert.equal(saved.data.messages[0].text, '')
  assert.equal(saved.data.messages[0].excluded, true)
  await switchTo('上一个候选', '候选 2 / 3')
  await page.screenshot({ path: lab + '/installed-tavern-swipes-1440-dark.png' })
  return { path, persistedCandidates: 3, editedCandidatePreserved: true, emptyCandidateExcluded: true, exportSelectionPreserved: true }

  async function switchTo(button, status) {
    const changing = page.waitForResponse(reply => reply.request().method() === 'PUT' &&
      new URL(reply.url()).pathname.endsWith('/swipe'))
    await controls.getByRole('button', { name: button, exact: true }).click()
    assert.equal((await changing).status(), 200)
    await controls.getByText(status, { exact: true }).waitFor()
  }
}
