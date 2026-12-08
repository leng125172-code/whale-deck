import { expect, test, type Locator, type Page } from '@playwright/test'
import { installTelemetryFixture, telemetryFixture } from './telemetry-fixture'

test.use({ baseURL: process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174' })

async function choose(page: Page, name: string, label: string) {
  await page
    .getByRole('combobox', { name, exact: true })
    .locator('xpath=ancestor::div[contains(@class,"el-select__wrapper")]')
    .click()
  await page.getByRole('option', { name: label, exact: true }).click()
}

async function checkTextContrast(card: Locator, selectors: string[]) {
  const contrast = await card.evaluate((element, textSelectors) => {
    const context = document.createElement('canvas').getContext('2d')!
    const luminance = (color: string) => {
      context.clearRect(0, 0, 1, 1)
      context.fillStyle = color
      context.fillRect(0, 0, 1, 1)
      const linear = Array.from(context.getImageData(0, 0, 1, 1).data.slice(0, 3), (byte) => {
        const channel = byte / 255
        return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4
      })
      return 0.2126 * linear[0]! + 0.7152 * linear[1]! + 0.0722 * linear[2]!
    }
    const background = luminance(getComputedStyle(element).backgroundColor)
    return textSelectors.map((selector) => {
      const foreground = luminance(getComputedStyle(element.querySelector(selector)!).color)
      return (Math.max(background, foreground) + 0.05) / (Math.min(background, foreground) + 0.05)
    })
  }, selectors)
  expect(contrast.every((value) => value >= 4.5)).toBe(true)
}

for (const width of [320, 1045, 1440, 1920]) {
  for (const colorScheme of ['light', 'dark'] as const) {
    test(`usage metric cards at ${width}px in ${colorScheme} preserve samples and fit`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 1000 })
      await page.emulateMedia({ colorScheme })
      await installTelemetryFixture(page)
      const now = Math.floor(Date.now() / 6000) * 6000
      const time = (offset: number) => new Date(now + offset * 1000).toISOString()
      const metrics = [
        { kind: 'cpu.utilization', deviceId: 'host', value: 80, offset: 0 },
        { kind: 'memory.utilization', deviceId: 'host', value: 20, offset: -18 },
        { kind: 'disk.utilization', deviceId: '/data/nvme', value: 95, offset: 0 },
      ].map(({ offset, ...sample }) => ({
        ...sample,
        quality: 'Good',
        unit: 'percent',
        sampledAtUtc: time(offset),
      }))
      await page.route('**/api/v1/overview', (route) =>
        route.fulfill({
          json: {
            scope: 'Administrator',
            sampledAtUtc: time(0),
            platformStatus: 'Healthy',
            portals: [],
            agent: { available: true, dockerAvailable: true, status: 'Ready' },
            host: null,
            resources: [],
            metrics,
            applications: [],
            catalogIsStale: false,
          },
        }),
      )
      await page.route('**/api/v1/metrics?**', (route) =>
        route.fulfill({
          json: [
            {
              kind: 'cpu.utilization',
              deviceId: 'host',
              unit: 'percent',
              points: [
                { sampledAtUtc: time(-24), value: 10, quality: 'Good' },
                { sampledAtUtc: time(-18), value: 20, quality: 'Good' },
                { sampledAtUtc: time(-12), value: null, quality: 'Missing' },
                { sampledAtUtc: time(-6), value: 60, quality: 'Good' },
              ],
            },
          ],
        }),
      )
      await page.goto('/')
      const cpu = page.getByRole('article', { name: 'CPU 使用率', exact: true })
      await expect(cpu.locator('.usage-card__value')).toHaveText('80.0%')
      await expect(cpu.getByRole('img')).toHaveAccessibleName(/缺失采样留空/)
      await expect(cpu.locator('svg path')).toHaveCount(2)
      await expect(cpu).toContainText('42.5%')
      await expect(cpu).toContainText('占用较高')
      await checkTextContrast(cpu, ['.usage-card__value strong', '.usage-card__status'])
      const memory = page.getByRole('article', { name: '内存使用率', exact: true })
      await expect(memory).toContainText('采样已过期')
      await expect(memory.locator('.usage-card__value')).toHaveText('—')
      const disk = page.getByRole('article', { name: '硬盘使用率', exact: true })
      await expect(disk).toContainText('/data/nvme')
      await expect(disk).toContainText('高占用')
      await expect
        .poll(() =>
          page.evaluate(
            () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
          ),
        )
        .toBeLessThanOrEqual(1)
      await page.locator('.status-grid').screenshot({
        path: `test-results/overview-usage-${width}-${colorScheme}.png`,
        scale: 'css',
      })
    })
  }
}

for (const state of ['fresh', 'idle', 'expired'] as const) {
  test(`live disk cards distinguish ${state} samples from a trailing unsampled slot`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 320, height: 1000 })
    await page.emulateMedia({ colorScheme: 'dark' })
    await installTelemetryFixture(page)
    const observedAt = Math.floor(Date.now() / 6000) * 6000
    const sampledAtUtc = new Date(observedAt - (state === 'expired' ? 18000 : 6000)).toISOString()
    const samples = [
      { kind: 'disk.read.iops', value: 0, quality: 'Good', unit: 'operationsPerSecond' },
      { kind: 'disk.write.iops', value: 14.33, quality: 'Good', unit: 'operationsPerSecond' },
      { kind: 'disk.read.latency', value: 0, quality: 'Idle', unit: 'milliseconds' },
      { kind: 'disk.write.latency', value: 6.24, quality: 'Good', unit: 'milliseconds' },
    ].map((sample) => ({ ...sample, deviceId: 'nvme0n1', sampledAtUtc }))
    await page.route('**/api/v1/overview', (route) =>
      route.fulfill({
        json: {
          scope: 'Administrator',
          sampledAtUtc: new Date(observedAt).toISOString(),
          platformStatus: 'Healthy',
          portals: [],
          agent: { available: true, dockerAvailable: true, status: 'Ready' },
          host: null,
          resources: [],
          metrics: samples,
          applications: [],
          catalogIsStale: false,
        },
      }),
    )
    await page.route('**/api/v1/metrics?**', (route) =>
      route.fulfill({
        json: samples.map((sample) => ({
          kind: sample.kind,
          deviceId: sample.deviceId,
          unit: sample.unit,
          points: [{ sampledAtUtc, value: sample.value, quality: sample.quality }],
        })),
      }),
    )
    await page.goto('/')
    const panel = page.locator('#monitoring')
    await panel.getByText('磁盘 IO', { exact: true }).click()
    await choose(page, '磁盘指标', 'IOPS')
    await expect(panel.locator('.telemetry-stat').nth(1)).toContainText(
      state === 'expired' ? '暂无有效采样' : '14.3 次/s',
    )
    await choose(page, '磁盘指标', '读写延迟')
    await expect(panel.locator('.telemetry-stat').first()).toContainText(
      state === 'expired' ? '暂无有效采样' : '无 I/O',
    )
    await expect(panel.locator('.telemetry-stat').nth(1)).toContainText(
      state === 'expired' ? '暂无有效采样' : '6.24 ms',
    )
    await expect
      .poll(() =>
        page.evaluate(
          () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
        ),
      )
      .toBeLessThanOrEqual(1)
  })
}

test('live telemetry keeps historical traces while current readings are unavailable', async ({
  page,
}) => {
  await installTelemetryFixture(page)
  let unavailable = false
  let holdRetry = false
  let retryStarted = false
  let completeRetry!: () => void
  const retry = new Promise<void>((resolve) => {
    completeRetry = resolve
  })
  await page.route('**/api/v1/overview', async (route) => {
    if (holdRetry) {
      retryStarted = true
      await retry
    }
    await route.fulfill(
      unavailable
        ? { status: 503, json: { title: 'Unavailable' } }
        : {
            json: {
              scope: 'Administrator',
              sampledAtUtc: new Date().toISOString(),
              platformStatus: 'Degraded',
              portals: [],
              agent: { available: false, dockerAvailable: false, status: 'Offline' },
              host: null,
              resources: [],
              metrics: [],
              applications: [],
              catalogIsStale: false,
            },
          },
    )
  })
  await page.goto('/')
  const panel = page.locator('#monitoring')
  const rate = panel.locator('.telemetry-stat').first()
  await expect(rate.locator('strong')).toHaveText('Agent 离线')
  await expect(rate.getByRole('img', { name: /当前下行趋势，实时 · 6 分钟/ })).toBeVisible()
  await expect(rate.getByText('窗口峰值', { exact: true })).toBeVisible()
  unavailable = true
  await expect(rate.locator('strong')).toHaveText('刷新失败', { timeout: 12000 })
  await expect(rate.locator('svg path').first()).toBeVisible()
  holdRetry = true
  try {
    await expect.poll(() => retryStarted, { timeout: 12000 }).toBe(true)
    await expect(rate.locator('strong')).toHaveText('刷新失败')
  } finally {
    completeRetry()
  }
})

for (const width of [320, 1045, 1440, 1920]) {
  for (const colorScheme of ['light', 'dark'] as const) {
    test(`${width}px ${colorScheme}: history/disk controls and chart fit`, async ({ page }) => {
      const errors: string[] = []
      page.on('pageerror', (error) => errors.push(error.message))
      await page.setViewportSize({ width, height: 1000 })
      await page.emulateMedia({ colorScheme })
      await installTelemetryFixture(page)
      await page.goto('/')
      const panel = page.locator('#monitoring')
      await expect(panel.getByRole('heading', { name: '实时监控' })).toBeVisible()
      await expect(panel.locator('.telemetry-chart')).toHaveAttribute('aria-label', /单位 MiB\/s/)
      const downstream = panel.locator('.telemetry-stat').first()
      await expect(downstream.locator('svg')).toBeVisible()
      expect(await downstream.locator('svg path').count()).toBeGreaterThan(1)
      await expect(downstream.getByText('窗口峰值', { exact: true })).toBeVisible()
      await checkTextContrast(downstream, [
        '.telemetry-stat__heading',
        '.telemetry-stat__main strong',
        '.telemetry-stat__peak dt',
        '.telemetry-stat__peak dd',
      ])
      await panel.getByText('磁盘 IO', { exact: true }).click()
      for (const [label, axis] of [
        ['1 小时', '1 小时前'],
        ['24 小时', '24 小时前'],
        ['7 天', '7 天前'],
      ]) {
        await choose(page, '监控时间窗口', label!)
        await expect(
          panel.locator('.telemetry-chart__axis').getByText(axis!, { exact: true }),
        ).toBeVisible()
        await expect(panel.locator('.telemetry-chart path').first()).toHaveAttribute('d', /M/)
      }
      await choose(page, '磁盘指标', 'IOPS')
      await expect(panel.locator('.telemetry-chart')).toHaveAttribute('aria-label', /单位 IOPS/)
      await choose(page, '磁盘指标', '读写延迟')
      await expect(panel.locator('.telemetry-chart')).toHaveAttribute('aria-label', /单位 ms/)
      await choose(page, '监控设备', 'nvme0n1')
      await expect(panel.locator('.telemetry-stat').first()).toContainText('ms')
      await expect(panel.locator('.telemetry-stat').first()).toContainText('时间桶均值峰值')
      await expect(panel.getByRole('img', { name: /末端读取均值趋势，7 天/ })).toBeVisible()
      await panel.scrollIntoViewIfNeeded()
      const bounds = await panel
        .locator('.monitoring-toolbar > *, .telemetry-chart, .telemetry-summary')
        .evaluateAll((elements) =>
          elements.map((element) => {
            const rect = element.getBoundingClientRect()
            return { left: rect.left, right: rect.right }
          }),
        )
      expect(bounds.every((rect) => rect.left >= 0 && rect.right <= width)).toBe(true)
      await expect
        .poll(() =>
          page.evaluate(
            () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
          ),
        )
        .toBeLessThanOrEqual(1)
      await panel.screenshot({
        path: `test-results/telemetry-${width}-${colorScheme}.png`,
        scale: 'css',
      })
      await choose(page, '监控设备', '全部磁盘')
      await choose(page, '磁盘指标', '读写速率')
      await choose(page, '监控时间窗口', '实时 · 6 分钟')
      await expect(panel.getByRole('heading', { name: '实时监控' })).toBeVisible()
      const path = panel.locator('.telemetry-chart path').first()
      await expect(path).toHaveAttribute('d', /M/)
      // A real six-second refresh keeps the existing rolling window instead of resetting it.
      const before = (await path.getAttribute('d'))!.split('M').length
      await page.waitForTimeout(6500)
      expect((await path.getAttribute('d'))!.split('M').length).toBeGreaterThanOrEqual(before - 1)
      expect(errors).toEqual([])
    })
  }
}

test('late history is ignored; failures and permission loss do not show stale administrator data', async ({
  page,
}) => {
  await installTelemetryFixture(page)
  let oneHourRequested = false
  let failure = false
  let forbidden = false
  await page.route('**/api/v1/metrics?**', async (route) => {
    const window = new URL(route.request().url()).searchParams.get('window') ?? 'live'
    if (window === '1h') {
      oneHourRequested = true
      await new Promise((resolve) => setTimeout(resolve, 1200))
    }
    try {
      await route.fulfill(
        forbidden
          ? { status: 403, json: { title: 'Forbidden' } }
          : failure
            ? { status: 503, json: { title: 'Unavailable' } }
            : { json: telemetryFixture(window) },
      )
    } catch {
      /* A deliberately aborted request can no longer be fulfilled. */
    }
  })
  await page.goto('/')
  const panel = page.locator('#monitoring')
  await expect(panel).toBeVisible()
  await choose(page, '监控时间窗口', '1 小时')
  await expect.poll(() => oneHourRequested).toBe(true)
  await choose(page, '监控时间窗口', '24 小时')
  await expect(panel.locator('.telemetry-chart')).toHaveAttribute('aria-label', /24 小时前/)
  await page.waitForTimeout(1400)
  await expect(
    panel.locator('.telemetry-chart__axis').getByText('24 小时前', { exact: true }),
  ).toBeVisible()
  failure = true
  await choose(page, '监控时间窗口', '7 天')
  await expect(panel.getByText('历史查询失败，请稍后重试；主机当前状态仍可查看。')).toBeVisible()
  await expect(panel.locator('.telemetry-chart path')).toHaveCount(0)
  forbidden = true
  await choose(page, '监控时间窗口', '24 小时')
  await expect(panel).toHaveCount(0)
  await expect(page.locator('.overview-page .el-alert')).toBeVisible()
})
