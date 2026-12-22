import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'

const action = 'containers.image-build'
const route = '/api/v1/containers/image-build'
const target = 'cancelqa:proof'
const parameters = { target }
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/

export function verifyCancellation(job, audit, before, after) {
  assert.match(job.id, uuid)
  assert.equal(job.jobType, action)
  assert.equal(job.state, 'Canceled')
  assert.ok(job.completedAtUtc && Number.isFinite(Date.parse(job.completedAtUtc)))
  assert.equal(job.resultJson, null)
  assert.equal(job.errorCode, null)
  assert.match(before.contextSha256, /^[0-9a-f]{64}$/)
  assert.ok(Number.isInteger(before.agent) && before.agent > 1)
  assert.deepEqual(before, { contextSha256: before.contextSha256, agent: before.agent,
    running: true, buildx: true, folders: 1, tagged: false })
  assert.deepEqual(after, { ...before, running: false, buildx: false, folders: 0 })
  const resourceId = 'build:cancelqa:' + before.contextSha256
  const records = audit.filter(row => row.jobId === job.id && row.action === action)
  assert.equal(records.length, 2)
  const accepted = records.find(row => row.result === 'Accepted')
  const terminal = records.find(row => row.result === 'Canceled')
  assert.equal(accepted?.targetId, resourceId)
  assert.equal(accepted.targetType, 'containers')
  assert.equal(terminal?.targetId, job.id)
  assert.equal(terminal.targetType, 'images')
  assert.ok(accepted.actorSubject && accepted.actorSubject === terminal.actorSubject)
  return { jobId: job.id, before, after, auditResults: ['Accepted', 'Canceled'] }
}

export async function verifyInstalledImageCancellation({ page, read, expect, login, lab, guest }) {
  const probe = () => JSON.parse(guest('image-probe'))
  const initial = probe()
  const digest = initial.contextSha256
  assert.match(digest, /^[a-f0-9]{64}$/)
  const resourceId = 'build:cancelqa:' + digest
  const builds = '/api/v1/images/builds'
  assert.equal((await read(page, builds, 'omit')).status, 401)
  const peer = await login('peer', true, 1440, 'dark')
  try {
    assert.equal((await read(peer, builds)).status, 403)
  } finally { await peer.context().close() }
  const get = async path => {
    const result = await read(page, '/api/v1/' + path)
    assert.equal(result.status, 200)
    return result.data
  }
  const sources = await get('images/builds')
  assert.deepEqual(sources.map(item => [item.id, item.name, item.version]), [[resourceId, 'cancelqa', digest]])
  const origin = new URL(page.url()).origin
  await page.goto(origin + '/docker/images')
  const posts = []
  const capture = request => {
    if (request.method() === 'POST' && request.url() === origin + route) posts.push(request)
  }
  page.on('request', capture)
  try {
    const button = (scope, name) => scope.getByRole('button', { name, exact: true })
    const dialog = page.getByRole('dialog', { name: '构建镜像', exact: true })
    async function preflight() {
      await button(page, '构建镜像').click()
      await expect(dialog).toContainText(digest)
      await dialog.getByPlaceholder('例如 team/site:1.0').fill(target)
      const [response] = await Promise.all([
        page.waitForResponse(r => r.url() === origin + route + '/plan' && r.request().method() === 'POST'),
        button(dialog, '检查构建包').click(),
      ])
      assert.deepEqual(response.request().postDataJSON(), { resourceId, parameters })
      return response
    }
    const preview = await preflight()
    assert.equal(preview.status(), 200)
    const plan = await preview.json()
    assert.ok(plan.planHash && plan.changes.some(line => line.includes(target) && line.includes(digest)))
    await expect(dialog).toContainText(target)
    await expect(dialog).toContainText(digest)
    assert.equal(posts.length, 0)
    const [response] = await Promise.all([
      page.waitForResponse(r => r.url() === origin + route && r.request().method() === 'POST'),
      button(dialog, '确认构建').click(),
    ])
    assert.equal(response.status(), 202)
    const body = response.request().postDataJSON()
    assert.ok(body.idempotencyKey && body.idempotencyKey === response.request().headers()['idempotency-key'])
    assert.deepEqual(body, { resourceId, parameters, confirmed: true, planHash: plan.planHash, idempotencyKey: body.idempotencyKey })
    const { id } = await response.json()
    assert.match(id, uuid)
    const cancelUrl = origin + '/api/v1/jobs/' + id + '/cancel'
    const cancellations = []
    const watch = request => {
      if (request.method() === 'POST' && request.url() === cancelUrl) cancellations.push(request)
    }
    page.on('request', watch)
    try {
      await expect.poll(async () => {
        const job = await get('jobs/' + id)
        return [job.state, job.phase]
      }, { timeout: 90000, intervals: [1000] }).toEqual(['Running', 'BuildStep:RUN:2/2'])
      await page.goto(origin + '/jobs?jobId=' + id)
      const drawer = page.locator('.el-drawer')
      await expect(drawer.getByText('当前阶段第 2/2 步 · RUN', { exact: true })).toBeVisible({ timeout: 15000 })
      const cancel = button(drawer, '取消任务')
      await cancel.click()
      await button(page, '继续执行').click()
      await expect(cancel).toBeEnabled()
      assert.equal(cancellations.length, 0)
      const before = probe()
      assert.deepEqual(before, { ...initial, running: true, buildx: true, folders: 1 })
      assert.equal(before.tagged, false)
      await cancel.click()
      const [accepted] = await Promise.all([
        page.waitForResponse(r => r.url() === cancelUrl && r.request().method() === 'POST'),
        button(page, '请求取消').click(),
      ])
      assert.equal(accepted.status(), 202)
      assert.equal((await accepted.body()).length, 0)
      const canceled = drawer.getByText(/构建已取消/)
      await expect(canceled).toBeVisible({ timeout: 60000 })
      await expect(cancel).toHaveCount(0)
      await page.reload()
      await expect(canceled).toBeVisible({ timeout: 15000 })
      await expect(cancel).toHaveCount(0)
      const job = await get('jobs/' + id)
      assert.equal(job.id, id)
      const receipt = verifyCancellation(job, await get('audit?action=' + action), before, probe())
      assert.deepEqual(receipt.after, initial)
      assert.equal(cancellations.length, 1)
      assert.equal(posts.length, 1)
      await writeFile(lab + '/installed-image-cancel.json', JSON.stringify({
        ...receipt, anonymous: 401, peer: 403, submissions: posts.length, cancellations: cancellations.length,
      }, null, 2) + '\n', { flag: 'wx', mode: 0o600 })
    } finally { page.off('request', watch) }
  } finally { page.off('request', capture) }
}
