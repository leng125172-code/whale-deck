import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFile, writeFile } from "node:fs/promises";
import vm from "node:vm";

const [macrosPath, utilsPath, enginePath, seedrandomPath, fixturePath, mode] = process.argv.slice(2);
if (!fixturePath || (mode && mode !== "--write")) throw Error("Provide pinned macros, utils, regex engine, seedrandom 3.0.5, fixture and optional --write.");
const fixture = JSON.parse(await readFile(fixturePath, "utf8"));
assert.equal(fixture.source, "7e8663cd9c184a550b37238218bdd32c6efc68e9");
const sources = await Promise.all([macrosPath, utilsPath, enginePath, seedrandomPath].map(path => readFile(path, "utf8")));
for (const [index, key] of ["macrosSha256", "utilsSha256", "engineSha256", "seedrandomSha256"].entries())
  assert.equal(createHash("sha256").update(sources[index]).digest("hex"), fixture[key], key);
function extract(source, name) {
  const result = source.match(new RegExp("^(?:export )?function " + name + "\\([^\\n]*\\) \\{[\\s\\S]*?^\\}", "m"))?.[0];
  assert.ok(result, name);
  return result.replace(/^export /, "");
}
const actual = ["evaluateMacros", "getLastMessageId", "getLastMessage", "getLastUserMessage", "getLastCharMessage", "getLastSwipeId", "getCurrentSwipeId", "getChatIdHash", "getRandomReplaceMacro", "getPickReplaceMacro"].map(name => extract(sources[0], name)).join("\n") +
  "\n" + ["escapeRegex", "getStringHash"].map(name => extract(sources[1], name)).join("\n") + "\n" + extract(sources[2], "sanitizeRegexMacro");
for (const row of fixture.cases) {
  const sandbox = vm.createContext({ input: row, console: { warn() {} }, module: { exports: {} } });
  vm.runInContext(sources[3], sandbox, { timeout: 1000 });
  const result = vm.runInContext(`(() => {
    const chat=input.messages??[], chat_metadata=JSON.parse(JSON.stringify(input.header?.chat_metadata??{}));
    const getCurrentChatId=()=>input.origin;
    const env={user:input.user??'旅人',char:input.char??'角色',description:input.description??''};
    const getInstructMacros=()=>[],getVariableMacros=()=>[];
    const absent=()=>({regex:/(?!)/g,replace:()=>''});
    const getDiceRollMacro=absent,getTimeDiffMacro=absent,getBannedWordsMacro=absent;
    let entropyDraw=0;
    const seedrandom=(seed,options)=>options?.entropy?()=>input.draws?.[entropyDraw++ % input.draws.length]??0.5:module.exports(seed,options);
    const uuidv4=()=> 'fixed-qa-nonce',MacrosParser={populateEnv(){},sanitizeMacroValue:value=>value==null?'':String(value)};
    ${actual}
    const seed=String(getChatIdHash());
    return {seed,rawHash:getStringHash(input.text),expected:evaluateMacros(input.text,env,input.escape?sanitizeRegexMacro:undefined)};
  })()`, sandbox, { timeout: 1000 });
  for (const key of ["seed", "rawHash", "expected"])
    if (mode === "--write") row[key] = result[key];
    else assert.equal(result[key], row[key], row.name + "/" + key);
}
if (mode === "--write") await writeFile(fixturePath, JSON.stringify(fixture, null, 2) + "\n");
console.log(JSON.stringify({source:fixture.source,cases:fixture.cases.length,actualUpstreamFunctions:13,seedrandomVersion:"3.0.5",passed:true}));
