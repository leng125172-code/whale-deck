import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

const [worldPath, scriptPath, macrosPath, constantsPath, option] = process.argv.slice(2)
if (!constantsPath) throw Error('Provide fixed world-info.js, script.js, macros.js, constants.js and optional --write.')
const root = new URL('../../', import.meta.url)
const scan = JSON.parse(await readFile(new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldScan.upstream.json',root),'utf8'))
const identity = JSON.parse(await readFile(new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernIdentityMacros.upstream.json',root),'utf8'))
const [world,script,macros,constants] = await Promise.all([worldPath,scriptPath,macrosPath,constantsPath].map(p=>readFile(p,'utf8')))
const sha = text => createHash('sha256').update(text).digest('hex')
assert.equal(scan.source,identity.source);assert.equal(sha(world),scan.sha256);assert.equal(sha(script),identity.scriptSha256);assert.equal(sha(macros),identity.macrosSha256)
assert.equal(sha(constants),'953a09a8cea181f6d82e2aafbb021e7bc3649a41a144d0e798d8e19b99cf4066')
const cut=(source,start,end)=>{const a=source.indexOf(start),b=source.indexOf(end,a);assert.ok(a>=0&&b>a);return source.slice(a,b)}
const extract=(source,name)=>{const text=source.match(new RegExp('^(?:export )?(?:async )?function '+name+'\\([^\\n]*\\) \\{[\\s\\S]*?^\\}','m'))?.[0];assert.ok(text,name);return text.replace('export ','')}
const positions=cut(world,'export const world_info_position =','/**\n * The cache').replaceAll('export ','')
const ids=constants.match(/^export const inject_ids = \{[\s\S]*?^\};/m)?.[0].replace('export ','');assert.ok(ids)
const placement=cut(world,'    const WIBeforeEntries = [];','    timedEffects.setTimedEffects(')
const outletLine=macros.split('\n').find(line=>line.includes('regex: /{{outlet::'))?.trim().replace(/,$/,'');assert.ok(outletLine)
const sandbox=vm.createContext({console:{debug(){},warn(){}},input:null})
vm.runInContext(`const DEFAULT_DEPTH=4;${positions}\n${ids}\nconst extension_prompt_roles={SYSTEM:0,USER:1,ASSISTANT:2};
const sortFn=(a,b)=>b.order-a.order,regex_placement={WORLD_INFO:'world-info'},NOTE_MODULE_NAME='note';const metadata_keys={position:'position',depth:'depth',role:'role'};
const chat_metadata={position:0,depth:0,role:0},extension_settings={note:{allowWIScan:false}};
let extension_prompts={},name1='人类',name2='角色',power_user={context:{example_separator:''},collapse_newlines:false},main_api='openai';
const extension_prompt_types={NONE:-1,IN_PROMPT:0,IN_CHAT:1,BEFORE_PROMPT:2};const MAX_INJECTION_DEPTH=10000;
${extract(script,'getExtensionPromptMaxDepth')}\n${extract(script,'getExtensionPrompt')}\n${extract(script,'setExtensionPrompt')}\n${extract(script,'doChatInject')}
${extract(script,'parseMesExamples')}\n${extract(script,'baseChatReplace')}\n${extract(macros,'getOutletPrompt')}
const outletMacro=${outletLine};const substituteParams=text=>input.decorate?' \\n'+text+'  ':Object.hasOwn(input.substitutions??{},text)?input.substitutions[text]:text;
const system_message_types={NARRATOR:'narrator'};
globalThis.layout=()=>{const allActivatedEntries=new Map(input.entries.map((row,uid)=>['b0.'+uid,{uid,world:'b0',order:100,position:0,depth:4,role:0,...row}]));
const calls=[];const getRegexedString=(content,placement,settings)=>{calls.push({content,placement,...settings});return Object.hasOwn(input.transforms??{},content)?input.transforms[content]:content};
const shouldWIAddPrompt=input.noteEnabled??true;const context={extensionPrompts:{note:{value:input.note??'old'}},setExtensionPrompt:(_,value)=>{context.extensionPrompts.note.value=value;}};
${placement}
return {before:worldInfoBefore,after:worldInfoAfter,examples:EMEntries,noteBefore:ANTopEntries,noteAfter:ANBottomEntries,depths:WIDepthEntries,outlets:WIOutletEntries,note:context.extensionPrompts.note.value,calls};};
globalThis.history=async()=>{extension_prompts={};for(const group of input.depths)setExtensionPrompt(inject_ids.CUSTOM_WI_DEPTH_ROLE(group.depth,group.role),group.entries.join('\\n'),extension_prompt_types.IN_CHAT,group.depth,false,group.role);
const messages=input.messages.map((row,index)=>({name:row.name,is_user:row.role==='user',mes:row.content,original:index,extra:{type:row.role==='system'?'narrator':null}}));
await doChatInject(messages,input.continue??false);return messages.map(row=>({content:row.mes,name:row.name,role:row.extra.type==='narrator'?'system':row.is_user?'user':'assistant',original:row.original??null}));};
globalThis.examples=()=>{power_user.context.example_separator=input.separator??'';main_api=input.chatCompletion?'openai':'textgenerationwebui';
const result=parseMesExamples(baseChatReplace(input.base),input.instruct);for(const row of input.insertions){if(!row.content.length)continue;const blocks=parseMesExamples(baseChatReplace(row.content),input.instruct);if(row.before)result.unshift(...blocks);else result.push(...blocks);}return result;};
globalThis.outlets=()=>{extension_prompts=Object.fromEntries(Object.entries(input.outlets).map(([key,values])=>[inject_ids.CUSTOM_WI_OUTLET(key),{value:values.join('\\n')} ]));return input.text.replace(outletMacro.regex,outletMacro.replace);};`,sandbox,{timeout:1000})
const layoutCases=[],historyCases=[],exampleCases=[],outletCases=[],reviewedDifferences=[]
function run(name,row){sandbox.input=structuredClone(row);return vm.runInContext(name+'()',sandbox,{timeout:1000})}
function addLayout(row){layoutCases.push({...row,expected:JSON.parse(JSON.stringify(run('layout',row)))})}
for(const position of [0,1,2,3,4,5,6,7])for(const role of [0,1,2])for(const order of [[5,1,5],[1,5,3],[0,0,0]])
for(const noteEnabled of [false,true])for(const note of ['old','\nold\n',''])
 addLayout({noteEnabled,note,entries:order.map((order,index)=>({content:[' a ','b','c\n'][index],position,role,depth:[1,2,1][index],order,outletName:index===1?'Other':'slot'}))})
for(const position of [0,1,2,3,4,5,6,7])addLayout({entries:[{position,content:'a',outletName:'slot'},{position,content:'drop',outletName:'slot'},{position,content:'b',outletName:'slot'}],transforms:{drop:''}})
addLayout({entries:[{position:4,role:2,depth:0,order:3,content:'assistant'},{position:4,role:0,depth:0,order:2,content:'system'},{position:4,role:1,depth:4,order:1,content:'user'},{position:4,role:2,depth:0,order:0,content:'last'}]})
addLayout({entries:[{position:7,outletName:'',content:'missing'},{position:7,content:'absent'},{position:7,outletName:'  slot  ',content:'space'},{position:7,outletName:'constructor',content:'ordinary'}]})
{const row={entries:[{position:7,outletName:'__proto__',order:9,content:'high'},{position:7,outletName:'__proto__',order:1,content:'low'}]};reviewedDifferences.push({...row,expected:JSON.parse(JSON.stringify(run('layout',row))),safeOutletName:'__proto__',safeContents:['high','low']})}
for(const depth of [0,1,2,5])for(const count of [0,1,3])for(const continued of [false,true])for(const content of ['body',' \n X\n',' \t '])for(const decorate of [false,true]) {
 const row={continue:continued,decorate,messages:Array.from({length:count},(_,index)=>({role:index%2?'assistant':'user',content:'history-'+index,name:index%2?'saved-role':'saved-user'})),depths:[0,1,2].map(role=>({depth,role,entries:[content,String(role)]}))};historyCases.push({...row,expected:JSON.parse(JSON.stringify(await run('history',row)))})
}
for(const chatCompletion of [false,true])for(const instruct of [false,true])for(const separator of ['','###','{{sep}}'])for(const content of ['plain','<START>\nA<START>\nB','<start>\nA','\n','<START>','A\r\nB']) {
 const row={chatCompletion,instruct,separator,substitutions:{'{{sep}}':'SEP'},base:'<START>\nbase1<START>\nbase2',insertions:[{before:true,content},{before:true,content:'second'},{before:false,content:'tail'}]};exampleCases.push({...row,expected:JSON.parse(JSON.stringify(run('examples',row)))})
}
const slots={slot:['alpha','beta'],Case:['UP'],case:['lower'],recursive:['{{outlet::slot}}'],__proto__:null}
delete slots.__proto__;Object.defineProperty(slots,'__proto__',{value:['safe'],enumerable:true})
for(const text of ['pre {{outlet:: slot }} post','{{OUTLET::Case}}/{{outlet::case}}','{{outlet::missing}}','{{outlet::}}','{{outlet:: }}','{{outlet::recursive}}','{{outlet::a\nb}}','{{outlet::bad\n{{outlet::slot}}','{{outlet::slot}} {{outlet::slot}}','{{outlet::slot}} {{char}}','{{outlet::\ufeffslot\u3000}}','{{outlet::__proto__}}','{{outlet::x\rslot}}','{{outlet::x\u2028slot}}','{{outlet::x\u2029slot}}']) {
 const row={outlets:slots,text};outletCases.push({...row,expected:run('outlets',row)})
}
const result=JSON.parse(JSON.stringify({source:scan.source,worldSha256:scan.sha256,scriptSha256:identity.scriptSha256,macrosSha256:identity.macrosSha256,constantsSha256:sha(constants),regexTransform:'explicit-fixture-map',layoutCases,historyCases,exampleCases,outletCases,reviewedDifferences}))
const target=new URL('tests/WhaleDeck.IntegrationTests/Fixtures/TavernWorldPlacement.upstream.json',root)
if(option==='--write') {
 const fields=Object.entries(result).map(([key,value])=>Array.isArray(value)?'  '+JSON.stringify(key)+': [\n'+value.map(row=>'    '+JSON.stringify(row)).join(',\n')+'\n  ]':'  '+JSON.stringify(key)+': '+JSON.stringify(value))
 await writeFile(target,'{\n'+fields.join(',\n')+'\n}\n')
}else assert.deepEqual(JSON.parse(await readFile(target,'utf8')),result)
console.log(JSON.stringify({source:scan.source,layoutCases:layoutCases.length,historyCases:historyCases.length,exampleCases:exampleCases.length,outletCases:outletCases.length,reviewedDifferences:reviewedDifferences.length,unchangedFunctions:true,passed:true}))
