import { test, expect } from '@playwright/test'
import { execFileSync } from 'node:child_process'
import { mkdtemp, rm, readdir } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { configurationResponse } from './fixtures/configuration.mjs'
import { verifyInstalledPurchaseDownload } from '../../deploy/validation/installed_purchase_download.mjs'

test('Chrome saves a real purchase archive and a separate container reads the order', async ({
  page,
}) => {
  test.skip(
    process.env.WHALEDECK_RUN_PURCHASE_RESTORE !== '1',
    'Requires the local pinned purchase image',
  )
  test.setTimeout(240000)
  const lab = await mkdtemp(join(tmpdir(), 'wd-purchase-browser-'))
  try {
    const data = JSON.parse(
      execFileSync('python3', ['-B', '../tests/test_purchase_restore_native.py', lab], {
        encoding: 'utf8',
        timeout: 120000,
      }),
    )
    const id = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'
    const job = { id, state: 'Succeeded', phase: 'Succeeded', progressPercent: 100 }
    const slug = 'portable-host-proof'
    const record = {
      id: '41d38c8a-4861-4002-a968-b1ea9fa40d7d',
      jobId: id,
      instanceResourceId: 'application:' + slug,
      status: 'Succeeded',
      checksum: data.checksum,
      checksumAlgorithm: 'SHA256',
      policyId: null,
      verifiedAtUtc: new Date().toISOString(),
      startedAtUtc: new Date().toISOString(),
      relativePath: slug + '/' + data.job + '.tar.gz',
      expiresAtUtc: null,
      errorCode: null,
      sizeBytes: 1024,
    }
    let submitted = false
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    await page.route('**/api/v1/**', (route) => {
      const url = route.request().url()
      const key = new URL(url).pathname.slice('/api/v1/'.length)
      if (key === 'applications')
        return route.fulfill({
          json: [
            {
              ...configurationResponse(url)[0],
              id: record.instanceResourceId,
              name: '普通主机页面安装验证',
              attributes: { composeProject: 'whaledeck-app-' + slug },
            },
          ],
        })
      if (key === 'applications/backup/plan')
        return route.fulfill({
          json: { planHash: 'a'.repeat(64), changes: ['暂停归档'], warnings: [] },
        })
      if (key === 'applications/backup') {
        submitted = true
        return route.fulfill({ status: 202, json: job })
      }
      if (key === 'backups/records') return route.fulfill({ json: submitted ? [record] : [] })
      if (key === 'backups/records/' + record.id + '/download')
        return route.fulfill({
          path: join(lab, data.job + '.tar'),
          contentType: 'application/octet-stream',
          headers: { 'Content-Disposition': 'attachment; filename="' + data.job + '.tar"' },
        })
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/applications')
    const receipt = await verifyInstalledPurchaseDownload({
      page,
      expect,
      lab,
      read: async (_, url) => ({
        status: 200,
        data: url.startsWith('/api/v1/jobs/') ? job : [record],
      }),
      guest: () =>
        JSON.stringify({
          ...data,
          productionDataRead: false,
          persistentDataMountProven: true,
          containerId: '1'.repeat(64),
          actualHttpHealthPassed: true,
          imageId: 'sha256:1f696b5b95447c3f98d88c9088ad491f594aaf77f4965469c1c908c7af2ff1e9',
          volume: 'whaledeck-app-portable-host-proof-data',
          xlsxContainsSavedTitle: true,
        }),
    })
    expect(receipt.directBundle).toBe(true)
    expect(receipt.orderMatched).toBe(true)
    expect((await readdir(lab)).sort()).toEqual([
      data.job + '.tar',
      'purchase-download-receipt.json',
    ])
  } finally {
    await rm(lab, { recursive: true, force: true })
  }
})
