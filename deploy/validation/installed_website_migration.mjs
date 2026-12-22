// KVM business fixture only. This accepts the fixed one-page QA site, never user archives.
import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { open, writeFile } from 'node:fs/promises'
import { constants } from 'node:fs'
import { join } from 'node:path'

const rootId = 'whaledeck.files.sites'
const uuid = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/
const digest = bytes => createHash('sha256').update(bytes).digest('hex').toUpperCase()
const max = 65536
const timeout = 150000
const button = (view, name) => view.getByRole('button', { name, exact: true })

async function boundedRead(path) {
  const handle = await open(path, constants.O_RDONLY | constants.O_NOFOLLOW | constants.O_NONBLOCK)
  try {
    const st = await handle.stat()
    assert.ok(st.isFile() && st.size > 0 && st.size <= max)
    const buffer = Buffer.alloc(st.size + 1)
    const { bytesRead } = await handle.read(buffer, 0, buffer.length, 0)
    assert.equal(bytesRead, st.size)
    return buffer.subarray(0, bytesRead)
  } finally { await handle.close() }
}

export function verifyMigrationFiles(manifest, archive, proof, body) {
  assert.ok(manifest.length <= max && archive.length <= max)
  assert.match(proof.siteId, uuid)
  assert.match(proof.operationId, uuid)
  assert.match(proof.name, /^website-[a-f0-9]{32}-[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\.tar\.gz$/)
  assert.ok(proof.name.startsWith('website-' + proof.siteId.replaceAll('-', '') + '-'))
  assert.equal(proof.manifestSha256, digest(manifest))
  assert.equal(proof.archiveSha256, digest(archive))
  const expected = {
    format: 'whaledeck.static-migration.v1',
    routing: {
      format: 'whaledeck.static-routing.v1', displayName: '本机网站验证', hostnames: ['website-qa.test'],
      isDefault: false, allowHttp01: false, listeners: [{ address: '127.0.0.1', port: 19087, tls: false }],
      httpsRedirect: null, transferLimits: { maxConcurrentRequests: 8, downloadKiBPerSecond: 1024 },
    },
    archive: { bytes: archive.length, sha256: digest(archive), draftVersion: 1 },
  }
  assert.equal(manifest.toString('utf8'), JSON.stringify(expected, null, 2) + '\n')
  // Limit decompression before parsing TAR. Never extract to the host filesystem.
  const homepage = execFileSync('python3', ['-IB', '-c', `
import gzip,io,sys,tarfile
with gzip.GzipFile(fileobj=io.BytesIO(sys.stdin.buffer.read())) as z:
 data=z.read(65537)
assert len(data)<=65536
with tarfile.open(fileobj=io.BytesIO(data),mode='r:') as t:
 root,home=t.getmembers()
 assert root.isdir() and root.name in ('.','') and root.mode==0o755
 assert home.isfile() and home.name=='index.html' and home.mode==0o644 and home.size<4096
 sys.stdout.buffer.write(t.extractfile(home).read())
`], { input: archive, maxBuffer: max, timeout: 10000 })
  assert.ok(homepage.equals(body), 'Unexpected homepage in downloaded archive')
}

export async function readMigrationExport(directory, body) {
  const proof = JSON.parse(await boundedRead(join(directory, 'migration-export.json')))
  const manifest = await boundedRead(join(directory, 'migration.json'))
  const archive = await boundedRead(join(directory, 'migration.tar.gz'))
  verifyMigrationFiles(manifest, archive, proof, body)
  return { proof, manifest, archive }
}

async function download(page, control) {
  const [file] = await Promise.all([page.waitForEvent('download', { timeout }), control.click()])
  try {
    assert.equal(await file.failure(), null)
    return { name: file.suggestedFilename(), bytes: await boundedRead(await file.path()) }
  } finally { await file.delete() }
}

async function post(page, path, control) {
  const [response] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === path && r.request().method() === 'POST', { timeout }),
    control.click(),
  ])
  assert.equal(response.status(), 202)
  return response.json()
}

async function completed(page, read, path, id, source, target) {
  const result = await read(page, path + '/' + id)
  assert.equal(result.status, 200)
  const row = result.data
  assert.equal(row.id, id)
  assert.equal(row.state, 'Succeeded')
  assert.equal(row.partialRetained, false)
  assert.match(row.executionJobId, uuid)
  assert.notEqual(row.executionJobId, row.planningJobId)
  assert.equal(row.command.format, 'tar.gz')
  assert.deepEqual(row.command.source, { rootId, path: source })
  assert.deepEqual(row.command.target, { rootId, path: target })
  return row
}

async function waitForPlan({ page, read, expect, dialog, task, path, ready }) {
  const rejected = dialog.getByText(/^(压缩未完成|解压未完成|已取消|未确认计划已过期|结果未知，保留锁与证据)$/)
  await expect(ready.or(rejected).first()).toBeVisible({ timeout })
  if (await rejected.first().isVisible()) {
    const result = await read(page, path + '/' + task.id)
    const code = result.data?.resultCode
    const reason = result.status === 200 && result.data?.id === task.id &&
      typeof code === 'string' && /^FILES_[A-Z0-9_]{1,80}$/.test(code) ? code : 'PLAN_REJECTED'
    throw new Error('Website migration plan failed: ' + reason)
  }
}

export async function exportSite({ page, read, expect, draft, lab, body }) {
  const path = '/api/v1/files/tree-packings'
  const folder = draft.siteId.replaceAll('-', '')
  await button(page, '打包公开目录').click()
  const dialog = page.getByRole('dialog', { name: '压缩目录', exact: true })
  const task = await post(page, path, button(dialog, '生成计划'))
  assert.match(task.id, uuid)
  const confirm = button(dialog, '确认压缩')
  await waitForPlan({ page, read, expect, dialog, task, path, ready: confirm })
  await expect(confirm).toBeEnabled({ timeout })
  await post(page, path + '/' + task.id + '/confirm', confirm)
  await expect(dialog.getByText('原压缩任务已完成', { exact: true })).toBeVisible({ timeout })
  const manifest = await download(page, button(dialog, '下载迁移清单'))
  assert.equal(manifest.name, 'website-migration-v1.json')
  const archive = await download(page, dialog.getByRole('link', { name: '下载归档', exact: true }))
  const row = await completed(page, read, path, task.id, folder + '/public', folder + '/' + archive.name)
  assert.equal(row.archiveBytes, archive.bytes.length)
  const proof = { siteId: draft.siteId, operationId: task.id, name: archive.name,
    manifestSha256: digest(manifest.bytes), archiveSha256: row.archiveSha256 }
  verifyMigrationFiles(manifest.bytes, archive.bytes, proof, body)
  const options = { flag: 'wx', mode: 0o600 }
  await writeFile(join(lab, 'migration.json'), manifest.bytes, options)
  await writeFile(join(lab, 'migration.tar.gz'), archive.bytes, options)
  await writeFile(join(lab, 'migration-export.json'), JSON.stringify(proof, null, 2) + '\n', options)
  return proof
}

export async function importSiteDraft(page, expect, transfer) {
  const [chooser] = await Promise.all([page.waitForEvent('filechooser'), button(page, '导入路由草稿').click()])
  await chooser.setFiles({ name: 'migration.json', mimeType: 'application/json', buffer: transfer.manifest })
  const editor = page.getByRole('region', { name: '编辑网站草稿' })
  await expect(editor).toContainText(transfer.proof.archiveSha256)
  await expect(button(editor, '保存草稿')).toBeDisabled()
  await editor.getByText('127.0.0.1:19087', { exact: true }).click()
}

export async function restoreSite({ page, read, expect, draft, transfer }) {
  const { proof, archive } = transfer
  assert.notEqual(draft.siteId, proof.siteId)
  const folder = draft.siteId.replaceAll('-', '')
  const source = folder + '/' + proof.name
  await page.getByLabel('选择上传文件', { exact: true }).setInputFiles({ name: proof.name, mimeType: 'application/gzip', buffer: archive })
  const [response] = await Promise.all([
    page.waitForResponse(r => new URL(r.url()).pathname === '/api/v1/files/uploads/plan' && r.request().method() === 'POST'),
    button(page, '校验并上传').click(),
  ])
  assert.equal(response.status(), 200)
  const command = response.request().postDataJSON()
  assert.equal(command.expectedVersion, 'ABSENT')
  assert.equal(command.path, source)
  assert.equal(command.rootId, rootId)
  assert.equal(command.sha256.toUpperCase(), proof.archiveSha256)
  await button(page.getByRole('dialog'), '确认并上传').click()
  const panel = page.getByRole('region', { name: '迁移网站文件' })
  await expect(panel).toContainText(proof.name, { timeout })
  await button(panel, '恢复到 public').click()
  const dialog = page.getByRole('dialog', { name: '解压归档至新目录' })
  const path = '/api/v1/files/tree-unpackings'
  const task = await post(page, path, button(dialog, '生成计划'))
  assert.match(task.id, uuid)
  await waitForPlan({ page, read, expect, dialog, task, path,
    ready: dialog.getByText('压缩包与导入的清单一致。', { exact: true }) })
  const confirm = button(dialog, '确认解压')
  await expect(confirm).toBeDisabled()
  await dialog.getByRole('textbox', { name: '源站压缩包的 SHA-256' }).fill(proof.archiveSha256)
  await post(page, path + '/' + task.id + '/confirm', confirm)
  await expect(dialog.getByText('原解压任务已完成', { exact: true })).toBeVisible({ timeout })
  const row = await completed(page, read, path, task.id, source, folder + '/public')
  assert.equal(row.archiveSha256, proof.archiveSha256)
  assert.equal(row.archiveBytes, archive.length)
  return { ...proof, targetSiteId: draft.siteId, restoreId: task.id }
}
