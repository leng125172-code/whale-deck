import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { join } from 'node:path'
const { chromium } = createRequire(new URL('../../../web/package.json', import.meta.url))('@playwright/test')

const ports = JSON.parse(process.argv[2])
const browser = await chromium.launch({ channel: 'chrome', headless: true })
try {
  for (const [name, port] of Object.entries(ports)) {
    assert.ok(['dotnet', 'node', 'python'].includes(name) && Number.isInteger(port))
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
      assert.deepEqual(await results.allTextContents(), ['11 箱', '5 件'])
      const input = page.getByLabel('零件总数')
      await input.fill('0')
      assert.equal(await input.evaluate(el => el.validity.valid), false)
      await input.fill('24')
      await page.getByRole('button', { name: '计算' }).click()
      await results.first().waitFor()
      assert.deepEqual(await results.allTextContents(), ['2 箱', '12 件'])
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
      assert.deepEqual(errors, [])
      await page.screenshot({ path: join(process.argv[3], name + '-' + width + '.png') })
      await page.close()
    }
    console.log(name, 'Chrome desktop and mobile PASS')
  }
} finally {
  await browser.close()
}
