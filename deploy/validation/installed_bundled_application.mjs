import assert from 'node:assert/strict'
import { isDeepStrictEqual } from 'node:util'
import { readFile, writeFile } from 'node:fs/promises'

export async function verifyBundledApplicationInstallation({ page, read, expect, guest, lab }) {
  const slug = 'portable-host-proof'
  const displayName = '普通主机页面安装验证'
  const image = 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9'
  await page.goto(new URL('/applications', page.url()).href)
  await expect(page.getByRole('heading', { name: '应用管理', exact: true })).toBeVisible()
  const before = await read(page, '/api/v1/applications')
  assert.equal(before.status, 200)
  assert.equal(before.data.some(item => item.id === 'application:' + slug), false)
  const catalog = await read(page, '/api/v1/applications/popular')
  assert.equal(catalog.status, 200)
  const bundled = catalog.data.applications.find(item => item.id === 'purchase-list-generator')
  assert.equal(bundled.source, 'bundled')
  assert.equal(bundled.image, image)
  assert.equal(bundled.available, true)
  assert.equal(bundled.installed, false)
  await page.locator('.app-toolbar .el-radio-button').filter({ hasText: '热门目录' }).click()
  const tile = page.locator('.catalog-card').filter({ hasText: '采购单生成器' })
  await expect(tile.getByText('随包应用', { exact: true })).toBeVisible()
  await tile.screenshot({ path: lab + '/bundled-ui-catalog-before-install.png', animations: 'disabled' })
  await tile.getByRole('button', { name: '安装', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '安装应用', exact: true })
  async function fill(label, value) {
    const field = dialog.locator('.el-form-item').filter({ has: page.locator('label').filter({ hasText: new RegExp('^' + label + '$') }) })
    await field.getByRole('textbox').fill(value)
  }
  await fill('应用标识', slug)
  await fill('显示名称', displayName)
  await expect(dialog.getByText('OCI 镜像', { exact: true })).toHaveCount(0)
  const ports = dialog.locator('.el-form-item').filter({ has: page.locator('label').filter({ hasText: /^端口映射$/ }) }).getByRole('textbox')
  await expect(ports).toHaveValue('127.0.0.1:18766:18766/tcp')
  await dialog.screenshot({ path: lab + '/bundled-ui-install-defaults.png', animations: 'disabled' })
  const queued = page.waitForResponse(response => response.request().method() === 'POST' &&
    new URL(response.url()).pathname === '/api/v1/applications/install')
  await dialog.getByRole('button', { name: '预检并安装', exact: true }).click()
  const confirm = page.locator('.el-message-box')
  await expect(confirm).toBeVisible()
  await confirm.getByRole('button', { name: '安装', exact: true }).click()
  const response = await queued
  assert.equal(response.status(), 202)
  const submitted = response.request().postDataJSON()
  assert.equal(submitted.parameters.templateId, 'bundled-purchase-list-generator')
  assert.equal(submitted.parameters.image, image)
  assert.equal(submitted.parameters.autoupdate, 'false')
  const job = await response.json()
  let terminal
  await expect.poll(async () => {
    const result = await read(page, '/api/v1/jobs/' + job.id)
    assert.equal(result.status, 200)
    terminal = result.data
    return ['Succeeded', 'Failed', 'Canceled', 'RolledBack'].includes(terminal.state)
  }, { timeout: 150000, intervals: [1500] }).toBe(true)
  // Keep bounded task metadata even when the first real installation fails.
  // Diagnostic bodies can contain private environment values; omit them.
  const finite = value => typeof value === 'string' && /^[A-Za-z0-9_.:-]{1,128}$/.test(value) ? value : null
  await writeFile(lab + '/portable-ui-job-terminal.json', JSON.stringify({
    id: finite(job.id), state: finite(terminal.state),
    errorCode: finite(terminal.errorCode), phase: finite(terminal.phase),
  }, null, 2) + '\n', { mode: 0o600 })
  assert.equal(terminal.state, 'Succeeded', 'Initial application installation failed')
  const actual = JSON.parse(guest('purchase-inspect'))
  const observations = []
  const started = performance.now()
  const inspected = Object.fromEntries(['imageId', 'containerId', 'workingDirectory',
    'actualHttpHealthPassed', 'bundledTemplateIdentityProven', 'automaticDataVolumeProven']
    .map(key => [key, actual[key]]))
  async function saveObservation(observation) {
    observations.push({ elapsedMs: Math.round(performance.now() - started), ...observation })
    if (observations.length > 64) observations.shift()
    await writeFile(lab + '/bundled-ui-install-observations.json', JSON.stringify({ inspected, observations }, null, 2) + '\n', { mode: 0o600 })
  }
  await saveObservation({ phase: 'actual-container-inspected' })
  assert.equal(actual.imageId, image)
  assert.equal(actual.actualHttpHealthPassed, true)
  assert.equal(actual.bundledTemplateIdentityProven, true)
  assert.equal(actual.automaticDataVolumeProven, true)
  assert.equal(actual.workingDirectory, '/var/lib/whaledeck-data/apps/' + slug)
  let discovery, found, installedCatalog, installedEntry, records, installation
  // Job completion and the asynchronously refreshed inventory are separate
  // observations. Use the caller's unchanged20-second page-readiness window;
  // every original identity assertion below remains mandatory.
  await expect.poll(async () => {
    discovery = await read(page, '/api/v1/applications')
    found = Array.isArray(discovery.data) ? discovery.data.find(item => item.id === 'application:' + slug) : undefined
    installedCatalog = await read(page, '/api/v1/applications/popular')
    installedEntry = installedCatalog.data?.applications?.find(item => item.id === 'purchase-list-generator')
    records = await read(page, '/api/v1/applications/installations')
    installation = Array.isArray(records.data) ? records.data.find(item => item.catalogAppId === slug) : undefined
    await saveObservation({ phase: 'post-install-api-readiness',
      discoveryStatus: discovery.status, type: found?.type ?? null,
      isProtected: found?.isProtected ?? null, workingDirectory: found?.attributes?.workingDirectory ?? null,
      catalogStatus: installedCatalog.status, catalogInstalled: installedEntry?.installed ?? null,
      recordsStatus: records.status, templateId: installation?.templateId ?? null,
      templateVersion: installation?.templateVersion ?? null,
      discoveredDisplayName: found?.name ?? null, savedDisplayName: installation?.displayName ?? null })
    return discovery.status === 200 && found?.type === 'ComposeApplication' && found.isProtected === false &&
      found.attributes.workingDirectory === actual.workingDirectory && installedCatalog.status === 200 &&
      installedEntry?.installed === true && records.status === 200 &&
      installation?.templateId === 'bundled-purchase-list-generator' && installation.templateVersion === '1' &&
      found.name === displayName && found.attributes.displayName === displayName && installation.displayName === displayName
  }, { intervals: [500] }).toBe(true)
  assert.equal(discovery.status, 200)
  assert.equal(found?.type, 'ComposeApplication')
  assert.equal(found.isProtected, false)
  assert.equal(found.attributes.workingDirectory, actual.workingDirectory)
  assert.equal(installedCatalog.status, 200)
  assert.equal(installedCatalog.data.applications.find(item => item.id === 'purchase-list-generator').installed, true)
  assert.equal(records.status, 200)
  assert.equal(installation.templateId, 'bundled-purchase-list-generator')
  assert.equal(installation.templateVersion, '1')
  assert.equal(installation.displayName, displayName)
  assert.equal(found.name, displayName)
  assert.equal(found.attributes.displayName, displayName)
  assert.equal(actual.displayNameFromManifest, displayName)
  await page.reload()
  const card = page.locator('article.installed-row').filter({ has: page.getByText(displayName, { exact: true }) })
  await expect(card).toBeVisible()
  await expect(card.getByText('已启动', { exact: true })).toBeVisible()
  await card.screenshot({ path: lab + '/portable-ui-installed-card.png', animations: 'disabled' })
  return { initialUiInstallationPassed: true, displayNameProven: true, displayName, nativeCatalogUiInstallationProven: true, manualImageOrDataVolumeConfiguration: false, job: { id: job.id, state: terminal.state }, ...actual,
    persistenceOrRecoveryProven: false, productionDataRead: false }
}

// Runs after the purchase and website reboot checks, only on a disposable QA installation.
export async function verifyInstalledSiteExamples({ page, read, expect, guest, lab }) {
  assert.equal(typeof guest, 'function')
  const installed = []
  for (const [runtime, port] of [['dotnet', 18771], ['node', 18772], ['python', 18773]]) {
    const id = 'packing-' + runtime
    const templateId = 'bundled-' + id
    const catalog = await read(page, '/api/v1/applications/popular')
    assert.equal(catalog.status, 200)
    const item = catalog.data.applications.find(entry => entry.id === id)
    assert.equal(item?.source, 'site-example')
    assert.equal(item.templateId, templateId)
    assert.equal(item.available, true)
    assert.equal(item.installed, false)
    assert.match(item.image, /^sha256:[0-9a-f]{64}$/)
    assert.equal(item.defaultPorts, '127.0.0.1:' + port + ':8080/tcp')
    await page.goto(new URL('/applications', page.url()).href)
    await page.locator('.app-toolbar .el-radio-button').filter({ hasText: '热门目录' }).click()
    const tile = page.locator('.catalog-card').filter({ has: page.getByText(item.name, { exact: true }) })
    await tile.getByRole('button', { name: '安装', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '安装应用', exact: true })
    await expect(dialog).not.toContainText('数据卷')
    const capacity = dialog.locator('.el-form-item').filter({ hasText: '每箱件数' }).getByRole('spinbutton')
    await capacity.fill('25')
    await capacity.blur()
    await dialog.screenshot({ path: lab + '/example-' + runtime + '.png', animations: 'disabled' })
    await dialog.getByRole('button', { name: '预检并安装', exact: true }).click()
    const confirm = page.locator('.el-message-box')
    await expect(confirm).toContainText('本机端口 ' + port)
    const queued = page.waitForResponse(response => response.request().method() === 'POST' &&
      new URL(response.url()).pathname === '/api/v1/applications/install')
    await confirm.getByRole('button', { name: '安装', exact: true }).click()
    const response = await queued
    assert.equal(response.status(), 202)
    const parameters = response.request().postDataJSON().parameters
    assert.equal(parameters.templateId, templateId)
    assert.equal(parameters.image, item.image)
    assert.equal(parameters.ports, item.defaultPorts)
    assert.equal(parameters.inputKind, 'environment')
    assert.equal(parameters.environment, undefined)
    const job = await response.json()
    await expect.poll(async () => {
      const result = await read(page, '/api/v1/jobs/' + job.id)
      assert.equal(result.status, 200)
      return ['Succeeded', 'Failed', 'Canceled', 'RolledBack'].includes(result.data.state) ? result.data.state : 'waiting'
    }, { timeout: 150000, intervals: [1500] }).not.toBe('waiting')
    assert.equal((await read(page, '/api/v1/jobs/' + job.id)).data.state, 'Succeeded')
    await expect.poll(async () => {
      const apps = await read(page, '/api/v1/applications')
      const records = await read(page, '/api/v1/applications/installations')
      const catalog = await read(page, '/api/v1/applications/popular')
      const found = apps.data?.find(app => app.id === 'application:' + id)
      const record = records.data?.find(entry => entry.catalogAppId === id)
      return found?.attributes?.bundledApplicationId === id && record?.templateId === templateId &&
        record?.templateVersion === item.version && catalog.data?.applications?.some(entry => entry.id === id && entry.installed)
    }, { timeout: 30000, intervals: [1500] }).toBe(true)
    installed.push({ id, templateId, port, version: item.version, image: item.image, jobId: job.id, state: 'Succeeded' })
    await writeFile(lab + '/site-examples-installed.json', JSON.stringify(installed, null, 2) + '\n', { mode: 0o600 })
  }
  const postboot = JSON.parse(await readFile(lab + '/website-ui-postboot-receipt.json', 'utf8'))
  const settings = []
  const jobs = new Set(installed.map(item => item.jobId))
  for (const item of installed)
    settings.push(await checkSavedLimits({ page, read, expect, jobs }, item))
  const proof = verifyPackingCalculations(JSON.parse(guest('website-examples')), postboot)
  await writeFile(lab + '/site-example-settings.json',
    JSON.stringify({ source: proof.source, bootId: proof.bootId, settings }, null, 2) + '\n',
    { mode: 0o600, flag: 'wx' })
  await writeFile(lab + '/site-example-calculations.json', JSON.stringify(proof, null, 2) + '\n',
    { mode: 0o600, flag: 'wx' })
}

export function verifyPackingCalculations(value, postboot) {
  assert.equal(postboot.postbootAccepted, true)
  assert.match(postboot.source, /^[a-f0-9]{40}$/)
  assert.equal(postboot.source, postboot.native.source)
  assert.match(postboot.native.bootId, /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/)
  const expected = {
    source: postboot.source,
    bootId: postboot.native.bootId,
    calculations: ['dotnet', 'node', 'python'].map((name, i) => ({
      id: 'packing-' + name,
      port: 18771 + i,
      capacity: 25,
      samples: [{ pieces: 125, boxes: 5, lastBox: 25 }, { pieces: 126, boxes: 6, lastBox: 1 }],
      invalidQuantityStatus: 400,
    })),
  }
  // Keep unvalidated payloads out of browser logs.
  if (!isDeepStrictEqual(value, expected)) throw new Error('Installed site example results differ from the selected settings')
  return expected
}

// Keep the installed ports and capacity so the final guest HTTP checks also test preservation.
export function limitSnapshot(data, item, stage) {
  const saved = stage === 'initial' ? [0.5, 192] : [0.75, 256]
  const live = stage === 'applied' ? saved : [0.5, 192]
  const site = data?.siteExample
  const service = data?.services?.[0]
  if (!['initial', 'saved', 'applied'].includes(stage) ||
      data?.resourceId !== 'application:' + item.id || data.services?.length !== 1 ||
      service?.name !== 'app' || service.image !== item.image || service.memoryLimitUnresolved ||
      site?.hostPort !== item.port || site.version !== item.version || site.state !== 'Healthy' ||
      service.cpus !== saved[0] || service.memoryMb !== saved[1] ||
      site.running?.hostPort !== item.port || site.running.cpus !== live[0] ||
      site.running.memoryMb !== live[1] || site.running.matchesSaved !== (stage !== 'saved'))
    throw new Error('Unexpected saved or running site example settings at ' + stage)
  return { stage, port: item.port, saved, live, matchesSaved: site.running.matchesSaved }
}

async function checkSavedLimits({ page, read, expect, jobs }, item) {
  const resource = 'application:' + item.id
  const query = encodeURIComponent(resource)
  const snapshots = []
  const jobIds = []
  async function observe(stage) {
    const result = await read(page, '/api/v1/applications/configuration?resourceId=' + query)
    assert.equal(result.status, 200)
    snapshots.push(limitSnapshot(result.data, item, stage))
  }
  await observe('initial')
  for (const apply of [false, true]) {
    await page.goto(new URL('/applications?configure=' + query, page.url()).href)
    const editor = page.getByRole('dialog', { name: '应用参数', exact: true })
    const field = name => editor.getByRole('spinbutton', { name, exact: true })
    const live = editor.getByRole('region', { name: '示例运行情况' })
    await expect(live).toContainText('0.5 核')
    await expect(live).toContainText('192 MiB')
    await expect(field('本机端口')).toHaveValue(String(item.port))
    await expect(field('每箱件数')).toHaveValue('')
    if (apply) {
      await expect(live).toContainText('与已保存的配置不同')
      await editor.getByText('保存并重部署', { exact: true }).click()
    } else {
      for (const [name, value] of [['CPU 上限', '0.75'], ['内存上限', '256']]) {
        await field(name).fill(value)
        await field(name).blur()
      }
    }
    await expect(field('CPU 上限')).toHaveValue('0.75')
    await expect(field('内存上限')).toHaveValue('256')
    const [preview] = await Promise.all([
      page.waitForResponse(r => r.request().method() === 'POST' &&
        new URL(r.url()).pathname === '/api/v1/applications/configuration/plan'),
      editor.getByRole('button', { name: '预检并提交', exact: true }).click(),
    ])
    assert.equal(preview.status(), 200)
    const confirm = page.getByRole('dialog', { name: apply ? '保存配置并重部署' : '仅保存配置', exact: true })
    await expect(confirm).toContainText(apply ? '使用已保存的配置' : 'CPU 上限从 0.5 核改为 0.75 核')
    await expect(confirm).toContainText('256 MiB')
    const [response] = await Promise.all([
      page.waitForResponse(r => r.request().method() === 'POST' &&
        new URL(r.url()).pathname === '/api/v1/applications/configure'),
      confirm.getByRole('button', { name: '确认提交', exact: true }).click(),
    ])
    assert.equal(response.status(), 202)
    verifySettingsSubmission(item.id, preview.request().postDataJSON(), await preview.json(),
      response.request().postDataJSON())
    const { id } = await response.json()
    assert.match(id, /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/)
    assert.ok(!jobs.has(id))
    jobs.add(id)
    jobIds.push(id)
    await expect.poll(async () => {
      const result = await read(page, '/api/v1/jobs/' + id)
      assert.equal(result.status, 200)
      return settingsJobState(id, result.data)
    }, { timeout: 150000, intervals: [1500] }).not.toBe('waiting')
    const terminal = await read(page, '/api/v1/jobs/' + id)
    assert.equal(terminal.status, 200)
    assert.equal(settingsJobState(id, terminal.data), 'Succeeded')
    await observe(apply ? 'applied' : 'saved')
  }
  return { id: item.id, jobIds, snapshots }
}


// Compare in memory. Do not include input tickets or request bodies in failure output.
export function verifySettingsSubmission(slug, preview, plan, request) {
  const resource = 'application:' + slug
  const parameters = request?.parameters
  const present = value => typeof value === 'string' && value.trim().length > 0
  if (preview?.resourceId !== resource || request?.resourceId !== resource ||
      parameters?.slug !== slug || request.confirmed !== true ||
      !present(plan?.planHash) || request.planHash !== plan.planHash ||
      !present(preview.expectedFingerprint) || parameters.expectedFingerprint !== preview.expectedFingerprint ||
      !present(preview.inputTicket) || parameters.inputTicket !== preview.inputTicket ||
      parameters.inputKind !== 'environment' || Object.keys(parameters).length !== 4)
    throw new Error('Configuration submission differs from the approved preview')
}

export function settingsJobState(id, job) {
  if (job?.id !== id) throw new Error('Unexpected configuration job')
  return ['Succeeded', 'Failed', 'Canceled', 'RolledBack'].includes(job.state) ? job.state : 'waiting'
}
