import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

// Offline QA only: execute the unchanged predicate block from the pinned source, never in the product.
const [sourcePath, option] = process.argv.slice(2)
if (!sourcePath) throw Error('Provide the pinned world-info.js file; --write regenerates the checked-in golden data.')
const root = new URL('../../', import.meta.url)
const keyword = JSON.parse(await readFile(new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldScan.upstream.json', root), 'utf8'))
const source = await readFile(sourcePath, 'utf8')
const sha256 = createHash('sha256').update(source).digest('hex')
assert.equal(sha256, keyword.sha256)
assert.equal(keyword.source, '7e8663cd9c184a550b37238218bdd32c6efc68e9')
const start = source.indexOf('            if (entry.disable == true) {')
const end = source.indexOf('            const isSticky =', start)
assert.ok(start > 0 && end > start)
const block = source.slice(start, end)
const role = '11111111-1111-4111-8111-111111111111', other = '22222222-2222-4222-8222-222222222222'
const tag = '33333333-3333-4333-8333-333333333333', otherTag = '44444444-4444-4444-8444-444444444444'
const cases = []
const sandbox = vm.createContext({})
const code = `(() => {let result='eligible';const globalScanData={trigger:input.mode};const this_chid=0;const context={tagMap:{role:input.currentTags}};const getCharaFilename=()=>input.characterId;const getTagKeyForEntity=()=> 'role';for(const entry of [input.entry]){function log(reason){result=reason;} ${block}}return result;})()`
for (const mode of ['normal', 'continue', 'impersonate', 'swipe', 'regenerate', 'quiet'])
  for (const triggers of [[], ['normal'], ['quiet', 'future']])
    for (const isExclude of [false, true])
      for (const names of [[], [role], [other]])
        for (const tags of [[], [tag], [otherTag]])
          for (const currentTags of [[], [tag]]) {
            const row = { characterId: role, mode, currentTags, entry: { disable: false, triggers, characterFilter: { isExclude, names, tags } } }
            sandbox.input = row
            const result = vm.runInContext(code, sandbox, { timeout: 1000 })
            row.expected = result === 'eligible' ? null : result === 'filtered out by character' ? 'character-filtered' : result === 'filtered out by tag' ? 'tag-filtered' : result.startsWith('skipped by generation') ? 'generation-filtered' : 'unexpected:' + result
            assert.ok(!row.expected?.startsWith('unexpected:'))
            cases.push(row)
          }
const result = { source: keyword.source, sha256, characterIds: [role, other], tagIds: [tag, otherTag], cases }
const target = new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldFilters.upstream.json', root)
if (option === '--write') await writeFile(target, JSON.stringify(result, null, 2) + '\n')
else assert.deepEqual(JSON.parse(await readFile(target, 'utf8')), result)
console.log(JSON.stringify({ source: keyword.source, sha256, cases: cases.length, unchangedUpstreamPredicates: true, passed: true }))
