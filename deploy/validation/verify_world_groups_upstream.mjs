import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

const [path, option] = process.argv.slice(2)
if (!path) throw Error('Provide the pinned world-info.js and optional --write.')
const root = new URL('../../', import.meta.url)
const reference = JSON.parse(await readFile(new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldScan.upstream.json', root), 'utf8'))
const source = await readFile(path, 'utf8')
assert.equal(createHash('sha256').update(source).digest('hex'), reference.sha256)
assert.equal(reference.source, '7e8663cd9c184a550b37238218bdd32c6efc68e9')
const start = source.indexOf('function filterGroupsByScoring('), end = source.indexOf('function convertAgnaiMemoryBook(', start)
assert.ok(start > 0 && end > start)
const buffer = source.match(/^class WorldInfoBuffer \{[\s\S]*?^\}/m)?.[0]
assert.ok(buffer)
const sandbox = vm.createContext({ console: { debug() {}, warn() {}, error() {} } })
vm.runInContext(`const MAX_SCAN_DEPTH=1000,DEFAULT_WEIGHT=100,sortFn=(a,b)=>b.order-a.order;const world_info_logic={AND_ANY:0,AND_ALL:3};let world_info_use_group_scoring=false;${source.slice(start,end)}\n${buffer}\nglobalThis.BufferType=WorldInfoBuffer`, sandbox)
const cases = [], scoring = []
function add(input) {
  sandbox.input = structuredClone(input)
  const expected = JSON.parse(JSON.stringify(vm.runInContext(`(()=>{world_info_use_group_scoring=input.scoring??false;let draws=0;
Math.random=()=>{if(draws>=input.samples.length)throw Error('random sequence exhausted');return input.samples[draws++];};
const newEntries=input.entries.map((entry,uid)=>({...entry,uid:entry.uid??uid}));const prior=new Map((input.prior??[]).map((group,index)=>[index,{group}]));
filterByInclusionGroups(newEntries,prior,{getScore:entry=>entry.score??0},1,{isEffectActive:(effect,entry)=>entry[effect]===true});
return {remaining:newEntries.map(entry=>entry.uid),draws};})()`,sandbox,{timeout:1000})))
  cases.push({...input,expected})
}
for(const scoring of [false,true]) for(const override of [false,true])
  for(const weights of [[100,100,100],[0,1,2],[1,2,3],[0.5,1.5,2]])
    for(const sample of [0,0.24999999999999997,0.25,0.5,0.9999999999999999])
      for(const useGroupScoring of [undefined,null,false,true])
        add({scoring,samples:[sample],entries:[
          {group:'g',groupWeight:weights[0],order:5,score:2,groupOverride:override,useGroupScoring},
          {group:'g',groupWeight:weights[1],order:8,score:1,groupOverride:override,useGroupScoring},
          {group:'g',groupWeight:weights[2],order:8,score:2,groupOverride:override,useGroupScoring},
          {order:99,score:0},
        ]})
for(const scoring of [false,true]) for(const a of [true,false,null]) for(const b of [true,false,null]) for(const c of [true,false,null])
  add({scoring,samples:[0.5],entries:[{group:'g',score:0,useGroupScoring:a},{group:'g',score:1,useGroupScoring:b},{group:'g',score:2,useGroupScoring:c}]})
for(const scoring of [false,true]) for(const sticky of [false,true])
  for(const prior of [[],['g'],['g, h']])
    add({scoring,prior,samples:[0.5],entries:[{group:'g',sticky,score:1},{group:'g',sticky,score:2},{group:'g',score:4},{group:'h',score:0}]})
add({samples:[0,0.99],entries:[{group:'2'},{group:'2'},{group:'1'},{group:'1'},{}]})
add({samples:[0.99],entries:[{group:' g'},{group:'g'},{group:'g'},{group:' g '}]})
add({samples:[],entries:[{group:'g, h',groupOverride:true,order:10},{group:'g',order:5},{group:'h',order:1}]})
// Overlapping removals deliberately differ from the pinned splice(-1,1) defect. Preserve its
// observed result and the explicitly reviewed idempotent result; do not rewrite the reference.
const differences=[]
for(const input of [
  {samples:[0.99,0.99],entries:[{group:'g, h'},{group:'g'},{group:'h'},{}],safe:[1,2,3]},
  {samples:[],entries:[{group:'g',sticky:true,cooldown:true,delay:true},{group:'g'},{},{}],safe:[2,3]},
]) { add(input); differences.push(cases.pop()) }
for(const logic of [0,1,2,3]) for(const primary of [[],['a'],['a','b']])
  for(const secondary of [[],['a'],['a','c']]) for(const found of [[],['a'],['a','b'],['a','b','c']]) {
    const input={logic,primary,secondary,found};sandbox.input=input
    const expected=vm.runInContext(`(()=>{const buffer=new BufferType([],{});buffer.get=()=>'';buffer.matchKeys=(_,key)=>input.found.includes(key);return buffer.getScore({key:input.primary,keysecondary:input.secondary,selectiveLogic:input.logic},1)})()`,sandbox,{timeout:1000})
    scoring.push({...input,expected})
  }
const result=JSON.parse(JSON.stringify({source:reference.source,sha256:reference.sha256,groupCases:cases,scoringCases:scoring,reviewedDifferences:differences}))
const target=new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldGroups.upstream.json',root)
if(option==='--write')await writeFile(target,JSON.stringify(result,null,2)+'\n')
else assert.deepEqual(JSON.parse(await readFile(target,'utf8')),result)
console.log(JSON.stringify({source:reference.source,groupCases:cases.length,scoringCases:scoring.length,reviewedDifferences:differences.length,unchangedFunctions:true,passed:true}))
