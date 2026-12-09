import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

// Offline component QA: matched, source-ordered candidates without inclusion groups.
// Fixed UTF-16 length token counts isolate probability/budget rules from model-tokenizer differences.
const [sourcePath, option] = process.argv.slice(2)
if (!sourcePath) throw Error('Provide pinned world-info.js; --write regenerates the checked-in goldens.')
const root = new URL('../../', import.meta.url)
const reference = JSON.parse(await readFile(new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldScan.upstream.json', root), 'utf8'))
const source = await readFile(sourcePath, 'utf8')
assert.equal(createHash('sha256').update(source).digest('hex'), reference.sha256)
assert.equal(reference.source, '7e8663cd9c184a550b37238218bdd32c6efc68e9')
const cut = (start, end) => {
  const a = source.indexOf(start), b = source.indexOf(end, a)
  assert.ok(a > 0 && b > a); return source.slice(a, b)
}
const budget = cut('    let budget = Math.round(world_info_budget', "    console.debug(`[WI] Context size:")
const prior = cut('            if (failedProbabilityChecks.has(entry)', '            if (entry.disable == true)')
const select = cut('        let newEntries;\n', '        const successfulNewEntries =')
const successful = cut('        const successfulNewEntries =', '        console.debug(`[WI] --- LOOP #')
const groups = cut('function filterGroupsByScoring(', 'function convertAgnaiMemoryBook(')
const sandbox = vm.createContext({ console: { debug() {}, warn() {} }, toastr: { warning() {} } })
vm.runInContext(`const DEFAULT_WEIGHT=100;const sortFn=(a,b)=>b.order-a.order;const world_info_use_group_scoring=false;${groups}`, sandbox)
const code = `(async()=>{const world_info_budget=input.percent,world_info_budget_cap=input.cap,maxContext=input.context;const world_info_overflow_alert=false;
${budget}
let token_budget_overflowed=false;const allActivatedEntries=new Map(),failedProbabilityChecks=new Set();let draws=0;
Math.random=()=>{if(draws>=input.samples.length)throw Error('fixture random sequence exhausted');return input.samples[draws++];};
const sortedEntries=input.entries.map((entry,index)=>({...entry,uid:entry.uid??index,world:entry.world??'b0',order:100}));
const timedEffects={isEffectActive:(effect,entry)=>effect==='sticky'&&entry.sticky===true};
const getTokenCountAsync=async text=>text.length,substituteParams=text=>Object.hasOwn(input.expansions??{},text)?input.expansions[text]:text;const buffer={},scanState=1;const passes=[];
for(const pass of input.passes){const allActivatedText=pass.previous;const activatedNow=new Set();for(const index of pass.candidates){const entry=sortedEntries[index];${prior}activatedNow.add(entry);}
${select}
${successful}
passes.push({selected:[...allActivatedEntries.values()].map(entry=>({book:entry.world,uid:entry.uid,content:entry.content})),successful:successfulNewEntries.map(entry=>({book:entry.world,uid:entry.uid,content:entry.content})),failed:[...failedProbabilityChecks].map(entry=>({book:entry.world,uid:entry.uid})),overflowed:token_budget_overflowed,draws});}
return {budget,passes};})()`
const cases = []
async function add(input) {
  assert.ok(input.entries.every(entry => !entry.group && !entry.content.includes('{{')))
  sandbox.input = structuredClone(input)
  const expected = JSON.parse(JSON.stringify(await vm.runInContext(code, sandbox, { timeout: 1000 })))
  cases.push({ ...input, expected })
}
for (const probability of [0, 25, 50, 99.5, 100])
  for (const sample of [0, 0.24999999999999997, 0.25, 0.5, 0.9999999999999999])
    for (const sticky of [false, true])
      for (const useProbability of [false, true])
        await add({ context: 1000, percent: 100, cap: 0, samples: [sample], entries: [
          { content: 'plain', useProbability, probability, sticky }, { content: 'tail', useProbability: false },
        ], passes: [{ previous: '', candidates: [0, 1] }] })
for (const percent of [0, 0.5, 1, 25, 50, 100])
  for (const context of [1, 10, 100])
    for (const cap of [0, 1, 6, 1000])
      for (const bypass of [[false,false,false], [false,true,false], [false,false,true], [true,false,true], [true,true,true]])
        for (const previous of ['', 'r'])
          await add({ context, percent, cap, samples: [], entries: [
            { content: 'a', ignoreBudget: bypass[0] }, { content: 'bc', ignoreBudget: bypass[1] }, { content: '🦊', ignoreBudget: bypass[2] },
          ], passes: [{ previous, candidates: [0, 1, 2] }] })
await add({ context: 100, percent: 100, cap: 0, samples: [0.75, 0.1], entries: [
  { content: 'failed', useProbability: true, probability: 50, world: 'b0', uid: 0 },
  { content: 'selected', world: 'b1', uid: 0 }, { content: 'later', useProbability: true, probability: 25, world: 'b0', uid: 1 },
], passes: [{ previous: '', candidates: [0, 1] }, { previous: 'selected\n', candidates: [0, 1, 2] }] })
await add({ context: 10, percent: 100, cap: 0, samples: [], entries: [
  { content: '123456789' }, { content: 'bypass', ignoreBudget: true }, { content: 'later', ignoreBudget: true },
], passes: [{ previous: '', candidates: [0, 1] }, { previous: '123456789\nbypass\n', candidates: [0, 2] }] })
await add({ context: 100, percent: 100, cap: 5, samples: [], entries: [
  { content: 'normal' }, { content: 's', sticky: true, useProbability: true, probability: 0 }, { content: 'bypass', ignoreBudget: true },
], passes: [{ previous: '', candidates: [0, 1, 2] }] })
for (const percent of [50, 49.99999999999999])
  await add({ context: 3, percent, cap: 0, samples: [], entries: [], passes: [{ previous: '', candidates: [] }] })
await add({ context: 1, percent: 100, cap: 0, samples: [], entries: [{content:'raw'}],
  expansions: {raw:'expanded',expanded:'changed-again'}, passes:[{previous:'',candidates:[0]},{previous:'',candidates:[0]}] })
const result = { source: reference.source, sha256: reference.sha256, tokenizer: 'fixed-utf16-length', groups: 'none', cases }
const target = new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldSelection.upstream.json', root)
if (option === '--write') await writeFile(target, JSON.stringify(result, null, 2) + '\n')
else assert.deepEqual(JSON.parse(await readFile(target, 'utf8')), result)
console.log(JSON.stringify({ source: reference.source, sha256: reference.sha256, cases: cases.length, unchangedSelectionBlock: true, passed: true }))
