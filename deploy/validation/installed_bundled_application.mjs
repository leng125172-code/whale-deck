import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'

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
