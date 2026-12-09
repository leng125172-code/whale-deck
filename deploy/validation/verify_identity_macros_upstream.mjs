import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'
import vm from 'node:vm'

// Offline QA of the pinned default engine only. No upstream business JavaScript enters the product.
const [scriptPath, macrosPath, utilsPath, fixturePath, mode] = process.argv.slice(2)
if (!scriptPath || !macrosPath || !utilsPath || !fixturePath || (mode && mode !== '--write')) throw Error('Provide script.js, macros.js, utils.js, fixture JSON and optionally --write.')
const fixture = JSON.parse(await readFile(fixturePath, 'utf8'))
assert.equal(fixture.source, '7e8663cd9c184a550b37238218bdd32c6efc68e9')
const sources = await Promise.all([scriptPath, macrosPath, utilsPath].map(path => readFile(path, 'utf8')))
for (const [index, hash] of [fixture.scriptSha256, fixture.macrosSha256, fixture.utilsSha256].entries())
  assert.equal(createHash('sha256').update(sources[index]).digest('hex'), hash)
function extract(source, name) {
  const text = source.match(new RegExp('^export function ' + name + '\\([^\\n]*\\) \\{[\\s\\S]*?^\\}', 'm'))?.[0]
  assert.ok(text, name)
  return text.replace('export ', '')
}
const actualFunctions = ['substituteParamsLegacy', 'baseChatReplace', 'createLazyFields', 'getCharacterCardFieldsLazy', 'getCharacterCardFields'].map(name => extract(sources[0], name)).join('\n') + '\n' + extract(sources[1], 'evaluateMacros') + '\n' + extract(sources[2], 'escapeRegex')
for (const row of fixture.cases) {
  // External/dynamic providers are absent from this identity-only differential corpus.
  const sandbox = vm.createContext({ input: row, console: { warn() {}, debug() {} } })
  const actual = vm.runInContext(`(() => {
    const name1=input.persona?.name??'我',name2=input.role.name,this_chid=0,selected_group=null,main_api='openai';
    const power_user={experimental_macro_engine:false,collapse_newlines:false,persona_description:input.persona?.description??'',prefer_character_prompt:input.preferMain??false,prefer_character_jailbreak:input.preferPost??false};
    const character={name:name2,description:input.role.description??'',personality:input.role.personality??'',scenario:input.role.scenario??'',mes_example:input.role.examples??'',first_mes:'',data:{system_prompt:input.role.systemPrompt??'',post_history_instructions:input.role.postHistoryInstructions??'',character_version:input.role.cardVersion??'',creator_notes:input.role.creatorNotes??'',extensions:{depth_prompt:{prompt:input.role.depthPrompt??''}}}};
    const characters=[character],chat_metadata={},accountStorage={getItem:()=> 'true'};
    const getGeneratingModel=()=> 'qa-model',uuidv4=()=> 'qa-nonce';
    const getInstructMacros=()=> [],getVariableMacros=()=> [];
    const absent=()=>({regex:/(?!)/g,replace:()=> ''});
    const getDiceRollMacro=absent,getTimeDiffMacro=absent,getBannedWordsMacro=absent,getRandomReplaceMacro=absent,getPickReplaceMacro=absent;
    const MacrosParser={populateEnv(){},sanitizeMacroValue:value=> value==null?'':String(value)};
    const substituteParams=(text,options={})=>substituteParamsLegacy(text,options.name1Override,options.name2Override,options.original,options.groupOverride,options.replaceCharacterCard);
    ${actualFunctions}
    return substituteParamsLegacy(input.text);
  })()`, sandbox, { timeout: 1000 })
  if (mode === '--write') row.expected = actual
  else assert.equal(actual, row.expected, row.name)
}
if (mode === '--write') await writeFile(fixturePath, JSON.stringify(fixture, null, 2) + '\n')
console.log(JSON.stringify({ source: fixture.source, profile: 'identity-v1-default-upstream', cases: fixture.cases.length, passed: true }))
