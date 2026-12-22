import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'

const digest = 'f5229bdddb25a9a6397631481f31097ec55b31f40c35d05aab05dac4928cd77b'
const resourceId = 'build:installedqa:' + digest
const action = 'containers.image-build'
const route = '/api/v1/containers/image-build'
const target = 'installedqa:proof'
const parameters = { target }
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/

export function verifyBuildReceipt(job, details, audit) {
  assert.match(job.id, uuid)
  assert.equal(job.jobType, action)
  assert.equal(job.state, 'Succeeded')
  assert.equal(job.progressPercent, 100)
  assert.ok(job.completedAtUtc && Number.isFinite(Date.parse(job.completedAtUtc)))
  assert.equal(job.errorCode, null)
  const result = JSON.parse(job.resultJson)
  assert.match(result.imageId, /^sha256:[0-9a-f]{64}$/)
  assert.deepEqual(result, { imageId: details.imageId, target, contextSha256: digest })
  assert.ok(details.tags.includes(target))
  assert.equal(details.operatingSystem, 'linux')
  assert.equal(details.architecture, 'amd64')
  assert.deepEqual(details.containers, [])
  const records = audit.filter(row => row.jobId === job.id && row.action === action)
  assert.equal(records.length, 2)
  const accepted = records.find(row => row.result === 'Accepted')
  const terminal = records.find(row => row.result === 'Succeeded')
  assert.equal(accepted?.targetId, resourceId)
  assert.equal(accepted.targetType, 'containers')
  assert.equal(terminal?.targetId, job.id)
  assert.equal(terminal.targetType, 'images')
  assert.ok(accepted.actorSubject && accepted.actorSubject === terminal.actorSubject)
  return { ...result, jobId: job.id, auditResults: ['Accepted', 'Succeeded'] }
}

export async function verifyInstalledImageBuild({ page, read, expect, login, lab }) {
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
  assert.deepEqual(sources.map(item => [item.id, item.name, item.version]), [[resourceId, 'installedqa', digest]])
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
    let job
    await expect.poll(async () => {
      job = await get('jobs/' + id)
      return ['Succeeded', 'Failed', 'Canceled'].includes(job.state)
    }, { timeout: 180000, intervals: [2000] }).toBe(true)
    assert.equal(job.id, id)
    assert.equal(job.state, 'Succeeded', job.errorCode ?? job.phase)
    const image = JSON.parse(job.resultJson).imageId
    assert.match(image, /^sha256:[0-9a-f]{64}$/)
    const details = await get('images/details?resourceId=' + encodeURIComponent('image:' + image))
    const receipt = verifyBuildReceipt(job, details, await get('audit?action=' + action))
    const duplicate = await preflight()
    assert.equal(duplicate.status(), 409)
    await expect(dialog).toContainText('本地已有这个标签')
    assert.equal(posts.length, 1)
    await writeFile(lab + '/installed-image-build.json', JSON.stringify({
      ...receipt, anonymous: 401, peer: 403, existingTag: 409, submissions: posts.length,
    }, null, 2) + '\n', { flag: 'wx', mode: 0o600 })
    return receipt
  } finally { page.off('request', capture) }
}
