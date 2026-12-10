import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'

const [enginePath, utilsPath, option] = process.argv.slice(2)
if (!utilsPath) throw Error('Provide fixed regex/engine.js, utils.js and optional --write.')
const [engine, utils] = await Promise.all([enginePath, utilsPath].map(path => readFile(path, 'utf8')))
const sha = value => createHash('sha256').update(value).digest('hex')
assert.equal(sha(engine), '091bb3402a12552cf1754d6e4d2b44df38d3553aa374539896c716e78905d350')
assert.equal(sha(utils), '2a2cfe240d5a84ce2e09ba053db6c0c71473b6406173f614f3521d89f50ada61')
const extract = (source, name) => {
  const body = source.match(new RegExp('^(?:export )?function ' + name + '\\([^\\n]*\\) \\{[\\s\\S]*?^\\}', 'm'))?.[0]
  assert.ok(body, name)
  return body.replace(/^export /, '')
}
const provider = engine.slice(engine.indexOf('export class RegexProvider'), engine.indexOf('/**\n * Retrieves the list'))
assert.ok(provider.endsWith('\n\n'))
const sandbox = vm.createContext({ input: null, console: { warn() {}, debug() {} } })
vm.runInContext(`
const SCRIPT_TYPES={GLOBAL:0,PRESET:2,SCOPED:1},SCRIPT_TYPE_UNKNOWN=-1;
const DEFAULT_GET_REGEX_SCRIPTS_OPTIONS={allowedOnly:false};
const substitute_find_regex={NONE:0,RAW:1,ESCAPED:2};
let extension_settings,characters,this_chid=0;
const getPresetManager=()=>({apiId:'qa',getSelectedPresetName:()=> 'qa',readPresetExtensionField:()=>input.rules.preset});
const replaceMacros=(text,transform=x=>x)=>{
 for(const [key,value] of Object.entries(input.macros??{}))text=text.split(key).join(transform(value));
 return text;
};
const substituteParams=text=>replaceMacros(text);
const substituteParamsExtended=(text,unused,transform)=>replaceMacros(text,transform);
${extract(utils, 'regexFromString')}
${provider.replace(/^export /, '')}
${['getRegexScripts','getScriptsByType','getCurrentPresetAPI','getCurrentPresetName','sanitizeRegexMacro','getRegexedString','runRegexScript','filterString'].map(name=>extract(engine,name)).join('\n')}
globalThis.run=()=>{
 extension_settings={regex:input.rules.global,disabledExtensions:input.rules.disabled?['regex']:[],
 character_allowed_regex:input.rules.characterAllowed?['qa']:[],preset_allowed_regex:{qa:input.rules.presetAllowed?['qa']:[]}};
 characters=[{avatar:'qa',data:{extensions:{regex_scripts:input.rules.character}}}];
 RegexProvider.instance.clear();
 return getRegexedString(input.text,input.context.placement,input.context);
};`, sandbox, { timeout: 1000 })
const rules = (global=[], preset=[], character=[], extra={}) => ({global,preset,character,presetAllowed:false,characterAllowed:false,disabled:false,...extra})
const script = (extra={}) => ({id:'r',scriptName:'rule',findRegex:'/seed/g',replaceString:'next',trimStrings:[],placement:[1,2,3,5,6],disabled:false,markdownOnly:false,promptOnly:false,runOnEdit:false,substituteRegex:0,minDepth:null,maxDepth:null,...extra})
const cases = []
const add = (name, text, scripts, context={}, extra={}) => cases.push({name,text,rules:rules(scripts),context:{placement:5,...context},...extra})
for (const placement of [0,1,2,3,5,6])
  for (const flags of [0,1,2,3,4,5,6,7])
    for (const depth of [undefined,0,1,2,3,9]) {
      add(`gates-${placement}-${flags}-${depth??'none'}`, 'seed', [
        script({id:'global',replaceString:'one',markdownOnly:true,minDepth:1,maxDepth:2}),
        script({id:'prompt',findRegex:'/one|seed/',replaceString:'two',promptOnly:true,runOnEdit:true,minDepth:-1,maxDepth:3}),
        script({id:'raw',findRegex:'/two|one|seed/',replaceString:'three',runOnEdit:true}),
      ],{placement,isMarkdown:!!(flags&1),isPrompt:!!(flags&2),isEdit:!!(flags&4),...(depth===undefined?{}:{depth})})
    }
const replacements = [
 ['/(a)(b)/g','$2:$1:$0:{{MATCH}}','ab ab'],
 ['/(?<first>a)(?<last>b)/g','$<last>-$<first>-$<missing>','ab'],
 ['/(a)?b/g','$1|$0','b ab'],
 ['/(a)/g',"$$:$&:$`:$':$01:$99:$١",'a'],
 ['/(a)(b)(c)(d)(e)(f)(g)(h)(i)(j)/','$10-$1','abcdefghij'],
 ['/./gu','[{{match}}]','😀甲'],
 ['/(?=a)/g','X','aa'],
  ['/(?:)/gu','X','😀'],
 ['/^|$/gm','X','a\nb'],
 ['/a/i','X','AaA'],
 ['/a/g','X','aba'],
 ['a','X','aba'],
 ['/a/gg','X','aba'],
 ['/a/z','X','aba /a/z'],
 ['/[bad/','X','seed'],
 ['/(a)/g','$999999999999999999999999','a'],
]
for(const [findRegex,replaceString,text] of replacements)add(`replacement-${cases.length}`,text,[script({findRegex,replaceString})],{placement:1})
add('trim-literal-and-macro','<甲> <乙>',[script({findRegex:'/(<[^>]+>)/g',replaceString:'[$1]',trimStrings:['<','>','{{user}}']})],{placement:2},{macros:{'{{user}}':'甲'}})
for(const substituteRegex of [0,1,2])add(`find-macros-${substituteRegex}`,'a+b aaab',[script({findRegex:'/{{char}}/g',replaceString:'{{user}}:{{match}}',substituteRegex})],{placement:5},{macros:{'{{char}}':'a+b','{{user}}':'旅人'}})
add('disabled-script','seed',[script({disabled:true})])
add('empty-input','',[script()])
add('empty-pattern','seed',[script({findRegex:''})])
add('empty-replacement','seed',[script({replaceString:''})])
add('empty-placement-is-inactive','seed',[script({placement:[]})],{placement:5})
add('legacy-send-as-is-inactive','seed',[script({placement:[4]})],{placement:5})
add('legacy-send-as-can-coexist-with-active-placement','seed',[script({placement:[4,5]})],{placement:5})
for (const presetAllowed of [false,true]) for(const characterAllowed of [false,true]) for(const disabled of [false,true]){
 cases.push({name:`scope-order-${presetAllowed}-${characterAllowed}-${disabled}`,text:'seed',context:{placement:5},rules:rules(
 [script({id:'global',replaceString:'global'})],
 [script({id:'preset',findRegex:'/global/',replaceString:'preset'})],
 [script({id:'character',findRegex:'/preset|global/',replaceString:'character'})],{presetAllowed,characterAllowed,disabled})})
}
const reviewedDifferences = ['$1','$2'].map((replaceString,index)=>({name:`non-capture-callback-argument-${index}`,text:'ab',context:{placement:5},rules:rules([script({findRegex:'/b/',replaceString})]),safeError:'TAVERN_REGEX_CAPTURE_INVALID'}))
for(const row of [...cases,...reviewedDifferences]) {
 sandbox.input=row
 try {row.expected=vm.runInContext('run()',sandbox,{timeout:1000})}
 catch(error){row.upstreamError=error.name;assert.equal(error.name,'TypeError')}
}
const fixture={source:'SillyTavern/SillyTavern@7e8663cd9c184a550b37238218bdd32c6efc68e9',engineSha256:sha(engine),utilsSha256:sha(utils),cases,reviewedDifferences}
const path=new URL('../../tests/WhaleDeck.IntegrationTests/Fixtures/TavernRegex.upstream.json',import.meta.url)
if(option==='--write')await writeFile(path,JSON.stringify(fixture,null,2)+'\n')
else assert.deepEqual(JSON.parse(await readFile(path,'utf8')),fixture)
console.log(JSON.stringify({cases:cases.length,reviewedDifferences:reviewedDifferences.length,source:fixture.source}))
