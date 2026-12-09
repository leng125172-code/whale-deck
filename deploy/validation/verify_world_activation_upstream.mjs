import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

const [path, utilsPath, option] = process.argv.slice(2)
if (!path || !utilsPath) throw Error('Provide pinned world-info.js, utils.js and optional --write.')
const root = new URL('../../', import.meta.url)
const reference = JSON.parse(await readFile(new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldScan.upstream.json', root), 'utf8'))
const source = await readFile(path, 'utf8'), utils = await readFile(utilsPath, 'utf8')
assert.equal(createHash('sha256').update(source).digest('hex'), reference.sha256)
assert.equal(createHash('sha256').update(utils).digest('hex'), reference.utilsSha256)
const buffer = source.match(/^class WorldInfoBuffer \{[\s\S]*?^\}/m)?.[0]
const regex = source.match(/^export function parseRegexFromString\(input\) \{[\s\S]*?^\}/m)?.[0].replace('export ', '')
const escape = utils.match(/^export function escapeRegex\(string\) \{[\s\S]*?^\}/m)?.[0].replace('export ', '')
const cut = (start, end) => { const a = source.indexOf(start), b = source.indexOf(end, a); assert.ok(a > 0 && b > a); return source.slice(a,b) }
const decorators = cut('function parseDecorators(content)', '/**\n * Performs a scan on the chat')
const groups = cut('function filterGroupsByScoring(', 'function convertAgnaiMemoryBook(')
const loop = cut('export async function checkWorldInfo(', "    console.debug('[WI] --- BUILDING PROMPT ---');").replace('export ', '')
assert.ok(buffer && regex && escape)
const sandbox = vm.createContext({ console: { debug() {}, warn() {}, error() {} }, toastr: { warning() {} } })
const globals = `const MAX_SCAN_DEPTH=1000,DEFAULT_WEIGHT=100,KNOWN_DECORATORS=['@@activate','@@dont_activate'];
const scan_state={NONE:0,INITIAL:1,RECURSION:2,MIN_ACTIVATIONS:3},world_info_logic={AND_ANY:0,NOT_ALL:1,NOT_ANY:2,AND_ALL:3};
const sortFn=(a,b)=>b.order-a.order,world_info_overflow_alert=false;let input,passes,draws;
let world_info_depth,world_info_case_sensitive=false,world_info_match_whole_words=false,world_info_use_group_scoring;
let world_info_budget,world_info_budget_cap,world_info_recursive,world_info_max_recursion_steps,world_info_min_activations,world_info_min_activations_depth_max;
const getContext=()=>({extensionPrompts:{},tagMap:{}}),getCharaFilename=()=>'',getTagKeyForEntity=()=>null;const this_chid=0;
const defaultGlobalScanData={},getTokenCountAsync=async text=>text.length;
const substituteParams=text=>Object.hasOwn(input.expansions??{},text)?input.expansions[text]:text;
class WorldInfoTimedEffects {checkTimedEffects(){} isEffectActive(effect,entry){return entry.effects?.[effect]===true;}}
const event_types={WORLDINFO_SCAN_DONE:'scan'};const eventSource={emit:async (_,args)=>{
if(passes.length>=256)throw Error('Reference pass guard');
passes.push({current:args.state.current,next:args.state.next,depth:world_info_depth+globalBufferDepthSkew,level:args.recursionDelay.currentLevel,
selected:[...args.activated.entries.values()].map(entry=>({uid:entry.uid,content:entry.content})),successful:args.new.successful.map(entry=>({uid:entry.uid,content:entry.content})),draws,overflow:args.budget.overflowed});}};
let globalBufferDepthSkew=0;
const getSortedEntries=async()=>input.entries.map((row,uid)=>{const [decorators,content]=parseDecorators(row.content??'');return {
uid,world:'b0',key:[],keysecondary:[],order:100,selectiveLogic:0,selective:true,...row,decorators,content};}).sort(sortFn);
${regex}\n${escape}\n${buffer}\n${decorators}\n${groups}
// Observe the real buffer's depth without replacing its state or return values.
const actualAdvance=WorldInfoBuffer.prototype.advanceScan;WorldInfoBuffer.prototype.advanceScan=function(){globalBufferDepthSkew++;return actualAdvance.call(this)};
${loop}
return {selected:[...allActivatedEntries.values()].map(entry=>({uid:entry.uid,content:entry.content})),overflow:token_budget_overflowed,budget,draws,passes,minimumSatisfied:allActivatedEntries.size>=world_info_min_activations};}
globalThis.run=async row=>{input=row;passes=[];draws=0;globalBufferDepthSkew=0;
world_info_depth=row.depth??2;world_info_use_group_scoring=row.scoring??false;world_info_budget=row.percent??100;world_info_budget_cap=row.cap??0;
world_info_recursive=row.recursive??false;world_info_max_recursion_steps=row.maxSteps??0;world_info_min_activations=row.minimum??0;world_info_min_activations_depth_max=row.depthMaximum??0;
Math.random=()=>{if(draws>=(row.samples??[]).length)throw Error('Random sequence exhausted');return row.samples[draws++];};
return checkWorldInfo(row.messages,row.context??1000,false,{trigger:'normal'});};`
vm.runInContext(globals,sandbox,{timeout:1000})
const cases=[]
async function add(row) {
  assert.ok(row.entries.length>0)
  sandbox.row=structuredClone(row)
  const expected=JSON.parse(JSON.stringify(await vm.runInContext('run(row)',sandbox,{timeout:1000})))
  cases.push({...row,expected})
}
for(const recursive of [false,true])for(const maxSteps of [0,1,2,4])for(const preventRecursion of [false,true])
for(const excludeRecursion of [false,true])for(const delayUntilRecursion of [0,true,2])
 await add({recursive,maxSteps,depth:1,messages:['seed'],entries:[{key:['seed'],content:'one',preventRecursion},{key:['one'],content:'two',delayUntilRecursion},{key:['two'],content:'three',excludeRecursion},{key:['three'],content:'done'}]})
for(const minimum of [0,1,2,4])for(const depth of [0,1,2])for(const depthMaximum of [0,1,2])for(const recursive of [false,true])
for(const preventRecursion of [false,true])for(const messages of [['tail','seed'],[''],[' ','seed']])
 await add({minimum,depth,depthMaximum,recursive,messages,entries:[{key:['seed'],content:'one',preventRecursion},{key:['one'],content:'two'},{key:['tail'],content:'other'}]})
for(const recursive of [false,true])for(const levels of [[true],[2],[2,4],[1,3,2]])for(const constant of [false,true])
 await add({recursive,depth:1,messages:['seed'],entries:[{constant,key:['missing'],content:'one'},...levels.map(delayUntilRecursion=>({constant:true,content:'delayed',delayUntilRecursion}))]})
for(const recursive of [false,true])for(const cap of [1,4,8])for(const ignoreBudget of [false,true])
 await add({recursive,depth:1,cap,messages:['seed'],entries:[{key:['seed'],content:'one'},{key:['one'],content:'two',ignoreBudget},{constant:true,content:'d',delayUntilRecursion:2},{constant:true,content:'e',delayUntilRecursion:3}]})
for(const content of ['@@activate\nbody','@@dont_activate\nbody','@@unknown\n@@@activate\nbody','@@@activate\nbody','@@activate','@@activate extra\nbody','@@dont_activate\n@@activate\nbody'])
 await add({depth:1,messages:['nothing'],entries:[{key:['missing'],content},{constant:true,content:'tail'}]})
for(const messages of [[''],['','seed',''],[' ','seed'],['seed','']])for(const depth of [0,1,2,3])
 await add({depth,recursive:true,messages,entries:[{key:['seed'],content:'one'},{key:['one'],content:'two'},{key:[' '],content:'whitespace'},{key:['one'],content:'no-depth',scanDepth:0}]})
await add({recursive:true,depth:1,scoring:true,messages:['旅人'],expansions:{'{{char}}':'旅人'},samples:[],entries:[{group:'g',key:['{{char}}'],content:'macro'},{group:'g',key:['旅人'],content:'literal'}]})
await add({recursive:true,depth:1,messages:['seed'],samples:[0.5],entries:[{key:['seed'],content:'one',useProbability:true,probability:0},{key:['one'],content:'must-not-activate'}]})
const result=JSON.parse(JSON.stringify({source:reference.source,sha256:reference.sha256,utilsSha256:reference.utilsSha256,tokenizer:'fixed-utf16-length',timedEffects:'supplied-facts',extensions:'none',cases}))
const target=new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldActivation.upstream.json',root)
if(option==='--write')await writeFile(target,JSON.stringify(result,null,2)+'\n')
else assert.deepEqual(JSON.parse(await readFile(target,'utf8')),result)
console.log(JSON.stringify({source:reference.source,cases:cases.length,unchangedScanLoop:true,passed:true}))
