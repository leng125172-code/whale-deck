import assert from "node:assert/strict";
import {
  prepareInstalledCardImport,
  importInstalledWorldBookCard,
} from "./installed_tavern_character_worldbook.mjs";

// Run after the existing Persona/conversion proofs for a synthetic owner in an isolated installed guest.
// All writes go through the product UI; captured responses provide status/URL, persistent GETs provide data.
export async function verifyInstalledIdentityMacros({
  page,
  read,
  lab,
  expect,
}) {
  const returnUrl = page.url(),
    origin = new URL(returnUrl).origin;
  const personasPath = "/api/v1/tavern/personas",
    promptsPath = "/api/v1/tavern/prompts";
  const initial = await read(page, personasPath),
    initialPrompts = await read(page, promptsPath);
  assert.equal(initial.status, 200);
  assert.equal(initialPrompts.status, 200);
  const user = "实装宏使用者",
    roleName = "实装基础宏角色";
  const card = {
    spec: "chara_card_v2",
    spec_version: "2.0",
    data: {
      name: roleName,
      description: "{{char}}介绍{{user}}",
      personality: "沉静",
      scenario: "茶馆",
      first_mes: "",
      mes_example: "样例{{user}}→{{char}}",
      system_prompt: "独立主提示{{char}}",
      post_history_instructions: "独立结尾{{user}}",
      character_version: "macro-v1",
      creator_notes: "Notes {{char}}",
      extensions: {
        depth_prompt: { prompt: "深度{{char}}", depth: 4, role: "system" },
      },
      character_book: {
        name: "实装基础宏书",
        extensions: {},
        entries: [
          {
            id: 0,
            keys: ["{{user}}"],
            content: "macro-private-body",
            enabled: true,
            insertion_order: 100,
          },
          {
            id: 1,
            keys: ["{{char}}"],
            content: "macro-private-body",
            enabled: true,
            insertion_order: 101,
          },
          {
            id: 2,
            keys: ["{{getvar::installed-identity}}"],
            content: "macro-private-body",
            enabled: true,
            insertion_order: 102,
          },
        ],
      },
    },
  };
  await page.goto(origin + "/ai/characters");
  await prepareInstalledCardImport({ page, expect });
  const role = await importInstalledWorldBookCard({
    page,
    read,
    expect,
    expectedName: roleName,
    file: {
      name: "installed-identity-macros.json",
      mimeType: "application/json",
      buffer: Buffer.from(JSON.stringify(card)),
    },
  });
  const rolePath = "/api/v1/tavern/characters/" + role.id;
  await page
    .getByRole("button", { name: "提取内嵌世界书", exact: true })
    .click();
  const extraction = page.getByRole("dialog", {
    name: "提取内嵌世界书",
    exact: true,
  });
  await extraction
    .getByLabel("提取后的世界书名称", { exact: true })
    .fill("实装基础宏提取书");
  await extraction
    .getByText("确认新建世界书并设为主书", { exact: true })
    .click();
  const extracting = page.waitForResponse(
    (response) =>
      response.request().method() === "POST" &&
      new URL(response.url()).pathname === rolePath + "/embedded-worldbook",
  );
  await extraction
    .getByRole("button", { name: "确认提取世界书", exact: true })
    .click();
  assert.equal((await extracting).status(), 200);
  await extraction
    .getByText("世界书已新建并设为角色主书。原角色文字和附加连接已保留。", {
      exact: true,
    })
    .waitFor();
  await extraction.getByRole("button", { name: "关闭", exact: true }).click();
  const binding = await read(
    page,
    "/api/v1/tavern/worldbooks/bindings/character/" + role.id,
  );
  assert.equal(binding.status, 200);
  const bookId = binding.data.primaryBookId;
  assert.ok(bookId);
  assert.deepEqual(binding.data.bookIds, [bookId]);
  await page.goto(origin + "/ai/chat?characterId=" + role.id);
  await page.getByLabel("新聊天标题", { exact: true }).fill("基础身份宏实装");
  await page.getByRole("button", { name: "新建聊天", exact: true }).click();
  const record = page.getByRole("region", { name: "聊天记录", exact: true });
  await record
    .getByRole("heading", { name: "基础身份宏实装", exact: true })
    .waitFor();
  const chatPath =
    "/api/v1/ai/conversations/" +
    new URL(page.url()).pathname.split("/").at(-1);
  const ownPersona = await addInstalledIdentityPersona({
    page,
    read,
    expect,
    initial: initial.data,
    name: user,
    description: "{{user}}认识{{char}}",
  });
  const keys = [
    "{{user}}",
    "{{char}}",
    "{{description}}",
    "{{personality}}",
    "{{scenario}}",
    "{{persona}}",
    "{{mesExamplesRaw}}",
    "{{charVersion}}",
    "{{char_version}}",
    "{{charDepthPrompt}}",
    "{{creatorNotes}}",
    "{{charPrompt}}",
    "{{charInstruction}}",
    "{{charJailbreak}}",
    "<USER>",
    "<BOT>",
    "<CHAR>",
    "{{newline}}",
    "a\n{{trim}}\nb",
    "{{noop}}",
    "{{reverse:ab😀}}",
    // HTML textarea values normalize CRLF to LF. Keep the UI fixture equal
    // to the actual submitted text; CRLF semantics are covered by native/API QA.
    "x{{//ignored\nline}}y",
    "{{random:only}}",
    "{{pick:fixed}}",
    "{{pick::}}",
    "{{getvar::installed-identity}}",
    "{{lastMessage}}",
    "{{lastMessageId}}",
    "{{lastUserMessage}}",
    "{{lastCharMessage}}",
    "{{lastSwipeId}}",
    "{{currentSwipeId}}",
    "{{allChatRange}}",
  ];
  const rawAuxiliary = keys.join("|");
  const expectedAuxiliary = [
    user,
    roleName,
    roleName + "介绍" + user,
    "沉静",
    "茶馆",
    user + "认识" + roleName,
    "样例" + user + "→" + roleName,
    "macro-v1",
    "macro-v1",
    "深度" + roleName,
    "Notes " + roleName,
    "独立主提示" + roleName,
    "独立结尾" + user,
    "独立结尾" + user,
    user,
    roleName,
    roleName,
    "\n",
    "ab",
    "",
    "😀ba",
    "xy",
    "only",
    "fixed",
    ":",
    "{{getvar::installed-identity}}",
    "{{char}}",
    "0",
    "{{char}}",
    "",
    "",
    "NaN",
    "0-0",
  ].join("|");
  await savePrompts(rawAuxiliary, true, true);
  const posting = page.waitForResponse(
    (response) =>
      response.request().method() === "POST" &&
      new URL(response.url()).pathname === chatPath + "/messages",
  );
  await record.getByLabel("发言", { exact: true }).fill("{{char}}");
  await record.getByRole("button", { name: "保存发言", exact: true }).click();
  assert.equal((await posting).status(), 200);
  const inspecting = page.waitForResponse(
    (response) =>
      response.request().method() === "GET" &&
      new URL(response.url()).pathname === chatPath + "/context",
  );
  await record
    .getByRole("button", { name: "检查基础上下文", exact: true })
    .click();
  const response = await inspecting;
  assert.equal(response.status(), 200);
  const url = new URL(response.url()),
    inspected = await read(page, url.pathname + url.search);
  assert.equal(inspected.status, 200);
  const context = inspected.data;
  assert.equal(context.macroProfile, "identity-history-text-time-choice-v1");
  assert.equal(context.unresolvedMacroItems, 1);
  assert.equal(context.personaId, ownPersona.id);
  assert.equal(
    context.items.find((item) => item.kind === "prompt.auxiliary").content,
    expectedAuxiliary,
  );
  assert.equal(
    context.items.find((item) => item.kind === "character.main-prompt").content,
    "独立主提示" + roleName,
  );
  assert.equal(
    context.items.find((item) => item.kind === "character.post-history")
      .content,
    "独立结尾" + user,
  );
  assert.equal(
    context.items.find((item) => item.kind === "persona.description").content,
    user + "认识" + roleName,
  );
  assert.deepEqual(
    context.items
      .filter((item) => item.kind === "history")
      .map((item) => [item.content, item.name]),
    [["{{char}}", user]],
  );
  assert.equal(
    context.items.reduce((sum, item) => sum + item.textTokens, 0),
    context.textTokens,
  );
  const region = record.getByRole("region", {
    name: "基础上下文检查",
    exact: true,
  });
  await region.getByText(expectedAuxiliary, { exact: true }).waitFor();
  await region
    .getByText("1 个配置项目仍含未处理的宏，当前结果不是完整模型提示词。", {
      exact: true,
    })
    .waitFor();
  await page.setViewportSize({ width: 390, height: 844 });
  assert.equal(
    await page.evaluate(
      () => document.documentElement.scrollWidth <= innerWidth,
    ),
    true,
  );
  await page.screenshot({
    path: lab + "/installed-identity-macros-390-dark.png",
    fullPage: true,
  });
  const scanning = page.waitForResponse(
    (reply) =>
      reply.request().method() === "GET" &&
      new URL(reply.url()).pathname === chatPath + "/worldbook-scan",
  );
  await region
    .getByRole("button", { name: "检查已保存世界书关键词", exact: true })
    .click();
  const scanResponse = await scanning;
  assert.equal(scanResponse.status(), 200);
  const scanUrl = new URL(scanResponse.url()),
    scanned = await read(page, scanUrl.pathname + scanUrl.search);
  assert.equal(scanned.status, 200);
  const decisions = scanned.data.items
    .filter((item) => item.bookId === bookId)
    .sort((a, b) => a.uid - b.uid);
  assert.deepEqual(
    decisions.map((item) => [item.uid, item.status]),
    [
      [0, "matched"],
      [1, "no-match"],
      [2, "requires-macros"],
    ],
  );
  assert.equal(scanned.data.activationEvaluated, false);
  assert.equal(scanned.data.promptApplied, false);
  assert.ok(decisions.every((item) => !("content" in item)));
  const exported = await read(page, rolePath + "/card"),
    storedBook = await read(page, "/api/v1/tavern/worldbooks/" + bookId);
  assert.equal(exported.status, 200);
  assert.equal(storedBook.status, 200);
  assert.equal(exported.data.data.description, card.data.description);
  assert.equal(exported.data.data.system_prompt, card.data.system_prompt);
  assert.deepEqual(
    storedBook.data.draft.entries.map((item) => item.keys),
    [["{{user}}"], ["{{char}}"], ["{{getvar::installed-identity}}"]],
  );
  assert.equal(
    (await read(page, promptsPath)).data.draft.auxiliary,
    rawAuxiliary,
  );
  assert.equal(
    (await read(page, personasPath)).data.draft.personas.find(
      (item) => item.id === ownPersona.id,
    ).description,
    "{{user}}认识{{char}}",
  );
  await page.setViewportSize({ width: 1440, height: 900 });
  await savePrompts(
    initialPrompts.data.draft.auxiliary,
    initialPrompts.data.draft.preferCharacterMain,
    initialPrompts.data.draft.preferCharacterPostHistory,
  );
  assert.deepEqual(
    (await read(page, promptsPath)).data.draft,
    initialPrompts.data.draft,
  );
  await restoreInstalledIdentityPersona({
    page,
    read,
    expect,
    initial: initial.data,
    ownId: ownPersona.id,
  });
  assert.deepEqual(
    (await read(page, personasPath)).data.draft,
    initial.data.draft,
  );
  const saved = await read(page, chatPath);
  assert.equal(saved.status, 200);
  assert.deepEqual(
    saved.data.messages.map((item) => [item.text, item.identity.name]),
    [["{{char}}", user]],
  );
  await page.goto(returnUrl);
  await page.getByRole("region", { name: "聊天记录", exact: true }).waitFor();
  return {
    characterId: role.id,
    bookId,
    conversationId: saved.data.conversation.id,
    conversationVersion: saved.data.conversation.version,
    identityFieldAliases: 14,
    legacyIdentityTokens: 3,
    persistedHistoryMacros: 7,
    textSyntaxMacros: 5,
    choiceMacros: 3,
    rawConfigurationPreserved: true,
    savedHistoryLiteral: true,
    unresolvedMacrosReported: true,
    worldKeywordExpansion: true,
    restoredOriginalPrivateSettings: true,
    activationEvaluated: false,
    finalModelPromptVerified: false,
  };

  async function savePrompts(auxiliary, preferMain, preferPost) {
    return saveInstalledIdentityPromptSettings({
      page,
      expect,
      auxiliary,
      preferMain,
      preferPost,
    });
  }
}

export async function saveInstalledIdentityPromptSettings({
  page,
  expect,
  auxiliary,
  preferMain,
  preferPost,
}) {
  await page.getByRole("button", { name: "提示词设置", exact: true }).click();
  const dialog = page.getByRole("dialog", {
    name: "我的提示词设置",
    exact: true,
  });
  const input = dialog
    .getByLabel("辅助提示词", { exact: true })
    .and(dialog.locator(':enabled:not([aria-disabled="true"])'));
  await input.fill(auxiliary);
  for (const [label, checked] of [
    ["优先使用角色卡主提示词", !!preferMain],
    ["优先使用角色卡历史后指令", !!preferPost],
  ]) {
    const checkbox = dialog.getByRole("checkbox", { name: label, exact: true });
    await expect(checkbox).toBeEnabled();
    if ((await checkbox.isChecked()) !== checked)
      await dialog.getByText(label, { exact: true }).click();
  }
  const pending = page.waitForResponse(
    (reply) =>
      reply.request().method() === "PUT" &&
      new URL(reply.url()).pathname === "/api/v1/tavern/prompts",
  );
  await dialog.getByRole("button", { name: "保存提示词", exact: true }).click();
  assert.equal((await pending).status(), 200);
  await dialog.waitFor({ state: "hidden" });
  await page.getByText("提示词设置已保存。", { exact: true }).waitFor();
}

export async function addInstalledIdentityPersona({
  page,
  read,
  expect,
  initial,
  name,
  description,
}) {
  assert.ok(
    initial.draft.personas.length < 64,
    "The synthetic owner needs room for one independent Persona",
  );
  assert.ok(!initial.draft.personas.some((item) => item.name === name));
  await page.getByRole("button", { name: /^我的 Persona/ }).click();
  const panel = page.getByRole("dialog", { name: "我的 Persona", exact: true });
  const index = initial.draft.personas.length + 1;
  await panel
    .getByRole("button", { name: "添加 Persona", exact: true })
    .click();
  await panel.getByLabel("Persona 名称 " + index, { exact: true }).fill(name);
  await panel
    .getByLabel("Persona 描述 " + index, { exact: true })
    .fill(description);
  await selectIdentityPersona(page, panel, name);
  await saveIdentityPersona(page, panel);
  await expect(
    page.getByRole("button", { name: "我的 Persona：" + name, exact: true }),
  ).toBeVisible();
  // The caller created this independent empty chat. Lock its identity explicitly so
  // an existing default/character identity cannot replace it on a transcript refresh.
  await page.getByRole("button", { name: /^我的 Persona/ }).click();
  await panel
    .getByRole("button", { name: "绑定当前聊天到已保存 Persona", exact: true })
    .click();
  await panel
    .getByRole("button", { name: "解除当前聊天绑定", exact: true })
    .waitFor();
  await panel
    .getByRole("button", { name: "暂时关闭并保留草稿", exact: true })
    .click();
  const current = await read(page, "/api/v1/tavern/personas");
  assert.equal(current.status, 200);
  const prior = new Set(initial.draft.personas.map((item) => item.id));
  const added = current.data.draft.personas.filter(
    (item) => !prior.has(item.id),
  );
  assert.equal(added.length, 1);
  assert.equal(added[0].name, name);
  assert.deepEqual(
    current.data.draft.personas.filter((item) => prior.has(item.id)),
    initial.draft.personas,
  );
  assert.deepEqual(
    {
      ...current.data.draft,
      personas: initial.draft.personas,
      activeId: initial.draft.activeId,
    },
    initial.draft,
  );
  assert.deepEqual(
    (current.data.worldBookBindings ?? []).filter((item) =>
      prior.has(item.personaId),
    ),
    initial.worldBookBindings ?? [],
  );
  assert.deepEqual(current.data.avatarIds ?? [], initial.avatarIds ?? []);
  return added[0];
}

export async function restoreInstalledIdentityPersona({
  page,
  read,
  expect,
  initial,
  ownId,
}) {
  const before = await read(page, "/api/v1/tavern/personas");
  assert.equal(before.status, 200);
  const index =
    before.data.draft.personas.findIndex((item) => item.id === ownId) + 1;
  assert.ok(index > 0);
  await page.getByRole("button", { name: /^我的 Persona/ }).click();
  const panel = page.getByRole("dialog", { name: "我的 Persona", exact: true });
  await panel
    .getByRole("button", { name: "移除此 Persona " + index, exact: true })
    .click();
  if (initial.draft.activeId !== null) {
    const name = initial.draft.personas.find(
      (item) => item.id === initial.draft.activeId,
    ).name;
    await selectIdentityPersona(page, panel, name);
  } else {
    const select = panel.locator(".el-select").filter({
      has: page.getByRole("combobox", { name: "当前 Persona", exact: true }),
    });
    await select.hover();
    const clear = select.locator(".el-select__clear");
    if (await clear.isVisible()) await clear.click();
  }
  await saveIdentityPersona(page, panel);
  const restored = await read(page, "/api/v1/tavern/personas");
  assert.equal(restored.status, 200);
  assert.deepEqual(restored.data.draft, initial.draft);
  assert.deepEqual(
    restored.data.worldBookBindings ?? [],
    initial.worldBookBindings ?? [],
  );
  assert.deepEqual(restored.data.avatarIds ?? [], initial.avatarIds ?? []);
  await expect(
    page.getByRole("button", { name: /^我的 Persona/ }),
  ).toBeEnabled();
}

async function selectIdentityPersona(page, panel, name) {
  const select = panel
    .getByRole("combobox", { name: "当前 Persona", exact: true })
    .and(panel.locator(':enabled:not([aria-disabled="true"])'));
  await select.focus();
  await select.press("ArrowDown");
  await page.getByRole("option", { name, exact: true }).click();
  await select.press("Escape");
}
async function saveIdentityPersona(page, panel) {
  const pending = page.waitForResponse(
    (response) =>
      response.request().method() === "PUT" &&
      new URL(response.url()).pathname === "/api/v1/tavern/personas",
  );
  await panel
    .getByRole("button", { name: "保存 Persona", exact: true })
    .click();
  assert.equal((await pending).status(), 200);
  await panel.waitFor({ state: "hidden" });
}
