import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'
import console from 'node:console'
import process from 'node:process'
import vm from 'node:vm'

const [notePath, scriptPath, fixturePath, mode] = process.argv.slice(2)
assert.ok(notePath && scriptPath && fixturePath, 'Provide fixed authors-note.js, script.js and fixture paths')
assert.ok(mode === undefined || mode === '--write')
const note = await readFile(notePath, 'utf8'), script = await readFile(scriptPath, 'utf8')
const noteSha256 = '6a7bf7bd185a4881a847350acf25861a44df24c528e746652bdb8a7150e5144b'
const scriptSha256 = '955c603d0bad84bac5a716f0818d85c2543e44d4c43878e0d63ef1e55ca91855'
assert.equal(hash(note), noteSha256)
assert.equal(hash(script), scriptSha256)
const functions = extract(note, 'loadSettings') + '\n' + extract(note, 'setFloatingPrompt') + '\n' +
  extract(script, 'addPersonaDescriptionExtensionPrompt')
function hash(text) { return createHash('sha256').update(text).digest('hex') }
function extract(source, name) {
  const text = source.match(new RegExp('^(?:export )?function ' + name + '\\([^\\n]*\\) \\{[\\s\\S]*?^\\}', 'm'))?.[0]
  assert.ok(text, name)
  return text.replace(/^export /, '')
}

function evaluate(input) {
  const sandbox = vm.createContext({ input, console: { debug() {} } })
  return JSON.parse(JSON.stringify(vm.runInContext(`
    const MODULE_NAME='2_floating_prompt',NOTE_MODULE_NAME=MODULE_NAME,MAX_INJECTION_DEPTH=10000;
    const extension_prompt_types={NONE:-1,IN_PROMPT:0,IN_CHAT:1,BEFORE_PROMPT:2};
    const extension_prompt_roles={SYSTEM:0,USER:1,ASSISTANT:2};
    const metadata_keys={prompt:'note_prompt',interval:'note_interval',position:'note_position',depth:'note_depth',role:'note_role'};
    const chara_note_position={replace:0,before:1,after:2};
    const persona_description_positions={NONE:0,AT_DEPTH:1,BOTTOM_AN:2,TOP_AN:3};
    const power_user={persona_description:input.personaDescription,
      persona_description_position:input.personaPosition==='top-author-note'?3:input.personaPosition==='bottom-author-note'?2:0};
    const defaults=input.defaults, extension_settings={note:{default:defaults.content,defaultInterval:defaults.interval,
      defaultPosition:defaults.position,defaultDepth:defaults.depth,defaultRole:defaults.role,allowWIScan:input.allowWorldScan,
      chara:input.character?[{name:'role.png',prompt:input.character.content,useChara:input.character.enabled,position:input.character.position}]:[]}};
    const chat_metadata={};
    for(const [property,key] of Object.entries({content:'prompt',interval:'interval',position:'position',depth:'depth',role:'role'}))
      if(input.chat && Object.hasOwn(input.chat,property)) chat_metadata[metadata_keys[key]]=input.chat[property];
    const values=new Map(),extension_prompts={};let injection=null,counter=null,shouldWIAddPrompt=true;
    const $=selector=>({val(value){if(arguments.length){values.set(selector,value);return this;}return values.get(selector);},
      prop(){return this;},text(value){if(selector==='#extension_floating_counter')counter=value;return this;}});
    function setExtensionPrompt(name,value,position,depth,scan=false,role=0){
      extension_prompts[name]={value};
      if(name===MODULE_NAME)injection={content:value,position,depth,scanForWorldInfo:scan,role};
    }
    const context={groupId:input.hasChat&&!input.hasCharacter?'group':undefined,
      characterId:input.hasChat&&input.hasCharacter?0:undefined,
      chat:Array.from({length:input.userMessages},(_,i)=>({is_user:true,is_system:i%2===0,excluded:i%3===0})).concat([{is_user:false},{is_user:false,is_system:true}]),
      setExtensionPrompt};
    const getContext=()=>context,getCharaFilename=()=>'role.png';
    ${functions}
    loadSettings();
    const resolved={content:chat_metadata.note_prompt,interval:chat_metadata.note_interval,position:chat_metadata.note_position,
      depth:chat_metadata.note_depth,role:chat_metadata.note_role};
    setFloatingPrompt();addPersonaDescriptionExtensionPrompt();
    ({resolved,plan:{injection,shouldAddWorldInfo:shouldWIAddPrompt,
      messagesUntilInsertion:counter===null||counter==='(disabled)'?null:Number(counter),counterDisabled:counter==='(disabled)'}})
  `, sandbox, { timeout: 1000 })))
}

function cases() {
  const rows = [], defaults = { content: '默认 {{char}}', interval: 1, position: 1, depth: 4, role: 0 }
  function add(input) {
    const value = { defaults, chat: null, userMessages: 0, allowWorldScan: false,
      character: null, hasChat: true, hasCharacter: true, personaDescription: null, personaPosition: null, ...input }
    rows.push({ input: value, expected: evaluate(value) })
  }
  const overrides = [null, {}, { content: '' }, { content: null, interval: null, depth: null, position: null, role: null },
    { content: '聊天 {{user}}\n', depth: 0, role: 2 }, { interval: 0, position: 0, depth: 10000, role: 1 }]
  for (const interval of [0, 1, 2, 3, 7]) for (const userMessages of [0, 1, 2, 3, 6, 7, 8, 14])
    for (const position of [0, 1, 2]) for (const chat of overrides)
      add({ defaults: { ...defaults, interval, position, role: userMessages % 3 }, userMessages, chat,
        allowWorldScan: userMessages % 2 === 0 })
  const characters = [null, { content: '', enabled: false, position: 0 },
    ...[false, true].flatMap(enabled => [0, 1, 2].flatMap(position => ['', '角色\n{{random::a::b}}'].map(content => ({ content, enabled, position }))))]
  for (const character of characters) for (const content of ['', '聊天\n']) for (const interval of [0, 1, 2])
    for (const userMessages of [0, 1, 2]) for (const personaPosition of [null, 'top-author-note', 'bottom-author-note'])
      add({ defaults: { ...defaults, content, interval }, character, userMessages, allowWorldScan: true,
        personaDescription: '身份 {{user}}', personaPosition })
  for (const hasChat of [false, true]) for (const hasCharacter of [false, true])
    for (const interval of [0, 1, 3]) for (const userMessages of [0, 1, 3])
      add({ defaults: { ...defaults, interval, role: 2 }, hasChat, hasCharacter, userMessages,
        character: { content: '不应进入无角色群聊', enabled: true, position: 0 },
        personaPosition: 'top-author-note', personaDescription: '身份' })
  add({ userMessages: 10000, defaults: { content: '\t🦊\r\n中', interval: 10000, position: 2, depth: 10000, role: 2 } })
  return rows
}

if (mode === '--write') {
  const fixture = { commit: '7e8663cd9c184a550b37238218bdd32c6efc68e9', noteSha256, scriptSha256,
    functions: ['loadSettings', 'setFloatingPrompt', 'addPersonaDescriptionExtensionPrompt'], cases: cases() }
  await writeFile(fixturePath, JSON.stringify(fixture, null, 2) + '\n', { flag: 'wx' })
  console.log('Wrote ' + fixture.cases.length + ' actual pinned author-note cases.')
} else {
  const fixture = JSON.parse(await readFile(fixturePath, 'utf8'))
  assert.equal(fixture.noteSha256, noteSha256); assert.equal(fixture.scriptSha256, scriptSha256)
  for (const [index, row] of fixture.cases.entries()) assert.deepEqual(evaluate(row.input), row.expected, 'Case ' + index)
  console.log('Verified ' + fixture.cases.length + ' cases against three actual pinned functions.')
}
