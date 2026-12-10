import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'
import vm from 'node:vm'

const [macrosPath, utilsPath, enginePath, seedrandomPath, fixturePath, mode] = process.argv.slice(2)
if (!fixturePath || (mode && mode !== '--write'))
  throw Error('Provide pinned macros, utils, regex engine, seedrandom, fixture and optional --write.')
const fixture = JSON.parse(await readFile(fixturePath, 'utf8'))
assert.equal(fixture.source, '7e8663cd9c184a550b37238218bdd32c6efc68e9')
const sources = await Promise.all([macrosPath, utilsPath, enginePath, seedrandomPath].map(path => readFile(path, 'utf8')))
const moment = await readFile(new URL('../../src/WhaleDeck.Infrastructure/Vendor/Moment/moment-with-locales.min.js', import.meta.url), 'utf8')
for (const [index, key] of ['macrosSha256', 'utilsSha256', 'engineSha256', 'seedrandomSha256'].entries())
  assert.equal(createHash('sha256').update(sources[index]).digest('hex'), fixture[key], key)
assert.equal(createHash('sha256').update(moment).digest('hex'), fixture.momentSha256)
function extract(source, name) {
  const text = source.match(new RegExp('^(?:export )?function ' + name + '\\([^\\n]*\\) \\{[\\s\\S]*?^\\}', 'm'))?.[0]
  assert.ok(text, name)
  return text.replace(/^export /, '')
}
const actual = ['evaluateMacros', 'getLastMessageId', 'getLastMessage', 'getLastUserMessage', 'getLastCharMessage',
  'getLastSwipeId', 'getCurrentSwipeId', 'getChatIdHash', 'getRandomReplaceMacro', 'getPickReplaceMacro',
  'getTimeDiffMacro', 'getTimeSinceLastMessage'].map(name => extract(sources[0], name)).join('\n') + '\n' +
  ['escapeRegex', 'getStringHash', 'timestampToMoment', 'parseTimestamp'].map(name => extract(sources[1], name)).join('\n') +
  '\n' + extract(sources[2], 'sanitizeRegexMacro')
const originalZone = process.env.TZ
let count = 0
try {
  for (const group of fixture.groups) {
    process.env.TZ = group.timeZoneId
    const sandbox = vm.createContext({ input: group, console: { warn() {} }, module: { exports: {} } })
    vm.runInContext(`
      const NativeDate=Date, now=NativeDate.parse(input.now);
      globalThis.Date=class extends NativeDate {
        constructor(...args){ super(...(args.length?args:[now])); }
        static now(){ return now; }
      };
    `, sandbox, { timeout: 1000 })
    vm.runInContext(moment, sandbox, { timeout: 2000 })
    vm.runInContext(sources[3], sandbox, { timeout: 1000 })
    vm.runInContext(`
      moment.suppressDeprecationWarnings=true;
      moment.locale(input.locale);
      const getCurrentLocale=()=>input.locale, dateCache=new Map();
      let chat=[],chat_metadata={},currentOrigin='';
      const getCurrentChatId=()=>currentOrigin;
      const getInstructMacros=()=>[],getVariableMacros=()=>[];
      const absent=()=>({regex:/(?!)/g,replace:()=>''});
      const getDiceRollMacro=absent,getBannedWordsMacro=absent;
      const seedrandom=(seed,options)=>options?.entropy?()=>0.5:module.exports(seed,options);
      const uuidv4=()=> 'fixed-time-chain-qa-nonce',MacrosParser={populateEnv(){},sanitizeMacroValue:value=>value==null?'':String(value)};
      ${actual}
      function evaluateCase(row) {
        chat=(row.messages??[]).map(message=>{
          const value={is_user:message.isUser,is_system:message.isSystem??false,mes:message.text??''};
          if(Object.hasOwn(message,'sendDateJson')) value.send_date=JSON.parse(message.sendDateJson);
          return value;
        });
        currentOrigin=row.origin;
        chat_metadata={chat_id_hash:314159};
        return evaluateMacros(row.text,{user:row.user??'旅人',char:row.char??'角色',description:row.description??''},row.escape?sanitizeRegexMacro:undefined);
      }
    `, sandbox, { timeout: 1000 })
    for (const row of group.cases) {
      sandbox.row = row
      const result = vm.runInContext('evaluateCase(row)', sandbox, { timeout: 1000 })
      if (mode === '--write') row.expected = result
      else assert.equal(result, row.expected, `${group.timeZoneId}/${group.locale}/${row.name}`)
      count++
    }
  }
} finally {
  if (originalZone === undefined) delete process.env.TZ
  else process.env.TZ = originalZone
}
if (mode === '--write') await writeFile(fixturePath, JSON.stringify(fixture, null, 2) + '\n')
console.log(JSON.stringify({ source: fixture.source, moment: '2.30.1', seedrandom: '3.0.5',
  groups: fixture.groups.length, cases: count, actualUpstreamFunctions: 17, passed: true }))
