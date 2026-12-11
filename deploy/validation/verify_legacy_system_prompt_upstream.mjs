import assert from 'node:assert/strict'
import { readFile, writeFile } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import vm from 'node:vm'
import process from 'node:process'
import console from 'node:console'

const [sourcePath, fixturePath, mode] = process.argv.slice(2)
assert.ok(sourcePath && fixturePath)
assert.ok(mode === undefined || mode === '--write')
const source = await readFile(sourcePath, 'utf8')
const hash = value => createHash('sha256').update(value).digest('hex')
assert.equal(hash(source), '49cb24fc0fc6c224be1fdc157cd91f481cbfc60d5db27b3213a15f53c622f230')
const actual = source.match(/^export async function checkForSystemPromptInInstructTemplate\(name, template\) \{[\s\S]*?^\}/m)?.[0].replace(/^export /, '')
assert.ok(actual)
async function expected(input) {
  const saved = [], preview = []
  const box = vm.createContext({
    input: structuredClone(input), system_prompts: input.existing, POPUP_TYPE: { CONFIRM: 1 },
    renderTemplateAsync: async (_name, data) => { preview.push(structuredClone(data)); return '' },
    callGenericPopup: async () => input.confirm,
    getPresetManager: () => ({ savePreset: async (_name, data) => saved.push(structuredClone(data)) }),
    toastr: { success() {}, info() {} },
  })
  await vm.runInContext(actual + '\ncheckForSystemPromptInInstructTemplate(input.name, input.template)', box, { timeout: 1000 })
  return JSON.parse(JSON.stringify({ saved, preview, remaining: box.input.template }))
}
if (mode === '--write') {
  const cases = []
  for (const prompt of ['', ' ', 'System\n{{char}} {{original}}', '系统🤍\r\n原文'])
    for (const confirm of [false, true]) for (const existing of [[], [{ name: 'Existing', content: prompt }]]) {
      const input = { name: 'Legacy', template: { input_sequence: 'I', system_prompt: prompt, vendor: { retained: true } }, confirm, existing }
      cases.push({ input, expected: await expected(input) })
    }
  await writeFile(fixturePath, JSON.stringify({ revision: '7e8663cd9c184a550b37238218bdd32c6efc68e9', cases }, null, 2) + '\n', { flag: 'wx' })
}
const fixture = JSON.parse(await readFile(fixturePath, 'utf8'))
for (const row of fixture.cases) assert.deepEqual(await expected(row.input), row.expected)
console.log(JSON.stringify({ cases: fixture.cases.length, sha256: hash(await readFile(fixturePath)) }))
