import { expect, test } from '@playwright/test'
import { configurationResponse } from './fixtures/configuration.mjs'

for (const width of [320, 1440]) {
  test('磁盘空间与刷新失败 ' + width, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 })
    await page.addInitScript(() =>
      sessionStorage.setItem('whaledeck-preview-authenticated', 'true'),
    )
    let denied = false
    let scans = 0
    let dockerCalls = 0
    await page.route('**/api/v1/**', (route) => {
      const url = route.request().url()
      if (url.endsWith('/host/network-interfaces')) return route.fulfill({ json: [] })
      if (url.endsWith('/host/docker-usage')) {
        dockerCalls++
        if (dockerCalls === 1) return route.fulfill({ json: [{ state: 'Running' }] })
        if (dockerCalls > 2)
          return route.fulfill({ json: [{ state: 'Unavailable', name: 'summary' }] })
        return route.fulfill({
          json: [
            {
              id: 'images',
              name: 'images',
              state: 'Complete',
              attributes: {
                sizeBytes: '1073741824',
                count: '8',
                activeCount: '2',
                reclaimableBytes: '1024',
                sampledAt: '2026-01-01T00:00:00Z',
              },
            },
            {
              id: 'cache',
              name: 'build-cache',
              state: 'Complete',
              attributes: { sizeBytes: '1073741824', count: '42', sharedBytes: '1048576' },
            },
          ],
        })
      }
      if (url.endsWith('/host/storage-directories')) {
        scans++
        if (scans > 1) return route.fulfill({ status: 503, json: { title: '暂时无法检查' } })
        return route.fulfill({
          json: [
            {
              id: 'log',
              type: 'StorageRoot',
              name: '/var/log',
              state: 'Limited',
              attributes: { allocatedBytes: '1024', entries: '20000', skipped: '1' },
            },
            {
              id: 'big',
              type: 'StorageDirectory',
              name: '/var/log/' + 'x'.repeat(130),
              attributes: { root: '/var/log', allocatedBytes: '512' },
            },
            {
              id: 'cache',
              type: 'StorageRoot',
              name: '/var/cache',
              state: 'Unavailable',
              attributes: {},
            },
          ],
        })
      }
      if (url.endsWith('/host/storage-devices')) {
        if (denied) return route.fulfill({ status: 403, json: { title: '权限不足' } })
        return route.fulfill({
          json: [
            {
              id: 'a',
              name: '/dev/sda',
              type: 'BlockDevice',
              attributes: {
                mountPoints: '/data/' + 'x'.repeat(90),
                model: 'Archive',
                rotational: 'true',
              },
            },
            {
              id: 'b',
              name: '/dev/nvme0n1',
              type: 'BlockDevice',
              attributes: {
                mountPoints: '/',
                model: 'System',
                transport: 'nvme',
                usagePercent: '92',
                availableBytes: '8589934592',
                usedBytes: '89120571392',
                filesystemSizeBytes: '107374182400',
              },
            },
            { id: 'c', name: '/dev/sdb', attributes: { mountPoints: '[SWAP]' } },
          ],
        })
      }
      return route.fulfill({ json: configurationResponse(url) })
    })
    await page.goto('/host/resources')
    const panel = page.getByRole('region', { name: '磁盘空间' })
    await expect(panel.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '92')
    await expect(panel.locator('.volume').first()).toContainText('可用 8.0 GiB')
    await expect(panel).toContainText('未获取到容量')
    await expect(panel).not.toContainText('[SWAP]')
    await expect(page.getByText('NVMe', { exact: true }).first()).toBeAttached()
    expect(
      await panel.evaluate(
        (el) =>
          el.scrollWidth <= el.clientWidth + 1 &&
          el.getBoundingClientRect().right <= window.innerWidth + 1,
      ),
    ).toBe(true)
    const scan = page.getByRole('region', { name: '日志与缓存' })
    await expect(scan).toBeVisible()
    expect(scans).toBe(0)
    await scan.getByRole('button').click()
    await expect(scan).toContainText('只显示已统计的部分')
    await expect(scan).toContainText('无法读取')
    await expect(scan).toContainText('512 B')
    expect(
      await scan.evaluate(
        (el) =>
          el.scrollWidth <= el.clientWidth + 1 &&
          el.getBoundingClientRect().right <= window.innerWidth + 1,
      ),
    ).toBe(true)
    await scan.getByRole('button').click()
    await expect(scan.locator('.el-alert')).toBeVisible()
    await expect(scan).not.toContainText('512 B')
    const docker = page.getByRole('region', { name: 'Docker 空间' })
    await expect(docker).toBeVisible()
    expect(dockerCalls).toBe(0)
    await docker.getByRole('button').click()
    await expect(docker).toContainText('其中共享 1.0 MiB', { timeout: 12000 })
    await expect(docker).toContainText('使用中 2 项')
    await expect(docker).toContainText('预计可回收 —')
    await expect(docker).not.toContainText('2.0 GiB')
    expect(
      await docker.evaluate(
        (el) =>
          el.scrollWidth <= el.clientWidth + 1 &&
          el.getBoundingClientRect().right <= window.innerWidth + 1,
      ),
    ).toBe(true)
    await docker.getByRole('button').click()
    await expect(docker.locator('.el-alert')).toBeVisible()
    await expect(docker).not.toContainText('1.0 GiB')
    denied = true
    await page.locator('.host-resources-page .page-heading button').click()
    await expect(panel.locator('.volume')).toHaveCount(0)
    await expect(page.locator('.host-resources-page .el-alert')).toBeVisible()
  })
}
