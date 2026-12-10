import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'
import vm from 'node:vm'

const [macrosPath, utilsPath, fixturePath, mode] = process.argv.slice(2)
if (!fixturePath || (mode && mode !== '--write'))
  throw Error('Provide pinned macros.js, utils.js, fixture JSON and optional --write.')
const fixture = JSON.parse(await readFile(fixturePath, 'utf8'))
assert.equal(fixture.source, '7e8663cd9c184a550b37238218bdd32c6efc68e9')
const [macros, utils, library] = await Promise.all([
  readFile(macrosPath, 'utf8'), readFile(utilsPath, 'utf8'),
  readFile(new URL('../../src/WhaleDeck.Infrastructure/Vendor/Moment/moment-with-locales.min.js', import.meta.url), 'utf8'),
])
for (const [text, hash] of [[macros, fixture.macrosSha256], [utils, fixture.utilsSha256], [library, fixture.momentSha256]])
  assert.equal(createHash('sha256').update(text).digest('hex'), hash)
function extract(source, name) {
  const text = source.match(new RegExp('^(?:export )?function ' + name + '\\([^\\n]*\\) \\{[\\s\\S]*?^\\}', 'm'))?.[0]
  assert.ok(text, name)
  return text.replace(/^export /, '')
}
const actual = [
  extract(macros, 'evaluateMacros'), extract(macros, 'getTimeDiffMacro'),
  extract(macros, 'getTimeSinceLastMessage'), extract(utils, 'timestampToMoment'),
  extract(utils, 'parseTimestamp'), extract(utils, 'escapeRegex'),
].join('\n')
const originalZone = process.env.TZ
let count = 0
try {
  for (const group of fixture.groups) {
    process.env.TZ = group.timeZoneId
    const sandbox = vm.createContext({ input: group, console: { warn() {} } })
    vm.runInContext(`
      const NativeDate=Date, now=NativeDate.parse(input.now);
      globalThis.Date=class extends NativeDate {
        constructor(...args){ super(...(args.length?args:[now])); }
        static now(){ return now; }
      };
    `, sandbox, { timeout: 1000 })
    vm.runInContext(library, sandbox, { timeout: 2000 })
    const locale = vm.runInContext('moment.locale(input.locale)', sandbox, { timeout: 1000 })
    if (mode === '--write') group.effectiveLocale = locale
    else assert.equal(locale, group.effectiveLocale)
    vm.runInContext(`
      moment.suppressDeprecationWarnings=true;
      const getInstructMacros=()=>[],getVariableMacros=()=>[];
      const absent=()=>({regex:/(?!)/g,replace:()=>''});
      const getDiceRollMacro=absent,getBannedWordsMacro=absent,getRandomReplaceMacro=absent,getPickReplaceMacro=absent;
      const uuidv4=()=> 'fixed-time-qa-nonce',MacrosParser={populateEnv(){},sanitizeMacroValue:value=>value==null?'':String(value)};
      const dateCache=new Map(),getCurrentLocale=()=>input.locale;
      let chat=[];
      ${actual}
      function evaluateCase(row) {
        let text;
        if(row.operation==='format') text='{{datetimeformat '+row.arguments[0]+'}}';
        else if(row.operation==='offset') text='{{time_UTC'+row.arguments[0]+'}}';
        else if(row.operation==='difference') text='{{timeDiff::'+row.arguments[0]+'::'+row.arguments[1]+'}}';
        else if(row.operation==='since') {
          chat=[{is_user:true,send_date:row.arguments[0],mes:'prior user'},{is_user:false,mes:'last character'}];
          text='{{idle_duration}}';
        } else if(row.operation==='idle') {
          chat=row.messages.map(message=>{
            const value={is_user:message.isUser,is_system:message.isSystem??false,mes:'time QA'};
            if(Object.hasOwn(message,'sendDateJson')) value.send_date=JSON.parse(message.sendDateJson);
            return value;
          });
          text='{{idle_duration}}';
        } else throw Error('Unknown fixture operation');
        return evaluateMacros(text,{});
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
console.log(JSON.stringify({ source: fixture.source, moment: '2.30.1', groups: fixture.groups.length,
  cases: count, actualUpstreamFunctions: 6, passed: true }))
