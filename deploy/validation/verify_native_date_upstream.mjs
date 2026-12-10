import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'

const [path, mode] = process.argv.slice(2)
assert.ok(path && (!mode || mode === '--write'), 'Provide fixture JSON and optional --write.')
const fixture = JSON.parse(await readFile(path, 'utf8'))
assert.equal(process.version, fixture.node, 'Run the exact pinned Node reference.')
assert.equal(process.versions.v8, fixture.v8)
assert.equal(process.config.variables.v8_enable_pointer_compression, fixture.pointerCompression)
const originalZone = process.env.TZ
let count = 0
try {
  for (const group of fixture.groups) {
    process.env.TZ = group.timeZoneId
    for (const row of group.cases) {
      const parsed = Date.parse(row.input)
      const result = Number.isNaN(parsed) ? null : parsed
      if (mode === '--write') row.milliseconds = result
      else assert.equal(result, row.milliseconds, `${group.timeZoneId}/${JSON.stringify(row.input)}`)
      count++
    }
  }
} finally {
  if (originalZone === undefined) delete process.env.TZ
  else process.env.TZ = originalZone
}
if (mode === '--write') await writeFile(path, JSON.stringify(fixture, null, 2) + '\n')
console.log(JSON.stringify({ node: process.version, v8: process.versions.v8, groups: fixture.groups.length, cases: count, passed: true }))
