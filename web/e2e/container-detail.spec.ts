import { expect, test } from '@playwright/test'
import { installTerminalFixture } from './fixtures/terminal.mjs'
import { relationshipInspect, relationshipResponse } from './fixtures/relationships.mjs'

// Synthetic UI layout only; deployed Docker/identity acceptance is separate.
test.use({ baseURL: process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174' })
const environmentNames = Array.from(
  { length: 18 },
  (_, index) => `Authentication__LongConfigurationSection${index}__` + 'PublicSetting'.repeat(8),
)
const containerId = 'a'.repeat(64)
const otherId = 'b'.repeat(64)
const historyPath = `**/api/v1/metrics/containers/${containerId}`
function history() {
  const slot = Math.floor(Date.now() / 6000) * 6000
  const point = (offset: number, value: number | null, quality = 'Good') => ({
    sampledAtUtc: new Date(slot + offset * 6000).toISOString(),
    value,
    quality,
  })
  const cpu = {
    kind: 'container.cpu.utilization',
    deviceId: containerId,
    unit: 'percent',
    points: [
      ...Array.from({ length: 25 }, (_, index) => point(index - 58, (index * 19) % 140)),
      point(-32, 0, 'Warmup'),
      ...Array.from({ length: 29 }, (_, index) => point(index - 31, (index * 11) % 150)),
      point(-2, 180),
      point(-1, 120),
    ],
  }
  return [
    cpu,
    {
      ...cpu,
      kind: 'container.memory.utilization',
      points: cpu.points.map(({ value, ...sample }) => ({
        ...sample,
        value: value === null ? null : 10 + value / 12,
      })),
    },
    { ...cpu, deviceId: otherId, points: [point(-1, 950)] },
  ]
}

function detailSample(quality = 'Good', ageMs = 0) {
  const sampledAtUtc = new Date(Date.now() - ageMs).toISOString()
  return {
    ...relationshipResponse('/api/v1/containers/usage'),
    sampledAtUtc,
    items: [
      {
        containerId,
        sampledAtUtc,
        quality,
        cpuPercent: quality === 'Warmup' ? null : 125,
        memoryPercent: 15,
        memoryUsedBytes: Math.round(0.15 * 1024 ** 3),
        memoryLimitBytes: 1024 ** 3,
      },
    ],
  }
}

for (const width of [320, 760, 1045, 1046, 1440, 1920])
  for (const colorScheme of ['light', 'dark'] as const)
    test(`${width} ${colorScheme}: detail metrics stay readable with long configuration`, async ({
      page,
    }) => {
      const errors: string[] = []
      page.on('pageerror', (error) => errors.push(error.message))
      await page.setViewportSize({ width, height: 1000 })
      await page.emulateMedia({ colorScheme })
      const fixture = await installTerminalFixture(page)
      await page.route(historyPath, (route) => route.fulfill({ json: history() }))
      await page.route('**/api/v1/containers**', (route) => {
        const path = new URL(route.request().url()).pathname
        return route.fulfill({
          json: path.endsWith('/inspect')
            ? { ...relationshipInspect, id: containerId, cpus: 2, memoryMb: 1024, environmentNames }
            : path.endsWith('/stats')
              ? {
                  values: {
                    cpu: '1.99%',
                    memory: '156.3 MiB / 1.0 GiB',
                    memoryPercent: '15.26%',
                    network: '556 MiB / 209 MiB',
                    block: '0 B / 0 B',
                    pids: '24',
                  },
                }
              : path.endsWith('/containers')
                ? relationshipResponse(path).map((item: { id: string; status: string }) => ({
                    ...item,
                    id: item.id === 'demo' ? containerId : otherId,
                    status: 'Up 58 minutes (healthy)',
                  }))
                : path.endsWith('/usage')
                  ? detailSample()
                  : relationshipResponse(path),
        })
      })
      await page.goto('/containers')
      await page
        .locator('.container-card')
        .filter({ hasText: 'demo-web' })
        .getByRole('button', { name: '详情', exact: true })
        .click()
      const detail = page.locator('.container-detail')
      await expect(detail.getByText(environmentNames[0]!, { exact: false })).toBeVisible()
      const cpu = detail.getByRole('article', { name: 'CPU 使用率' })
      await expect(cpu.locator('.usage-card__value')).toHaveText('125.0%')
      await expect(cpu.getByText('180.0%')).toBeVisible()
      await expect(cpu.getByText('100% 为一个逻辑核心')).toBeVisible()
      await expect(cpu).toHaveAttribute('data-tone', 'neutral')
      await expect(cpu.locator('svg path')).toHaveCount(2)
      expect(
        await cpu.locator('svg path').evaluateAll((paths) =>
          paths.every((path) => {
            const { y, height } = (path as SVGPathElement).getBBox()
            return y >= 0 && y + height <= 44
          }),
        ),
      ).toBe(true)
      await expect(detail.getByRole('article', { name: '内存使用率' })).toContainText(
        '153.6 MiB / 1.0 GiB',
      )
      await page.evaluate(() => document.fonts.ready.then(() => true))
      const value = (label: string) =>
        detail
          .locator('tr')
          .filter({ has: page.getByText(label, { exact: true }) })
          .locator('.el-descriptions__content')
          .first()
      for (const label of ['状态', '进程数', '网络 I/O', '资源限制']) {
        const cell = value(label)
        const geometry = await cell.evaluate((element) => ({
          width: element.getBoundingClientRect().width,
          height: element.getBoundingClientRect().height,
          lineHeight: Number.parseFloat(getComputedStyle(element).lineHeight),
        }))
        expect(geometry.width).toBeGreaterThan(160)
        expect(geometry.height).toBeLessThan(geometry.lineHeight * 3 + 20)
      }
      const environment = value('环境变量名')
      await expect(environment).toContainText(environmentNames.at(-1)!)
      const configurations = environment.locator('xpath=ancestor::table')
      await expect(configurations.locator('tr').first().locator('td')).toHaveCount(2)
      expect(await environment.evaluate((element) => element.clientWidth)).toBeGreaterThan(
        width > 1045 ? 500 : 160,
      )
      const summary = detail.locator('.container-detail__summary')
      await expect(summary.locator('tr').first().locator('td, th')).toHaveCount(
        width > 1045 ? 4 : 2,
      )
      if (width > 1045) {
        const values = summary.locator('tr').first().locator('.el-descriptions__content')
        const first = await values.nth(0).boundingBox(),
          second = await values.nth(1).boundingBox()
        expect(Math.abs(first!.width - second!.width)).toBeLessThanOrEqual(2)
      }
      expect(await detail.evaluate((element) => element.scrollWidth <= element.clientWidth)).toBe(
        true,
      )
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
        true,
      )
      await detail.locator('.el-descriptions').first().scrollIntoViewIfNeeded()
      await page.screenshot({ path: `test-results/container-detail-${width}-${colorScheme}.png` })
      expect(fixture.state.writes).toEqual([])
      expect(errors).toEqual([])
    })

test('detail history refresh retains valid samples, then clears the drawer on permission loss', async ({
  page,
}) => {
  await installTerminalFixture(page)
  let historyStatus = 200
  let quality = 'Warmup'
  let ageMs = 0
  await page.route(historyPath, (route) =>
    route.fulfill({ status: historyStatus, json: historyStatus === 200 ? history() : {} }),
  )
  await page.route('**/api/v1/containers**', (route) => {
    const path = new URL(route.request().url()).pathname
    return route.fulfill({
      json: path.endsWith('/usage')
        ? detailSample(quality, ageMs)
        : path.endsWith('/containers')
          ? [{ ...relationshipResponse(path)[0], id: containerId }]
          : relationshipResponse(path),
    })
  })
  await page.goto('/containers')
  await page.getByRole('button', { name: '详情', exact: true }).click()
  const cpu = page.getByRole('article', { name: 'CPU 使用率' })
  await expect(cpu).toContainText('采样预热')
  await expect(cpu).toContainText('180.0%')
  await expect(
    page.getByRole('article', { name: '内存使用率' }).locator('.usage-card__value'),
  ).toHaveText('15.0%')
  historyStatus = 503
  quality = 'Good'
  ageMs = 20_000
  await expect(page.getByText('容器历史采样刷新失败')).toBeVisible({ timeout: 10_000 })
  await expect(cpu).toContainText('采样已过期')
  await expect(cpu).toContainText('180.0%')
  await expect(cpu.locator('.usage-card__value')).toHaveText('—')
  historyStatus = 403
  await expect(page.getByRole('dialog')).toHaveCount(0, { timeout: 10_000 })
  await expect(page.locator('.container-card')).toHaveCount(0)
})
