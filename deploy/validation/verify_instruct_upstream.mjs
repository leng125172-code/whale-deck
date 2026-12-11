import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'
import console from 'node:console'
import process from 'node:process'
import vm from 'node:vm'

const [instructPath, openaiPath, fixturePath, mode] = process.argv.slice(2)
assert.ok(instructPath && openaiPath && fixturePath)
assert.ok(mode === undefined || mode === '--write')
const instruct = await readFile(instructPath, 'utf8'), openai = await readFile(openaiPath, 'utf8')
const instructSha256 = 'f54feef66a7b9e5b62878ab0189aefa60f8f8e178d2faa338501b4bb3228baae'
const openaiSha256 = '0b77c30282825540265d5a09e681e5ccacf6760b05111ec880ffe237a9250604'
const hash = text => createHash('sha256').update(text).digest('hex')
assert.equal(hash(instruct), instructSha256)
assert.equal(hash(openai), openaiSha256)
const functions = ['formatInstructModeChat', 'formatInstructModePrompt', 'formatInstructModeStoryString',
  'formatInstructModeExamples', 'getInstructStoppingSequences', 'formatInstructModeSystemPrompt']
function extract(source, name) {
  const text = source.match(new RegExp('^(?:export )?function ' + name + '\\([^\\n]*\\) \\{[\\s\\S]*?^\\}', 'm'))?.[0]
  assert.ok(text, name)
  return text.replace(/^export /, '')
}
const program = functions.map(name => extract(instruct, name)).join('\n') + '\n' + extract(openai, 'parseExampleIntoIndividual')
function evaluate(input) {
  const sandbox = vm.createContext({ input, structuredClone: globalThis.structuredClone })
  return JSON.parse(JSON.stringify(vm.runInContext(`
    const s = Object.fromEntries(Object.entries(input.settings).map(([key,value]) => [key.replace(/[A-Z]/g, c=>'_'+c.toLowerCase()),value]));
    const c = input.context;
    const name1=input.names.user,name2=input.names.character,selected_group=input.names.isGroup?'group':null;
    const names_behavior_types={NONE:'none',FORCE:'force',ALWAYS:'always'},force_output_sequence={FIRST:1,LAST:2};
    const extension_prompt_types={NONE:-1,IN_PROMPT:0,IN_CHAT:1,BEFORE_PROMPT:2};
    const power_user={instruct:s,context:{chat_start:c.chatStart,example_separator:c.exampleSeparator,
      use_stop_strings:c.useStopStrings,story_string_position:c.storyStringPosition}};
    function getGroupNames(){return input.names.groupNames??[];}
    function onlyUnique(value,index,self){return self.indexOf(value)===index;}
    // Macro execution is supplied by the caller. Keep an explicit deterministic identity callback here.
    function substituteParams(text){return text.replace(/{{user}}/gi,()=>name1).replace(/{{char}}/gi,()=>name2);}
    ${program}
    const a=input.args;
    input.operation==='chat'?formatInstructModeChat(a.name,a.message,a.isUser,a.isNarrator,a.forceAvatar?'avatar':'',name1,name2,a.forceSequence):
    input.operation==='prompt'?formatInstructModePrompt(a.name,a.isImpersonate,a.promptBias,name1,name2,a.isQuiet,a.isQuietToLoud):
    input.operation==='story'?formatInstructModeStoryString(a.story):
    input.operation==='examples'?formatInstructModeExamples(a.blocks,name1,name2):
    input.operation==='stops'?getInstructStoppingSequences({customInstruct:a.isPreset?s:null,useStopStrings:a.useStopStrings}):
    formatInstructModeSystemPrompt(a.story)
  `, sandbox, { timeout: 1000 })))
}
function cases() {
  const rows=[]
  const settings={enabled:true,wrap:true,macro:true,namesBehavior:'force',systemSameAsUser:false,skipExamples:false,sequencesAsStopStrings:true,
    inputSequence:'<U {{NAME}} {{user}}>',outputSequence:'<A {{name}}> ',inputSuffix:'',outputSuffix:'',systemSequence:'<S {{name}}>',systemSuffix:'</S>',
    firstInputSequence:'<FIRST-U>',lastInputSequence:'<LAST-U>',firstOutputSequence:'<FIRST-A {{char}}>',lastOutputSequence:'<LAST-A {{name}}>',
    lastSystemSequence:'<LAST-S>',storyStringPrefix:'<STORY {{name}} {{user}}>',storyStringSuffix:'</STORY {{name}}>',
    stopSequence:'END\n<U {{NAME}} {{user}}>\n \t\nEND',userAlignmentMessage:''}
  const context={chatStart:'CHAT {{user}}',exampleSeparator:'EX {{char}}',useStopStrings:true,storyStringPosition:0}
  const names={user:'我',character:'岸边旅人',isGroup:false,groupNames:['群友','甲:乙']}
  function add(operation,args,changes={}) {
    const input={operation,args,settings:{...settings,...changes.settings},context:{...context,...changes.context},names:{...names,...changes.names}}
    rows.push({input,expected:evaluate(input)})
  }
  let index=0
  for(const namesBehavior of ['none','force','always']) for(const wrap of [false,true]) for(const macro of [false,true])
    for(const systemSameAsUser of [false,true]) for(const isGroup of [false,true]) {
      const changes={settings:{namesBehavior,wrap,macro,systemSameAsUser,inputSuffix:index%3===0?'':'</U {{name}}>',
        outputSuffix:index%3===1?'':'</A {{char}}>'},names:{isGroup}}
      for(const [isUser,isNarrator] of [[true,false],[false,false],[false,true]]) for(const forceSequence of [0,1,2])
        add('chat',{name:isNarrator?'':isUser?names.user:names.character,message:'正文\n{{user}}',isUser,isNarrator,forceAvatar:index%2===0,forceSequence},changes)
      for(const isImpersonate of [false,true]) for(const isQuiet of [false,true]) for(const isQuietToLoud of [false,true])
        add('prompt',{name:names.character,isImpersonate,isQuiet,isQuietToLoud,promptBias:' \t预填\ufeff '},changes)
      for(const storyStringPosition of [-1,0,1,2]) add('story',{story:'\n故事 {{char}}\n'}, {...changes,context:{storyStringPosition}})
      for(const [enabled,isPreset,useStopStrings] of [[true,false,null],[false,false,true],[false,true,false],[true,false,false]])
        add('stops',{isPreset,useStopStrings},{...changes,settings:{...changes.settings,enabled}})
      for(const blocks of [[],['<START>\n我: 嗨\n岸边旅人: 回复'],['no recognized speakers'],
        ['<START>\r\n我: 第一\r\n我: 同类\r\n群友: 群聊\r\n岸边旅人: 接续'],['<START>\n甲:乙: A\n我: B\n岸边旅人: C','<START>\n我: 第二块']])
        add('examples',{blocks},changes)
      index++
    }
  for(const replacement of ['', '$&', '$$', '$`', "$'", '$1', '$&$$$`x$\'']) for(const wrap of [false,true]) {
    const changes={names:{user:replacement,character:replacement},settings:{wrap,inputSequence:'x{{NAME}}y{{name}}z',outputSequence:'a{{name}}b'}}
    add('chat',{name:replacement,message:'text',isUser:false,isNarrator:false,forceAvatar:true,forceSequence:0},changes)
    add('stops',{isPreset:false,useStopStrings:true},changes)
    add('prompt',{name:replacement,isImpersonate:false,isQuiet:false,isQuietToLoud:false,promptBias:'\u0085\ufeff偏置\u0085\ufeff'},changes)
    add('examples',{blocks:['<START>\n'+replacement+': 文本','<ſTART>\nunknown']},{...changes,settings:{...changes.settings,skipExamples:true},context:{exampleSeparator:replacement}})
  }
  add('examples',{blocks:['<START>\n我: A\n岸边旅人: B']},{settings:{skipExamples:true}})
  add('examples',{blocks:['<START>\n我: A','invalid']},{context:{exampleSeparator:''}})
  add('stops',{isPreset:false,useStopStrings:false},{settings:{inputSequence:'{{user}}',outputSequence:'我',stopSequence:'\n',firstOutputSequence:'',lastOutputSequence:'',systemSequence:'',lastSystemSequence:''}})
  add('story',{story:''})
  add('system',{story:null})
  add('system',{story:'\n {{char}} \n'})
  return rows
}
if(mode==='--write') await writeFile(fixturePath,JSON.stringify({commit:'7e8663cd9c184a550b37238218bdd32c6efc68e9',instructSha256,openaiSha256,
  functions:[...functions,'parseExampleIntoIndividual'],cases:cases()},null,2)+'\n',{flag:'wx'})
const fixture=JSON.parse(await readFile(fixturePath,'utf8'))
assert.equal(fixture.instructSha256,instructSha256);assert.equal(fixture.openaiSha256,openaiSha256)
for(const [i,row] of fixture.cases.entries()) assert.deepEqual(evaluate(row.input),row.expected,'Instruct case '+i)
console.log(JSON.stringify({cases:fixture.cases.length,functions:fixture.functions,instructSha256,openaiSha256,fixtureSha256:hash(await readFile(fixturePath,'utf8'))}))
