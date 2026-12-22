import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'

const target = 'wd-guest-fixture:verified'
const action = 'containers.pull'
const digest = /^sha256:[0-9a-f]{64}$/
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/

export function verifyPullReceipt(before, after, job, audit) {
  assert.equal(before.target, target)
  assert.equal(before.imageId, null)
  assert.match(before.sourceId, digest)
  assert.match(before.remote.digest, digest)
  assert.match(before.remote.layerDigest, digest)
  assert.equal(before.remote.fileSha256, 'cacecba691378f836b063860a48b24eee61e09c48f98648b36d4f68da133a284')
  const imageId = before.sourceId
  assert.deepEqual(after, { ...before, imageId })
  assert.equal(job.jobType, action)
  assert.match(job.id, uuid)
  assert.equal(job.state, 'Succeeded')
  assert.equal(job.progressPercent, 100)
  assert.ok(job.completedAtUtc && Number.isFinite(Date.parse(job.completedAtUtc)))
  assert.equal(job.errorCode, null)
  assert.deepEqual(JSON.parse(job.resultJson), { target, imageId })
  const records = audit.filter(row => row.jobId === job.id && row.action === action)
  assert.equal(records.length, 2)
  const accepted = records.find(row => row.result === 'Accepted')
  const done = records.find(row => row.result === 'Succeeded')
  assert.equal(accepted?.targetType, 'containers')
  assert.equal(accepted.targetId, 'new')
  assert.equal(done?.targetType, 'images')
  assert.equal(done.targetId, job.id)
  assert.ok(accepted.actorSubject && accepted.actorSubject === done.actorSubject)
  return { jobId: job.id, target, imageId, ...after.remote, auditResults: ['Accepted', 'Succeeded'] }
}

export async function verifyInstalledImagePull({ page, read, expect, lab, guest }) {
  const probe = () => JSON.parse(guest('pull-probe'))
  const before = probe()
  assert.equal(before.imageId, null)
  assert.equal(before.target, target)
  const origin = new URL(page.url()).origin
  const route = origin + '/api/v1/containers/pull'
  const get = async path => {
    const response = await read(page, '/api/v1/' + path)
    assert.equal(response.status, 200)
    return response.data
  }
  let submissions = 0
  const capture = request => {
    if (request.method() === 'POST' && request.url() === route) submissions++
  }
  page.on('request', capture)
  try {
    await page.goto(origin + '/docker/images')
    await page.getByRole('button', { name: '拉取镜像', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '拉取 OCI 镜像' })
    await dialog.getByRole('textbox').fill(target)
    assert.equal(submissions, 0)
    const [accepted] = await Promise.all([
      page.waitForResponse(r => r.url() === route && r.request().method() === 'POST'),
      dialog.getByRole('textbox').press('Enter'),
    ])
    assert.equal(accepted.status(), 202)
    const request = accepted.request()
    const idempotencyKey = request.headers()['idempotency-key']
    assert.ok(idempotencyKey)
    assert.deepEqual(request.postDataJSON(), {
      resourceId: null, parameters: { image: target }, confirmed: false, planHash: null, idempotencyKey,
    })
    const { id } = await accepted.json()
    assert.match(id, uuid)
    const link = page.getByRole('link', { name: '查看任务详情', exact: true })
    await expect(link).toHaveAttribute('href', '/jobs?jobId=' + id)
    await link.click()
    let job
    await expect.poll(async () => {
      job = await get('jobs/' + id)
      return ['Succeeded', 'Failed', 'Canceled'].includes(job.state)
    }, { timeout: 90000, intervals: [1500] }).toBe(true)
    assert.equal(job.id, id)
    const result = verifyPullReceipt(before, probe(), job, await get('audit?action=' + action))
    const receipt = page.locator('.image-receipt')
    await expect(receipt).toContainText('已拉取 ' + target)
    await expect(receipt).toContainText(result.imageId)
    assert.equal(submissions, 1)
    await writeFile(lab + '/installed-image-pull.json', JSON.stringify({ ...result, submissions }, null, 2) + '\n',
      { flag: 'wx', mode: 0o600 })
  } finally { page.off('request', capture) }
}
