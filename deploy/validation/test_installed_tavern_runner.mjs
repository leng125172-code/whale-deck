import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdtemp, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test from 'node:test'

test('generated runner rejects owner-block bindings referenced by later peer checks', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'wd-runner-scope-'))
  const verifier = fileURLToPath(new URL('./verify_installed_tavern_runner.mjs', import.meta.url))
  try {
    const file = join(directory, 'browser.mjs')
    await writeFile(file, "import assert from 'node:assert/strict'\nif (true) { const regexPaths = ['own']; }\nassert.equal(regexPaths.length, 1)\n")
    let result = spawnSync(process.execPath, [verifier, file], { encoding: 'utf8' })
    assert.notEqual(result.status, 0)
    assert.match(result.stdout + result.stderr, /regexPaths.*not defined|not defined.*regexPaths/)
    await writeFile(file, "import assert from 'node:assert/strict'\nlet regexPaths = [];\nif (true) { regexPaths = ['own']; }\nassert.equal(regexPaths.length, 1)\n")
    result = spawnSync(process.execPath, [verifier, file], { encoding: 'utf8' })
    assert.equal(result.status, 0, result.stdout + result.stderr)
    await writeFile(file, 'const =')
    result = spawnSync(process.execPath, [verifier, file], { encoding: 'utf8' })
    assert.notEqual(result.status, 0)
    assert.match(result.stderr, /SyntaxError/)
  } finally { await rm(directory, { recursive: true, force: true }) }
})
