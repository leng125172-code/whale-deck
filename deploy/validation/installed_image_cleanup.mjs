import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'

const action = 'containers.prune'
const options = { resourceId: null, parameters: { images: 'true', volumes: 'false' } }

export function checkCleanupPlan(plan, before) {
  assert.equal(before.present, true)
  const ids = [before.candidate, before.marked, before.referenced]
  for (const id of ids) assert.match(id, /^sha256:[0-9a-f]{64}$/)
  assert.equal(new Set(ids).size, 3)
  assert.match(before.baseline, /^[0-9a-f]{64}$/)
  assert.ok(plan.planHash && Date.parse(plan.expiresAtUtc) > Date.now())
  assert.equal(typeof plan.changes[0], 'string')
  assert.deepEqual(plan.changes.slice(1), [before.candidate])
}

export function checkCleanupReceipt(job, before, after, audit) {
  assert.equal(job.jobType, action)
  assert.equal(job.state, 'Succeeded')
  assert.equal(job.errorCode, null)
  assert.deepEqual(JSON.parse(job.resultJson), { removed: [before.candidate] })
  assert.deepEqual(after, { ...before, present: false })
  const events = audit.filter(row => row.jobId === job.id && row.action === action)
  assert.equal(events.length, 2)
  const accepted = events.find(row => row.result === 'Accepted')
  const done = events.find(row => row.result === 'Succeeded')
  assert.equal(accepted?.targetType, 'containers')
  assert.equal(accepted.targetId, 'new')
  assert.equal(done?.targetType, 'images')
  assert.equal(done.targetId, 'dangling')
  assert.ok(done.actorSubject && done.actorSubject === accepted.actorSubject)
}

export async function verifyInstalledImageCleanup({ page, read, expect, guest, lab }) {
  const probe = () => JSON.parse(guest('cleanup-probe'))
  const before = probe()
  const origin = new URL(page.url()).origin
  const route = origin + '/api/v1/containers/prune'
  const get = async path => {
    const result = await read(page, '/api/v1/' + path)
    assert.equal(result.status, 200)
    return result.data
  }
  await page.goto(origin + '/docker/images')
  const posts = []
  const capture = req => {
    if (req.url() === route && req.method() === 'POST') posts.push(req)
  }
  const dialog = page.getByRole('dialog', { name: '清理悬空镜像', exact: true })
  const click = (scope, name) => scope.getByRole('button', { name, exact: true }).click()
  const preview = async () => {
    const [response] = await Promise.all([
      page.waitForResponse(r => r.url() === route + '/plan' && r.request().method() === 'POST'),
      click(page, '清理悬空镜像'),
    ])
    assert.equal(response.status(), 200)
    assert.deepEqual(response.request().postDataJSON(), options)
    const plan = await response.json()
    await expect(dialog).toBeVisible()
    return plan
  }
  page.on('request', capture)
  try {
    const plan = await preview()
    checkCleanupPlan(plan, before)
    await expect(dialog.locator('li code')).toHaveText([before.candidate])
    assert.deepEqual(probe(), before)
    assert.equal(posts.length, 0)
    const [response] = await Promise.all([
      page.waitForResponse(r => r.url() === route && r.request().method() === 'POST'),
      click(dialog, '确认清理'),
    ])
    assert.equal(response.status(), 202)
    const key = response.request().headers()['idempotency-key']
    assert.ok(key)
    assert.deepEqual(response.request().postDataJSON(),
      { ...options, confirmed: true, planHash: plan.planHash, idempotencyKey: key })
    const { id } = await response.json()
    assert.match(id, /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/)
    let job
    await expect.poll(async () => {
      job = await get('jobs/' + id)
      return ['Succeeded', 'Failed', 'Canceled'].includes(job.state)
    }, { timeout: 120000, intervals: [1500] }).toBe(true)
    assert.equal(job.id, id)
    const after = probe()
    checkCleanupReceipt(job, before, after, await get('audit?action=' + action))
    const empty = await preview()
    assert.equal(empty.changes.length, 1)
    await expect(dialog.getByText('没有可清理的悬空镜像。')).toBeVisible()
    await expect(dialog.getByRole('button', { name: '确认清理' })).toHaveCount(0)
    assert.equal(posts.length, 1)
    await writeFile(lab + '/installed-image-cleanup.json', JSON.stringify({
      jobId: id, before, after, warnings: plan.warnings, submissions: posts.length,
      auditResults: ['Accepted', 'Succeeded'],
    }, null, 2) + '\n', { mode: 0o600, flag: 'wx' })
  } finally { page.off('request', capture) }
}
