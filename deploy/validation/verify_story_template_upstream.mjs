import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'
import console from 'node:console'
import process from 'node:process'

const [runtimePath, powerPath, macrosPath, fixturePath, mode] = process.argv.slice(2)
assert.ok(runtimePath && powerPath && macrosPath && fixturePath)
assert.ok(mode === undefined || mode === '--write')
const runtime=await readFile(runtimePath,'utf8'),power=await readFile(powerPath,'utf8'),macros=await readFile(macrosPath,'utf8')
const hashes={runtime:'b942e021f95685bc22345b93929849f28e2f95e2e6d0aba63c4651fefc26e185',
  power:'bb62dd0116183cdc2a06a0cf98dd18496da1619c48254053bcf2c69ef97bcb7f',
  macros:'1926c394e22a35827f594a4c4bfb044ed4c80dcc911680875991a880f8e53f11'}
const hash=text=>createHash('sha256').update(text).digest('hex')
assert.equal(hash(runtime),hashes.runtime);assert.equal(hash(power),hashes.power);assert.equal(hash(macros),hashes.macros)
function extract(source,name){const text=source.match(new RegExp('^(?:export )?function '+name+'\\([^\\n]*\\) \\{[\\s\\S]*?^\\}','m'))?.[0];assert.ok(text,name);return text.replace(/^export /,'')}
const helpers=macros.slice(macros.indexOf("Handlebars.registerHelper('trim'"),macros.indexOf('/**\n * @typedef {Object<string, *>}'))
assert.ok(helpers.includes("Handlebars.registerHelper('helperMissing'"))
const library=new vm.Script(runtime),functions=extract(power,'renderStoryString')+'\n'+extract(power,'validateStoryString')
function evaluate(input){
  const box=vm.createContext({input,structuredClone:globalThis.structuredClone})
  library.runInContext(box,{timeout:2000})
  return JSON.parse(JSON.stringify(vm.runInContext(`
    const f=input.fields,params={description:f.description,personality:f.personality,persona:f.persona,scenario:f.scenario,
      system:f.system,char:f.character,user:f.user,wiBefore:f.worldBefore,wiAfter:f.worldAfter,loreBefore:f.worldBefore,loreAfter:f.worldAfter,
      anchorBefore:f.anchorBefore,anchorAfter:f.anchorAfter,mesExamples:f.examples,mesExamplesRaw:f.rawExamples};
    const calls=[],warnings=[];
    const power_user={instruct:input.instruct,context:{story_string:input.template,story_string_position:input.position}};
    const accountStorage={getItem(){return null},setItem(){}},storage_keys={storyStringValidationCache:'qa'};
    const getStringHash=()=>1,extension_prompt_types={NONE:-1,IN_PROMPT:0,IN_CHAT:1,BEFORE_PROMPT:2};
    const console={debug(){},info(){},log(){},warn(){},error(){}};
    const toastr={error(){},warning(text){warnings.push(...Array.from(text.matchAll(/{{([^}]+)}}/g),match=>match[1]));}};
    function substituteParams(text){calls.push(text);return text.replace(/{{user}}/gi,()=>params.user).replace(/{{char}}/gi,()=>params.char).replace(/{{trim}}/gi,()=>'<TRIM>');}
    ${helpers}
    ${functions}
    (()=>{try{return {content:renderStoryString(params),missingFields:warnings,calls};}catch{return {error:true,calls};}})()
  `,box,{timeout:2000})))
}
function cases(){
 const fields={description:'描述 {{user}}',personality:'耐心',persona:'身份',scenario:'场景 <tag>',system:'系统 {{char}}',character:'岸边旅人',user:'我',
  worldBefore:'世界前',worldAfter:'世界后',anchorBefore:'\n锚前\n',anchorAfter:'锚后',examples:'<START>\n我: 示例',rawExamples:'<START>\n原始示例'}
 const defaults="{{#if system}}{{system}}\n{{/if}}{{#if description}}{{description}}\n{{/if}}{{#if personality}}{{char}}'s personality: {{personality}}\n{{/if}}{{#if scenario}}Scenario: {{scenario}}\n{{/if}}{{#if persona}}{{persona}}\n{{/if}}"
 const templates=[defaults,'{{system}}|{{description}}|{{personality}}|{{scenario}}|{{persona}}|{{wiBefore}}|{{wiAfter}}|{{loreBefore}}|{{loreAfter}}',
  '{{anchorBefore}}|{{anchorAfter}}|{{mesExamples}}|{{mesExamplesRaw}}','\n\n{{description}}',' \n{{description}}\n ',
  '{{unknown}} {{unknown.path}} {{./missing}} {{@unknown}}','{{trim}}\n{{description}}','{{{description}}}|{{& scenario}}',
  '{{! comment}}{{!-- long\ncomment --}}{{description}}','{{#if description}}Y{{else}}N{{/if}}',
  '{{#unless description}}N{{else}}Y{{/unless}}','{{#if description}}D{{else if personality}}P{{else}}N{{/if}}',
  '{{#with description}}this={{this}};len={{length}};user={{../user}}{{else}}E{{/with}}',
  '{{#description}}this={{this}}{{else}}E{{/description}}','{{#unknown}}body={{this}}{{else}}N{{/unknown}}',
  '{{#unknown description}}body{{else}}N{{/unknown}}','{{#trim}}body{{/trim}}','{{#IF description}}Y{{else}}N{{/IF}}',
  '{{#each description}}X{{this}}{{else}}E{{/each}}','{{#each this}}{{@index}}:{{@key}}={{this}}:{{@first}}:{{@last}};{{/each}}',
  '{{#each this as |value key|}}{{key}}={{value}};{{/each}}','{{#with description as |if|}}{{if}}|{{this}}{{/with}}',
  '{{lookup this "description"}}|{{lookup description "length"}}|{{description.Length}}|{{description.length}}',
  '{{#if 0}}Y{{else}}N{{/if}}|{{#if 0 includeZero=true}}Y{{else}}N{{/if}}|{{#with 0}}W{{this}}{{else}}E{{/with}}',
  '{{#*inline "p"}}P={{description}}{{/inline}}{{>p}}','{{>p}}{{#*inline "p"}}P={{description}}{{/inline}}',
  '{{#*inline "p"}}[{{this}};{{../user}}]{{/inline}}{{>p description}}',
  '{{#*inline "p"}}{{label}}:{{description}}:{{flag}}:{{count}}{{/inline}}{{>p label="L" flag=false count=1.5}}',
  '{{#*inline "p"}}A\nB\n{{/inline}}\n  {{>p}}\nEND',
  '{{#*inline "p"}}{{description}}\n\n{{user}}{{/inline}}\n\t{{>p}}\nEND',
  '{{#>missing}}fallback={{description}}{{/missing}}',
  '{{#*inline "layout"}}H[{{>@partial-block}}]T{{/inline}}{{#>layout}}B={{description}}{{/layout}}',
  '{{#*inline "p"}}[{{label}}]{{/inline}}{{>p label="one"}}{{>p label="two"}}',
  '{{#with description}}{{#*inline "x"}}X{{/inline}}{{>x}}{{/with}}{{>x}}',
  '{{#*inline "我"}}M{{/inline}}{{>(lookup this "user")}}',
  '{{#*inline "p"}}lower{{/inline}}{{>P}}','{{log description}}A','{{unknown description strange=true}}',
  '{{this}}|{{lookup this "__proto__"}}|{{lookup this "constructor"}}','{{#with this}}{{description}}|{{../user}}{{/with}}',
  '{{[description]}}|{{this.description}}|{{./description}}','{{#each this}}{{#with this}}{{@index}}/{{@../index}}/{{@root.user}};{{/with}}{{/each}}',
  '{{#if description}}A{{^}}B{{/if}}','{{#with (lookup this "description") as |text|}}[{{text.length}}]{{/with}}',
  '{{#*inline "p"}}[{{@root.user}}|{{label}}]{{/inline}}{{#>p label="H"}}B{{/p}}',
  '{{#*inline "p"}}{{#each this}}{{@key}}={{this}};{{/each}}{{/inline}}{{>p "text" 10="ten" 2="two" 0="zero"}}',
  '{{#if description}}{{description}}{{else personality}}P={{this}}{{/if}}','{{#with description as |a b|}}{{a}}|{{b}}{{/with}}',
  '\\{{user}} {{newline}} {{unknown::x}}','{{{{raw}}}}{{user}}{{description}}{{{{/raw}}}}','{{#*missing "x"}}N{{/missing}}',
  '{{#if}}Y{{/if}}','{{#with}}Y{{/with}}','{{>missing}}','{{#if description}}','{{description.[0]}}{{description.[1]}}']
 templates.push(
  '{{@unknown}}|{{@trim}}|{{@../unknown}}','{{@if user}}',
  '{{#with description as |user|}}{{user}}|{{this.user}}|{{./user}}{{/with}}',
  '{{#*inline "p"}}{{../user}}/{{../../user}}/{{@root.user}}{{/inline}}{{>p description}}',
  '{{#*inline "p"}}{{../user}}/{{../../user}}/{{@root.user}}{{/inline}}{{#with description}}{{>p ../personality}}{{/with}}',
  '{{#with description}}{{#*inline "p"}}{{../user}}/{{@root.user}}{{/inline}}{{>p}}{{/with}}',
  '{{#with description as |x|}}{{#*inline "p"}}x={{x}}/{{this}}{{/inline}}{{>p}}{{/with}}',
  '{{#*inline "p"}}{{x}}{{/inline}}{{#with description as |x|}}{{>p}}{{/with}}')
 const rows=[]
 function add(template,changes={}){const input={template,fields:{...fields,...changes.fields},instruct:{enabled:false,wrap:true,story_string_suffix:'',...changes.instruct},position:changes.position??0};rows.push({input,expected:evaluate(input)})}
 for(const template of templates) for(const empty of [false,true]) add(template,{fields:empty?{description:'',personality:'',persona:'',scenario:'',system:'',worldBefore:'',worldAfter:''}:{}})
 for(const template of [defaults,'{{description}}','\n\nA','', '{{unknown}}', '{{trim}}','{{#if description}}{{description}}{{/if}}','{{loreBefore}}'])
  for(const position of [-1,0,1,2]) for(const enabled of [false,true]) for(const wrap of [false,true]) for(const suffix of ['', '</S>'])
   add(template,{position,instruct:{enabled,wrap,story_string_suffix:suffix}})
 for(const description of ['a\nb','a\r\nb\r\n','中🦊','<>&\"\'','{{user}}\n{{char}}','\ufeff \n'])
  for(const template of ['{{description}}','{{#*inline "p"}}{{description}}{{/inline}}\n  {{>p}}\nEND','{{#each this as |v k|}}{{k}}={{v}};{{/each}}']) add(template,{fields:{description}})
 return rows
}
if(mode==='--write') await writeFile(fixturePath,JSON.stringify({commit:'7e8663cd9c184a550b37238218bdd32c6efc68e9',handlebarsVersion:'4.7.9',hashes,
 functions:['renderStoryString','validateStoryString','trim helper','helperMissing bridge'],cases:cases()},null,2)+'\n',{flag:'wx'})
const fixture=JSON.parse(await readFile(fixturePath,'utf8'));assert.deepEqual(fixture.hashes,hashes)
for(const [i,row]of fixture.cases.entries())assert.deepEqual(evaluate(row.input),row.expected,'Story case '+i)
console.log(JSON.stringify({cases:fixture.cases.length,hashes,fixtureSha256:hash(await readFile(fixturePath,'utf8'))}))
