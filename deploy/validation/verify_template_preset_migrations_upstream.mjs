import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'
import process from 'node:process'
import console from 'node:console'

const [powerPath, instructPath, fixturePath, mode] = process.argv.slice(2)
assert.ok(powerPath && instructPath && fixturePath)
assert.ok(mode === undefined || mode === '--write')
const power = await readFile(powerPath, 'utf8'), instruct = await readFile(instructPath, 'utf8')
const hash = text => createHash('sha256').update(text).digest('hex')
assert.equal(hash(power), 'bb62dd0116183cdc2a06a0cf98dd18496da1619c48254053bcf2c69ef97bcb7f')
assert.equal(hash(instruct), 'f54feef66a7b9e5b62878ab0189aefa60f8f8e178d2faa338501b4bb3228baae')
const contextFunction = power.match(/^    function autoFixStoryString\(contextSettings\) \{[\s\S]*?^    \}/m)?.[0]
const instructFunction = instruct.match(/^function migrateInstructModeSettings\(settings\) \{[\s\S]*?^\}/m)?.[0]
const names = instruct.match(/^export const names_behavior_types = \{[\s\S]*?^\};/m)?.[0].replace(/^export /, '')
assert.ok(contextFunction && instructFunction && names)
function expected(kind, input) {
  const box = vm.createContext({ input: globalThis.structuredClone(input), console: { warn() {} } })
  return JSON.parse(JSON.stringify(vm.runInContext(`${names}\n${contextFunction}\n${instructFunction}\n` +
    (kind === 'context' ? 'autoFixStoryString(input); input' : 'migrateInstructModeSettings(input); input'), box, { timeout: 1000 })))
}
if (mode === '--write') {
  const cases = []
  for (const story of ['', 'literal', 'HEAD {{description}}TAIL', '{{trim}}', '{{anchorBefore}}x{{anchorAfter}}', '{{#if system}}{{system}}{{/if}}'])
    for (const position of [undefined, 0, 1, 2]) for (const role of [0, 1, 2]) {
      const input = { name: 'Context', story_string: story, story_string_role: role, vendor: { preserved: [true, 42, '私有'] } }
      if (position !== undefined) input.story_string_position = position
      cases.push({ kind: 'context', input, expected: expected('context', input) })
    }
  for (const legacyNames of [undefined, false, true, null]) for (const force of [undefined, false, true])
    for (const separator of [undefined, null, '', 'S\n']) {
      const input = { name: 'Instruct', input_sequence: 'I', output_sequence: 'O', output_suffix: 'old',
        names_behavior: 'always', system_sequence_prefix: 'removed', vendor: { preserved: [1, 2] } }
      if (legacyNames !== undefined) input.names = legacyNames
      if (force !== undefined) input.names_force_groups = force
      if (separator !== undefined) input.separator_sequence = separator
      cases.push({ kind: 'instruct', input, expected: expected('instruct', input) })
    }
  await writeFile(fixturePath, JSON.stringify({ commit: '7e8663cd9c184a550b37238218bdd32c6efc68e9', cases }, null, 2) + '\n', { flag: 'wx' })
}
const fixture = JSON.parse(await readFile(fixturePath, 'utf8'))
for (const row of fixture.cases) assert.deepEqual(expected(row.kind, row.input), row.expected)
console.log(JSON.stringify({ cases: fixture.cases.length, sha256: hash(await readFile(fixturePath)) }))
