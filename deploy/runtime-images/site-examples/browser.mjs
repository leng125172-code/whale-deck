import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { join } from 'node:path'
const { chromium } = createRequire(new URL('../../../web/package.json', import.meta.url))('@playwright/test')

const ports = JSON.parse(process.argv[2])
const capacity = Number(process.argv[4] ?? 12)
assert.ok([12, 25].includes(capacity))
const labels = { dotnet: '.NET / C#', node: 'Node / Vue', python: 'Python' }
assert.deepEqual(Object.keys(ports).sort(), Object.keys(labels).sort())
assert.equal(new Set(Object.values(ports)).size, 3)
const browser = await chromium.launch({ channel: 'chrome', headless: true })
try {
  for (const [name, port] of Object.entries(ports)) {
    assert.ok(Number.isInteger(port) && port >= 1 && port <= 65535)
    for (const width of [320, 1440]) {
      const origin = 'http://127.0.0.1:' + port
      const page = await browser.newPage({ viewport: { width, height: width === 320 ? 680 : 900 } })
      const errors = []
      page.on('pageerror', error => errors.push(error.message))
      await page.route('**/*', route => new URL(route.request().url()).origin === origin
        ? route.continue() : route.abort())
      await page.goto(origin)
      const results = page.locator('#summary strong')
      await results.first().waitFor()
      assert.equal(await page.locator('#runtime').innerText(), labels[name])
      assert.equal(await page.locator('#capacity').innerText(), '每箱最多装 ' + capacity + ' 件。')
      assert.deepEqual(await results.allTextContents(), capacity === 12 ? ['11 箱', '5 件'] : ['5 箱', '25 件'])
      const input = page.getByLabel('零件总数')
      await input.fill('0')
      assert.equal(await input.evaluate(el => el.validity.valid), false)
      const calculate = page.getByRole('button', { name: '计算' })
      for (const pieces of [24, 26, 999999]) {
        await input.fill(String(pieces))
        await results.first().waitFor({ state: 'detached' })
        const response = page.waitForResponse(item =>
          item.url() === origin + '/api/packing?pieces=' + pieces && item.request().method() === 'GET')
        await calculate.click()
        const actual = await response
        assert.equal(actual.status(), 200)
        const boxes = Math.ceil(pieces / capacity)
        const lastBox = pieces % capacity || capacity
        assert.deepEqual(await actual.json(), { runtime: labels[name], pieces, capacity, boxes, lastBox })
        await results.first().waitFor()
        assert.deepEqual(await results.allTextContents(), [boxes + ' 箱', lastBox + ' 件'])
      }
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
      assert.deepEqual(errors, [])
      await page.screenshot({ path: join(process.argv[3], name + '-' + width + '.png') })
      await page.close()
    }
    console.log(name, 'capacity', capacity, 'Chrome desktop and mobile PASS')
  }
} finally {
  await browser.close()
}
