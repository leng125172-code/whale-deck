import assert from 'node:assert/strict'

const endpoint = '/api/v1/tavern/worldbook-scan-settings'
const defaults = { recursive: false, maximumSteps: 0, minimumActivations: 0, minimumDepthMaximum: 0,
  budgetPercent: 25, budgetCap: 0, useGroupScoring: false, notifyOnOverflow: false }
const numbers = [['maximumSteps', '最大激活扫描步数'], ['minimumActivations', '最少激活条目数'],
  ['minimumDepthMaximum', '最少激活的最大扫描深度'], ['budgetPercent', '世界书预算比例（%）'], ['budgetCap', '世界书 token 预算上限']]
const flags = [['recursive', '启用世界书递归激活'], ['useGroupScoring', '默认启用包含组评分'], ['notifyOnOverflow', '世界书预算溢出时提示']]
const strategies = { 'character-first': '角色优先', 'global-first': '全局优先', evenly: '统一按插入顺序' }

export function normalizeInstalledWorldActivationSettings(draft) {
  assert.ok(draft && typeof draft === 'object' && !Array.isArray(draft))
  return { ...defaults, ...draft }
}

// All writes use the installed product UI. Readbacks use same-origin GETs; no model request is made.
export async function saveInstalledWorldActivationSettings({ page, read, expect, values }) {
  const origin = new URL(page.url()).origin
  const dialog = await open(page, expect)
  // Clear both mutually exclusive controls before adopting the requested rule.
  await fill(dialog, expect, '最大激活扫描步数', 0)
  await fill(dialog, expect, '最少激活条目数', 0)
  for (const [key, label] of numbers) {
    assert.equal(typeof values[key], 'number'); assert.ok(Number.isFinite(values[key]))
    await fill(dialog, expect, label, values[key])
  }
  for (const [key, label] of flags) {
    assert.equal(typeof values[key], 'boolean')
    const input = dialog.getByRole('checkbox', { name: label, exact: true })
    await expect(input).toBeEnabled()
    if (await input.isChecked() !== values[key]) await dialog.getByText(label, { exact: true }).click()
    await expect(input).toBeChecked({ checked: values[key] })
  }
  if (values.insertionStrategy !== undefined) {
    const label = strategies[values.insertionStrategy]; assert.ok(label)
    const select = dialog.getByRole('combobox', { name: '角色与全局世界书优先策略', exact: true })
    await expect(select).toBeEnabled(); await select.focus(); await select.press('ArrowDown')
    await page.getByRole('option', { name: label, exact: true }).click()
    if (await select.getAttribute('aria-expanded') === 'true') await select.press('Escape')
    await expect(select).toHaveAttribute('aria-expanded', 'false')
  }
  assert.equal(await dialog.getByRole('spinbutton', { name: '世界书预算比例（%）', exact: true }).evaluate(input => input.validity.valid), true)
  const button = dialog.getByRole('button', { name: '保存扫描设置', exact: true })
  await expect(button).toBeEnabled()
  const pending = page.waitForResponse(response => response.request().method() === 'PUT' && new URL(response.url()).pathname === endpoint)
  await button.click()
  const response = await pending
  assert.equal(new URL(response.url()).origin, origin); assert.equal(response.status(), 200)
  assert.ok(response.headers()['cache-control']?.includes('no-store'))
  await dialog.getByText('世界书扫描设置已保存。', { exact: true }).waitFor()
  const stored = await read(page, endpoint); assert.equal(stored.status, 200)
  for (const key of [...numbers.map(item => item[0]), ...flags.map(item => item[0])]) assert.deepEqual(stored.data.draft[key], values[key])
  if (values.insertionStrategy !== undefined) assert.equal(stored.data.draft.insertionStrategy, values.insertionStrategy)
  await dialog.getByRole('button', { name: '关闭', exact: true }).click(); await expect(dialog).toBeHidden()
  return stored.data
}

export async function verifyInstalledWorldActivationSettings({ page, read, expect, lab }) {
  const returnUrl = page.url(), origin = new URL(returnUrl).origin
  const initial = await read(page, endpoint); assert.equal(initial.status, 200)
  const original = normalizeInstalledWorldActivationSettings(initial.data.draft)
  const desired = { ...original, recursive: true, maximumSteps: 0, minimumActivations: 2,
    minimumDepthMaximum: 7, budgetPercent: 12.5, budgetCap: 31, useGroupScoring: true, notifyOnOverflow: true }
  await page.goto(origin + '/ai/worlds')
  let dialog = await open(page, expect)
  await fill(dialog, expect, '最大激活扫描步数', 4)
  await fill(dialog, expect, '最少激活条目数', 2)
  await expect(dialog.getByText('最大步数与最少激活数不能同时大于 0。请将其中一项设为 0 后保存。', { exact: true })).toBeVisible()
  await expect(dialog.getByRole('button', { name: '保存扫描设置', exact: true })).toBeDisabled()
  await dialog.getByRole('spinbutton', { name: '最少激活条目数', exact: true }).press('Enter')
  assert.equal((await read(page, endpoint)).data.version, initial.data.version)
  const saved = await saveInstalledWorldActivationSettings({ page, read, expect, values: desired })
  assert.equal(saved.version, initial.data.version + 1); assert.deepEqual(saved.draft, desired)
  await page.reload(); dialog = await open(page, expect)
  for (const [key, label] of numbers) assert.equal(Number(await dialog.getByRole('spinbutton', { name: label, exact: true }).inputValue()), desired[key])
  for (const [key, label] of flags) await expect(dialog.getByRole('checkbox', { name: label, exact: true })).toBeChecked({ checked: desired[key] })
  await fill(dialog, expect, '世界书 token 预算上限', 47)
  await dialog.getByRole('button', { name: '关闭', exact: true }).click()
  await expect(dialog).toBeHidden()
  dialog = await open(page, expect)
  await expect(dialog.getByRole('spinbutton', { name: '世界书 token 预算上限', exact: true })).toHaveValue('47')
  assert.equal((await read(page, endpoint)).data.version, saved.version)
  await dialog.getByRole('button', { name: '重新读取并放弃扫描草稿', exact: true }).click()
  await expect(dialog.getByRole('spinbutton', { name: '世界书 token 预算上限', exact: true })).toHaveValue('31')
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  const width = page.viewportSize().width
  await page.screenshot({ path: lab + '/installed-world-activation-settings-' + width + '.png' })
  const restored = await saveInstalledWorldActivationSettings({ page, read, expect, values: original })
  assert.deepEqual(restored.draft, original); assert.equal(restored.version, saved.version + 1)
  await page.goto(returnUrl)
  if (new URL(returnUrl).pathname.startsWith('/ai/chat')) await page.getByRole('region', { name: '聊天记录', exact: true }).waitFor()
  return { settingsPath: endpoint, originalVersion: initial.data.version, savedVersion: saved.version, restoredVersion: restored.version,
    configurationPersisted: true, conflictBlocksWrite: true, fractionalBudgetSaved: true, reloadPreserved: true,
    closeRetainsDraft: true, rereadDiscardsDraft: true, originalDraftRestored: true,
    runtimeActivationVerified: false, finalModelPromptVerified: false, completePermissionsVerified: false }
}

async function open(page, expect) {
  const dialog = page.getByRole('dialog', { name: '世界书扫描设置', exact: true })
  if (!await dialog.isVisible()) await page.getByRole('button', { name: '世界书扫描设置', exact: true }).click()
  await expect(dialog).toBeVisible()
  await expect(dialog.getByRole('spinbutton', { name: '最大激活扫描步数', exact: true })).toBeEnabled()
  return dialog
}
async function fill(dialog, expect, label, value) {
  const input = dialog.getByRole('spinbutton', { name: label, exact: true })
  await expect(input).toBeEnabled(); await input.fill(String(value)); await input.press('Tab')
}
