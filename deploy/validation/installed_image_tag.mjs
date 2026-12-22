import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'
import { verifyInstalledImageBuild } from './installed_image_build.mjs'

const source = 'installedqa:proof'
const target = 'installedqa:local'
const action = 'containers.image-tag'
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/

export function checkTagImage(build, details, tagged = false) {
  assert.match(build.imageId, /^sha256:[a-f0-9]{64}$/)
  assert.match(build.jobId, uuid)
  assert.equal(build.target, source)
  assert.equal(details.imageId, build.imageId)
  assert.equal(details.operatingSystem, 'linux')
  assert.equal(details.architecture, 'amd64')
  assert.deepEqual(details.containers, [])
  assert.deepEqual([...details.tags].sort(), tagged ? [target, source] : [source])
}

export function verifyTagReceipt(build, job, details, audit) {
  checkTagImage(build, details, true)
  assert.match(job.id, uuid)
  assert.notEqual(job.id, build.jobId)
  assert.equal(job.jobType, action)
  assert.equal(job.state, 'Succeeded')
  assert.equal(job.progressPercent, 100)
  assert.ok(job.completedAtUtc && Number.isFinite(Date.parse(job.completedAtUtc)))
  assert.equal(job.errorCode, null)
  const result = JSON.parse(job.resultJson)
  assert.deepEqual(result, { imageId: build.imageId, target })
  const rows = audit.filter(row => row.jobId === job.id && row.action === action)
  assert.equal(rows.length, 2)
  const accepted = rows.find(row => row.result === 'Accepted')
  const done = rows.find(row => row.result === 'Succeeded')
  assert.equal(accepted?.targetId, 'image:' + build.imageId)
  assert.equal(accepted.targetType, 'containers')
  assert.equal(done?.targetId, job.id)
  assert.equal(done.targetType, 'images')
  assert.ok(accepted.actorSubject && accepted.actorSubject === done.actorSubject)
  return { buildJobId: build.jobId, jobId: job.id, imageId: build.imageId, source, target,
    auditResults: ['Accepted', 'Succeeded'] }
}

export async function verifyInstalledImageTag(options) {
  const { page, read, expect, lab } = options
  const build = await verifyInstalledImageBuild(options)
  const resourceId = 'image:' + build.imageId
  const parameters = { target }
  const origin = new URL(page.url()).origin
  const route = origin + '/api/v1/containers/image-tag'
  const get = async path => {
    const response = await read(page, '/api/v1/' + path)
    assert.equal(response.status, 200)
    return response.data
  }
  const details = () => get('images/details?resourceId=' + encodeURIComponent(resourceId))
  const button = (scope, name) => scope.getByRole('button', { name, exact: true })
  const dialog = page.getByRole('dialog', { name: '添加本地标签', exact: true })
  const post = async (url, name) => {
    const [response] = await Promise.all([
      page.waitForResponse(r => r.url() === url && r.request().method() === 'POST'),
      button(dialog, name).click(),
    ])
    return response
  }
  const preview = async () => {
    await page.goto(origin + '/docker/images')
    const row = page.locator('.el-table__body tr').filter({ hasText: build.imageId.slice(0, 19) })
    await button(row, '添加标签').click()
    await expect(dialog.locator('code').first()).toHaveText(build.imageId)
    await dialog.getByRole('textbox').fill(target)
    const response = await post(route + '/plan', '检查标签')
    assert.deepEqual(response.request().postDataJSON(), { resourceId, parameters })
    return response
  }
  let submissions = 0
  const capture = request => {
    if (request.method() === 'POST' && request.url() === route) submissions++
  }
  page.on('request', capture)
  try {
    checkTagImage(build, await details())
    const response = await preview()
    assert.equal(response.status(), 200)
    const plan = await response.json()
    assert.ok(plan.planHash && plan.changes.some(line => line.includes(target) && line.includes(build.imageId)))
    await expect(dialog).toContainText(target)
    assert.equal(submissions, 0)
    checkTagImage(build, await details())
    const accepted = await post(route, '确认添加')
    assert.equal(accepted.status(), 202)
    const request = accepted.request()
    const idempotencyKey = request.headers()['idempotency-key']
    assert.ok(idempotencyKey)
    assert.deepEqual(request.postDataJSON(), { resourceId, parameters, confirmed: true, planHash: plan.planHash, idempotencyKey })
    const { id } = await accepted.json()
    assert.match(id, uuid)
    const link = page.getByRole('link', { name: '查看任务详情', exact: true })
    await expect(link).toHaveAttribute('href', new RegExp('jobId=' + id + '$'))
    let job
    await expect.poll(async () => {
      job = await get('jobs/' + id)
      return ['Succeeded', 'Failed', 'Canceled'].includes(job.state)
    }, { timeout: 90000, intervals: [1500] }).toBe(true)
    assert.equal(job.id, id)
    const receipt = verifyTagReceipt(build, job, await details(), await get('audit?action=' + action))
    await link.click()
    const result = page.locator('.image-receipt')
    await expect(result).toContainText('已添加本地标签 ' + target)
    await expect(result).toContainText(build.imageId)
    assert.equal((await preview()).status(), 409)
    await expect(dialog).toContainText('这个标签已被使用')
    await expect(button(dialog, '确认添加')).toHaveCount(0)
    checkTagImage(build, await details(), true)
    assert.equal(submissions, 1)
    await writeFile(lab + '/installed-image-tag.json', JSON.stringify({
      ...receipt, existingTag: 409, submissions,
    }, null, 2) + '\n', { flag: 'wx', mode: 0o600 })
  } finally { page.off('request', capture) }
}
