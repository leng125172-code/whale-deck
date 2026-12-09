import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

// QA only. Never loaded by the API, UI or scanner; the upstream source is not vendored here.
const [worldInfoPath, utilsPath, fixturePath = 'tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldScan.upstream.json'] = process.argv.slice(2)
if (!worldInfoPath || !utilsPath) throw Error('Provide the two pinned upstream source files and optional golden fixture path.')
const fixture = JSON.parse(await readFile(fixturePath, 'utf8'))
assert.equal(fixture.source, '7e8663cd9c184a550b37238218bdd32c6efc68e9')
const source = await readFile(worldInfoPath, 'utf8'), utils = await readFile(utilsPath, 'utf8')
assert.equal(createHash('sha256').update(source).digest('hex'), fixture.sha256)
assert.equal(createHash('sha256').update(utils).digest('hex'), fixture.utilsSha256)
const buffer = source.match(/^class WorldInfoBuffer \{[\s\S]*?^\}/m)?.[0]
const regex = source.match(/^export function parseRegexFromString\(input\) \{[\s\S]*?^\}/m)?.[0].replace('export ', '')
const escape = utils.match(/^export function escapeRegex\(string\) \{[\s\S]*?^\}/m)?.[0].replace('export ', '')
assert.ok(buffer && regex && escape)
const sandbox = vm.createContext({ console: { warn() {}, error() {}, debug() {} } })
vm.runInContext(`const MAX_SCAN_DEPTH=1000;let world_info_depth=2,world_info_case_sensitive=false,world_info_match_whole_words=false;const scan_state={INITIAL:1,MIN_ACTIVATIONS:3};${regex}\n${escape}\n${buffer}\nglobalThis.BufferType=WorldInfoBuffer`, sandbox, { timeout: 1000 })
for (const row of fixture.cases) {
  sandbox.input = row
  const actual = vm.runInContext('new BufferType([],{}).matchKeys(input.text,input.key,{caseSensitive:input.caseSensitive,matchWholeWords:input.wholeWords})', sandbox, { timeout: 1000 })
  assert.equal(actual, row.expected, JSON.stringify(row))
}
for (const row of fixture.buffers) {
  sandbox.input = row
  const actual = vm.runInContext(`(() => {world_info_depth=input.depth;const globals={personaDescription:'persona',characterDescription:'description',characterPersonality:'personality',characterDepthPrompt:'depth-prompt',scenario:'scenario',creatorNotes:'creator-notes'};const buffer=new BufferType(input.messages,globals);return buffer.matchKeys(buffer.get(input.options,scan_state.INITIAL),input.key,input.options)})()`, sandbox, { timeout: 1000 })
  assert.equal(actual, row.expected, JSON.stringify(row))
}
console.log(JSON.stringify({ source: fixture.source, keywordCases: fixture.cases.length, bufferCases: fixture.buffers.length, passed: true }))
