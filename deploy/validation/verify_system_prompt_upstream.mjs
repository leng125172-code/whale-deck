import { readFileSync, writeFileSync } from 'node:fs'
import { createHash } from 'node:crypto'
import vm from 'node:vm'
import process from 'node:process'

const [scriptPath, outputPath] = process.argv.slice(2)
if (!scriptPath || !outputPath) throw new Error('Provide the fixed script.js and output fixture paths')
const sourceBytes = readFileSync(scriptPath)
const sourceHash = createHash('sha256').update(sourceBytes).digest('hex')
if (sourceHash !== '955c603d0bad84bac5a716f0818d85c2543e44d4c43878e0d63ef1e55ca91855')
  throw new Error('Fixed source digest mismatch')
const source = sourceBytes.toString('utf8')
const start = source.indexOf('    // Prepare the system prompt for Text Completion APIs')
const end = source.indexOf('    // Collect before / after story string injections', start)
const postStart = source.indexOf("    if (main_api !== 'openai' && power_user.sysprompt.enabled) {", end)
const postEnd = source.indexOf('        // Only inject the jb if there is one', postStart)
if (start < 0 || end < start || postStart < end || postEnd < postStart) throw new Error('Fixed block extraction failed')
const mainBlock = source.slice(start, end)
const postBlock = source.slice(postStart, postEnd) + '\n    }\n'
// Only the two fixed control-flow blocks execute. Expansion callbacks are deterministic
// test doubles, recorded so that an extra or missing macro pass cannot pass unnoticed.
const wrapper = `globalThis.run = (input) => {
  const calls = [];
  const main_api = 'textgenerationwebui';
  const isInstruct = input.instruct;
  const power_user = {
    sysprompt: { enabled: input.enabled, content: input.content, post_history: input.postHistory },
    prefer_character_prompt: input.preferMain,
    prefer_character_jailbreak: input.preferPost,
  };
  let system = input.characterMain, jailbreak = input.characterPost;
  const chars = text => text.replaceAll('{{char}}', '角色');
  const baseChatReplace = text => { calls.push(['base', text]); return chars(text); };
  const substituteParams = (text, { original }) => {
    calls.push(['substitute', text, original]);
    return chars(text.replaceAll(/\\{\\{original\\}\\}/gi, () => original));
  };
  ${mainBlock}
  ${postBlock}
  return { main: system, postHistory: power_user.sysprompt.enabled ? jailbreak : '', rawPostHistory: jailbreak, calls };
}`
const context = vm.createContext(Object.create(null), { codeGeneration: { strings: false, wasm: false } })
new vm.Script(wrapper, { filename: 'fixed-system-prompt-blocks.js' }).runInContext(context, { timeout: 1000 })
const invoke = new vm.Script('run(input)')
const cases = []
for (const enabled of [false, true])
  for (const instruct of [false, true])
    for (const preferMain of [false, true])
      for (const preferPost of [false, true])
        for (const characterMain of ['', 'ROLE {{original}} {{char}}', ' ', '{{original}}{{ORIGINAL}}'])
          for (const characterPost of ['', 'POST {{original}} {{char}}', ' '])
            for (const [content, postHistory] of [['', ''], ['SYS {{char}}', 'END {{char}}'], ['{{original}}/$&/{{char}}', '{{original}}-end']]) {
              const input = { enabled, instruct, preferMain, preferPost, characterMain, characterPost, content, postHistory }
              context.input = globalThis.structuredClone(input)
              cases.push({ input, expected: JSON.parse(JSON.stringify(invoke.runInContext(context, { timeout: 100 }))) })
            }
if (cases.length !== 576) throw new Error('Unexpected case count')
const fixture = { revision: '7e8663cd9c184a550b37238218bdd32c6efc68e9', sourceHash,
  mainBlockHash: createHash('sha256').update(mainBlock).digest('hex'),
  postBlockHash: createHash('sha256').update(postBlock).digest('hex'), cases }
writeFileSync(outputPath, JSON.stringify(fixture, null, 2) + '\n')
process.stdout.write(JSON.stringify({ cases: cases.length, sourceHash, fixtureHash: createHash('sha256').update(readFileSync(outputPath)).digest('hex') }) + '\n')
