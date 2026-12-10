import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

const [path, option] = process.argv.slice(2)
if (!path) throw Error('Provide the pinned world-info.js and optional --write.')
const source = await readFile(path, 'utf8')
const sha256 = createHash('sha256').update(source).digest('hex')
assert.equal(sha256, '111c7f47945839e75b021e09bdbb112a54f0a9b7857d2b95435f573efc7cd9a5')
const begin = source.indexOf('class WorldInfoTimedEffects {')
const end = source.indexOf('\nexport function getWorldInfoSettings()', begin)
assert.ok(begin > 0 && end > begin)
const unchanged = source.slice(begin, end)
const sandbox = vm.createContext({ console: { debug() {}, log() {} }, input: null })
vm.runInContext(`let chat_metadata={};${unchanged}
globalThis.run=()=>{chat_metadata=structuredClone(input.initial??{});return input.steps.map(step=>{
 const entries=step.entries.map(row=>({uid:row.uid??0,world:row.world??'b0',hash:row.hash??'a'.repeat(64),sticky:0,cooldown:0,delay:0,...row}));
 const effects=new WorldInfoTimedEffects(Array(step.count).fill('message'),entries,step.dry??false);effects.checkTimedEffects();
 const facts=entries.map(entry=>({key:entry.world+'.'+entry.uid,sticky:effects.isEffectActive('sticky',entry),cooldown:effects.isEffectActive('cooldown',entry),delayed:effects.isEffectActive('delay',entry)}));
 effects.setTimedEffects(entries.filter(entry=>(step.selected??[]).includes(entry.world+'.'+entry.uid)));effects.cleanUp();
 return {facts,state:structuredClone(chat_metadata.timedWorldInfo)};
 });};`,sandbox,{timeout:1000})
// structuredClone is supplied explicitly; no application runtime or live chat is imported.
sandbox.structuredClone=structuredClone
const cases=[]
function add(row) { sandbox.input=structuredClone(row);cases.push({...row,expected:JSON.parse(JSON.stringify(vm.runInContext('run()',sandbox,{timeout:1000})))}) }
for(const sticky of [0,1,2,5])for(const cooldown of [0,1,3,6])for(const delay of [0,1,4]) {
 const entries=[{uid:0,sticky,cooldown,delay},{uid:1,hash:'b'.repeat(64),sticky:2,cooldown:1,delay:2}]
 add({steps:[0,1,2,3,4,5,6,7,8,9,10,11].map(count=>({count,entries,selected:count%3===1?['b0.0']:count%3===2?['b0.1']:[]}))})
}
for(const sticky of [1,2,5])for(const cooldown of [1,3,6])for(const counts of [[3,3,4,5,6],[3,2,1,4,10],[3,20,20,21,30]]) {
 const entries=[{sticky,cooldown}];add({steps:counts.map((count,index)=>({count,entries,selected:index===0?['b0.0']:[]}))})
}
for(const changed of ['missing','hash','off','other-key'])for(const count of [1,2,3,4,10]) {
 const original={uid:0,hash:'a'.repeat(64),sticky:3,cooldown:5}
 const replacement=changed==='missing'?[]:[{...original,...(changed==='hash'?{hash:'b'.repeat(64)}:changed==='off'?{sticky:0,cooldown:0}:{uid:1})}]
 add({steps:[{count:1,entries:[original],selected:['b0.0']},{count,entries:replacement,selected:replacement.length?['b0.'+replacement[0].uid]:[]},{count:11,entries:[original]}]})
}
for(const dry of [false,true])for(const count of [0,1,2,3,4,10]) {
 const entries=[{sticky:2,cooldown:3,delay:4}]
 add({steps:[{count:1,entries,selected:['b0.0']},{count,dry,entries,selected:['b0.0']},{count:count+1,entries}]})
}
for(const protectedEffect of [false,true])for(const count of [0,1,2,4,5,9]) {
 add({initial:{timedWorldInfo:{sticky:{'b9.9':{hash:'a'.repeat(64),start:2,end:4,protected:protectedEffect}},cooldown:{}}},steps:[{count,entries:[{sticky:2,cooldown:3}]}]})
}
const result={source:'7e8663cd9c184a550b37238218bdd32c6efc68e9',sha256,classUnchanged:true,cases}
const target=new URL('../../tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldTimed.upstream.json',import.meta.url)
if(option==='--write')await writeFile(target,JSON.stringify(result,null,2)+'\n')
else assert.deepEqual(JSON.parse(await readFile(target,'utf8')),result)
console.log(JSON.stringify({source:result.source,cases:cases.length,steps:cases.reduce((total,row)=>total+row.steps.length,0),classUnchanged:true,passed:true}))
