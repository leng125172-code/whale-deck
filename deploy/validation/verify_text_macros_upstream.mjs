import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFile, writeFile } from "node:fs/promises";
import vm from "node:vm";

const [macrosPath, utilsPath, enginePath, fixturePath, mode] =
  process.argv.slice(2);
if (!fixturePath || (mode && mode !== "--write"))
  throw Error(
    "Provide pinned macros.js, utils.js, regex/engine.js, fixture JSON and optional --write.",
  );
const fixture = JSON.parse(await readFile(fixturePath, "utf8"));
assert.equal(fixture.source, "7e8663cd9c184a550b37238218bdd32c6efc68e9");
const [macros, utils, engine] = await Promise.all(
  [macrosPath, utilsPath, enginePath].map((path) => readFile(path, "utf8")),
);
assert.equal(
  createHash("sha256").update(macros).digest("hex"),
  fixture.macrosSha256,
);
assert.equal(
  createHash("sha256").update(utils).digest("hex"),
  fixture.utilsSha256,
);
assert.equal(
  createHash("sha256").update(engine).digest("hex"),
  fixture.engineSha256,
);
function extract(source, name) {
  const text = source.match(
    new RegExp(
      "^(?:export )?function " + name + "\\([^\\n]*\\) \\{[\\s\\S]*?^\\}",
      "m",
    ),
  )?.[0];
  assert.ok(text, name);
  return text.replace(/^export /, "");
}
const actual =
  [
    "evaluateMacros",
    "getLastMessageId",
    "getLastMessage",
    "getLastUserMessage",
    "getLastCharMessage",
    "getLastSwipeId",
    "getCurrentSwipeId",
  ]
    .map((name) => extract(macros, name))
    .join("\n") +
  "\n" +
  extract(utils, "escapeRegex") +
  "\n" +
  extract(engine, "sanitizeRegexMacro");
for (const row of fixture.cases) {
  const sandbox = vm.createContext({ input: row, console: { warn() {} } });
  const result = vm.runInContext(
    `(() => {
    const chat=input.messages??[],env={user:input.user??'旅人',char:input.char??'角色',description:input.description??''};
    const getInstructMacros=()=>[],getVariableMacros=()=>[];
    const absent=()=>({regex:/(?!)/g,replace:()=>''});
    const getDiceRollMacro=absent,getTimeDiffMacro=absent,getBannedWordsMacro=absent,getRandomReplaceMacro=absent,getPickReplaceMacro=absent;
    const uuidv4=()=> 'fixed-qa-nonce',MacrosParser={populateEnv(){},sanitizeMacroValue:value=>value==null?'':String(value)};
    ${actual}
    return evaluateMacros(input.text,env,input.escape?sanitizeRegexMacro:undefined);
  })()`,
    sandbox,
    { timeout: 1000 },
  );
  if (mode === "--write") row.expected = result;
  else assert.equal(result, row.expected, row.name);
}
if (mode === "--write")
  await writeFile(fixturePath, JSON.stringify(fixture, null, 2) + "\n");
console.log(
  JSON.stringify({
    source: fixture.source,
    cases: fixture.cases.length,
    actualUpstreamFunctions: 9,
    passed: true,
  }),
);
