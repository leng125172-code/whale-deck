import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

// Offline differential QA. Original lore loaders and sorter execute unchanged; no product Node path.
const [sourcePath, option] = process.argv.slice(2)
if (!sourcePath) throw Error('Provide the pinned world-info.js; --write regenerates golden results.')
const root = new URL('../../', import.meta.url)
const reference = JSON.parse(await readFile(new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldScan.upstream.json', root), 'utf8'))
const source = await readFile(sourcePath, 'utf8')
assert.equal(createHash('sha256').update(source).digest('hex'), reference.sha256)
assert.equal(reference.source, '7e8663cd9c184a550b37238218bdd32c6efc68e9')
const start = source.indexOf('async function getCharacterLore() {')
const end = source.indexOf('/**\n * Performs a scan on the chat', start)
assert.ok(start > 0 && end > start)
const declarations = source.slice(start, end).replace('export async function getSortedEntries()', 'async function getSortedEntries()')
const strategies = source.slice(source.indexOf('export const world_info_insertion_strategy ='), source.indexOf('export const world_info_logic =')).replace('export const', 'const')
const sort = source.split('\n').find(line => line.startsWith('const sortFn ='))
const decorators = source.split('\n').find(line => line.startsWith('const KNOWN_DECORATORS ='))
const books = Object.fromEntries(Array.from({ length: 6 }, (_, index) => ['b' + index, { entries: {
  2: { uid: 2, order: index % 2 ? 700 : 500, content: 'plain source entry' },
  1: { uid: 1, order: 100, content: 'plain source entry' },
  0: { uid: 0, order: 100, content: 'plain source entry' },
} }]))
const sandbox = vm.createContext({ structuredClone, console: { debug() {}, error() {} }, books })
vm.runInContext(`${strategies}\n${sort}\n${decorators}\nconst eventSource={emit:async()=>{}}; const event_types={WORLDINFO_ENTRIES_LOADED:'loaded'}; const getStringHash=()=>0; const loadWorldInfo=async name=>books[name]; const getCharaFilename=()=> 'role'; const this_chid=0; const METADATA_KEY='world'; let characters,selected_world_info,power_user,world_info,chat_metadata,world_info_character_strategy;\n${declarations}`, sandbox, { timeout: 1000 })
const cases = []
for (const [strategy, value] of [['evenly', 0], ['character-first', 1], ['global-first', 2]])
  for (const globals of [[], ['b0'], ['b1'], ['b0', 'b1'], ['b1', 'b0'], ['b2'], ['b3'], ['b1', 'b2', 'b3']])
    for (const chat of [null, 'b0', 'b2', 'b4'])
      for (const persona of [null, 'b0', 'b3', 'b4', 'b5']) {
        const input = { strategy, global: globals, characterPrimary: 'b2', characterBooks: ['b3', 'b2'], chat, persona }
        sandbox.input = { ...input, value }
        vm.runInContext(`characters=[{name:'role',data:{extensions:{world:input.characterPrimary}}}]; selected_world_info=input.global; power_user={persona_description_lorebook:input.persona}; world_info={charLore:[{name:'role',extraBooks:input.characterBooks}]}; chat_metadata={world:input.chat}; world_info_character_strategy=input.value;`, sandbox)
        const output = await vm.runInContext('getSortedEntries()', sandbox, { timeout: 1000 })
        const expected = JSON.parse(JSON.stringify(output.map(entry => ({ book: entry.world, uid: entry.uid,
          scope: globals.includes(entry.world) ? 'global' : chat === entry.world ? 'chat' : persona === entry.world ? 'persona' : 'character' }))))
        assert.equal(new Set(expected.map(row => row.book + ':' + row.uid)).size, expected.length)
        cases.push({ ...input, expected })
      }
const result = { source: reference.source, sha256: reference.sha256, books, cases }
const target = new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldSourceOrder.upstream.json', root)
if (option === '--write') await writeFile(target, JSON.stringify(result, null, 2) + '\n')
else assert.deepEqual(JSON.parse(await readFile(target, 'utf8')), result)
console.log(JSON.stringify({ source: reference.source, sha256: reference.sha256, unchangedLoreLoadersAndSorter: true, cases: cases.length, passed: true }))
