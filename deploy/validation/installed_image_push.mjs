import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'

const target = '127.0.0.1:5000/library/wd-guest-fixture:verified'
const action = 'containers.image-push'
const digest = /^sha256:[0-9a-f]{64}$/
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/

export function verifyPushReceipt(before, after, job, audit) {
  assert.equal(before.target, target)
  assert.match(before.imageId, digest)
  assert.equal(before.remote, null)
  assert.equal(after.target, target)
  assert.equal(after.imageId, before.imageId)
  assert.match(after.remote.digest, digest)
  assert.match(after.remote.layerDigest, digest)
  assert.equal(after.remote.fileSha256, 'cacecba691378f836b063860a48b24eee61e09c48f98648b36d4f68da133a284')
  assert.match(job.id, uuid)
  assert.equal(job.jobType, action)
  assert.equal(job.state, 'Succeeded')
  assert.equal(job.progressPercent, 100)
  assert.ok(job.completedAtUtc && Number.isFinite(Date.parse(job.completedAtUtc)))
  assert.equal(job.errorCode, null)
  const result = JSON.parse(job.resultJson)
  assert.deepEqual(result, { imageId: before.imageId, target, digest: after.remote.digest })
  const records = audit.filter(row => row.jobId === job.id && row.action === action)
  assert.equal(records.length, 2)
  const accepted = records.find(row => row.result === 'Accepted')
  const done = records.find(row => row.result === 'Succeeded')
  assert.equal(accepted?.targetId, 'image:' + before.imageId)
  assert.equal(accepted.targetType, 'containers')
  assert.equal(done?.targetId, job.id)
  assert.equal(done.targetType, 'images')
  assert.ok(accepted.actorSubject && accepted.actorSubject === done.actorSubject)
  return { jobId: job.id, ...result, layerDigest: after.remote.layerDigest,
    fileSha256: after.remote.fileSha256, auditResults: ['Accepted', 'Succeeded'] }
}

export async function verifyInstalledImagePush({ page, read, expect, lab, guest, legacyJobLink = false }) {
  const probe = () => JSON.parse(guest('image-probe'))
  const before = probe()
  assert.equal(before.target, target)
  assert.match(before.imageId, digest)
  assert.equal(before.remote, null)
  const resourceId = 'image:' + before.imageId
  const parameters = { target }
  const origin = new URL(page.url()).origin
  const route = origin + '/api/v1/containers/image-push'
  const get = async path => {
    const response = await read(page, '/api/v1/' + path)
    assert.equal(response.status, 200)
    return response.data
  }
  const details = await get('images/details?resourceId=' + encodeURIComponent(resourceId))
  assert.equal(details.imageId, before.imageId)
  assert.deepEqual(details.tags, [target])
  assert.deepEqual(details.containers, [])
  await page.goto(origin + '/docker/images')
  const row = page.locator('.el-table__body tr').filter({ hasText: before.imageId.slice(0, 19) })
  const dialog = page.getByRole('dialog', { name: '推送镜像', exact: true })
  const post = async (url, name) => {
    const [response] = await Promise.all([
      page.waitForResponse(r => r.url() === url && r.request().method() === 'POST'),
      dialog.getByRole('button', { name, exact: true }).click(),
    ])
    return response
  }
  let submissions = 0
  const capture = request => {
    if (request.method() === 'POST' && request.url() === route) submissions++
  }
  page.on('request', capture)
  try {
    await row.getByRole('button', { name: '推送', exact: true }).click()
    await expect(dialog).toContainText(before.imageId)
    await expect(dialog).toContainText(target)
    const preview = await post(route + '/plan', '检查推送目标')
    assert.equal(preview.status(), 200)
    assert.deepEqual(preview.request().postDataJSON(), { resourceId, parameters })
    const plan = await preview.json()
    assert.ok(plan.planHash && plan.changes.some(line => line.includes(target) && line.includes(before.imageId)))
    await expect(dialog).toContainText('远端同名标签可能被覆盖')
    assert.equal(submissions, 0)
    assert.deepEqual(probe(), before)
    const accepted = await post(route, '确认推送')
    assert.equal(accepted.status(), 202)
    const request = accepted.request()
    const idempotencyKey = request.headers()['idempotency-key']
    assert.ok(idempotencyKey)
    assert.deepEqual(request.postDataJSON(), { resourceId, parameters, confirmed: true, planHash: plan.planHash, idempotencyKey })
    const { id } = await accepted.json()
    assert.match(id, uuid)
    if (legacyJobLink) await expect(page.getByText('已提交推送任务 ' + id, { exact: false })).toBeVisible()
    const link = page.getByRole('link', { name: '查看任务详情', exact: true })
    if (!legacyJobLink) await expect(link).toHaveAttribute('href', new RegExp('jobId=' + id + '$'))
    let job
    await expect.poll(async () => {
      job = await get('jobs/' + id)
      return ['Succeeded', 'Failed', 'Canceled'].includes(job.state)
    }, { timeout: 90000, intervals: [1500] }).toBe(true)
    assert.equal(job.id, id)
    const receipt = verifyPushReceipt(before, probe(), job, await get('audit?action=' + action))
    if (legacyJobLink) await page.goto(origin + '/jobs?jobId=' + id)
    else await link.click()
    const result = page.locator('.image-receipt')
    await expect(result).toContainText('已推送 ' + target)
    await expect(result).toContainText(receipt.digest)
    await expect(result).toContainText(before.imageId)
    assert.equal(submissions, 1)
    await writeFile(lab + '/installed-image-push.json', JSON.stringify({
      ...receipt, submissions, taskShortcut: !legacyJobLink,
    }, null, 2) + '\n', { flag: 'wx', mode: 0o600 })
  } finally { page.off('request', capture) }
}
