import { expect, test, type Page } from '@playwright/test'
import { mkdir, readFile } from 'node:fs/promises'
import { bindingFixture, chooseBinding, saveBinding } from './fixtures/worldbookBindings'
import type { TavernPersonaSettings, TavernPersonaSelection } from '../src/services/tavernPersonas'
import type { TavernPromptSettings } from '../src/services/tavernPrompts'
import type { TavernTemplateSettings } from '../src/services/tavernTemplates'
import type {
  TavernAuthorNoteSettings,
  TavernChatAuthorNote,
  TavernCharacterAuthorNoteSettings,
} from '../src/services/tavernAuthorNotes'
import type { TavernRegexSettings, TavernRegexScript } from '../src/services/tavernRegex'
import type {
  TavernBranchKind,
  TavernChatMessage,
  TavernConversation,
} from '../src/services/tavernConversations'

function emptyTemplateSettings(): TavernTemplateSettings {
  return {
    version: 0,
    draft: {
      context: {
        storyString: '{{description}}',
        chatStart: '***',
        exampleSeparator: '***',
        useStopStrings: true,
        namesAsStopStrings: true,
        storyStringPosition: 0,
        storyStringRole: 'system',
        storyStringDepth: 1,
      },
      instruct: {
        inputSequence: '',
        inputSuffix: '',
        outputSequence: '',
        outputSuffix: '',
        systemSequence: '',
        systemSuffix: '',
        firstInputSequence: '',
        lastInputSequence: '',
        firstOutputSequence: '',
        lastOutputSequence: '',
        lastSystemSequence: '',
        storyStringPrefix: '',
        storyStringSuffix: '',
        stopSequence: '',
        userAlignmentMessage: '',
        enabled: true,
        wrap: true,
        macro: true,
        systemSameAsUser: false,
        skipExamples: false,
        sequencesAsStopStrings: true,
        namesBehavior: 'force',
      },
      systemPrompt: { content: '', postHistory: '' },
      systemPromptEnabled: false,
      systemPromptPresets: [],
      systemPromptPresetId: null,
      contextPresets: [],
      instructPresets: [],
      contextPresetId: null,
      instructPresetId: null,
    },
  } as TavernTemplateSettings
}

for (const width of [390, 1440]) {
  test(`legacy Instruct migration preserves active templates and requires explicit loading at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 900 })
    await fixture(page, true)
    const sourceId = 'fa8282cf-3510-4e95-89f1-d4ac2bc98b02'
    const source =
      '{"name":"Legacy","input_sequence":"I","system_prompt":"旧系统\\n{{char}} 🤍","vendor":{"n":900719925474099312345}}'
    let stored = emptyTemplateSettings(),
      failure = 0,
      migrations = 0
    stored.version = 1
    stored.draft.instructPresets = [
      { id: sourceId, name: 'Legacy', definition: structuredClone(stored.draft.instruct), source },
    ]
    const original = structuredClone(stored.draft)
    await page.route('**/api/v1/tavern/templates', (route) => {
      if (route.request().method() === 'PUT') {
        const input = route.request().postDataJSON()
        expect(input.expectedVersion).toBe(stored.version)
        stored = { version: stored.version + 1, draft: input.draft }
      }
      return route.fulfill({ json: stored })
    })
    await page.route(
      '**/api/v1/tavern/templates/presets/instruct/*/migrate-system-prompt',
      (route) => {
        expect(route.request().method()).toBe('POST')
        const input = route.request().postDataJSON()
        expect(input.expectedVersion).toBe(stored.version)
        if (failure) return route.fulfill({ status: failure, json: {} })
        migrations++
        stored = {
          version: stored.version + 1,
          draft: {
            ...stored.draft,
            systemPromptPresets: [
              ...stored.draft.systemPromptPresets,
              {
                id: input.id,
                name: input.name,
                definition: { content: '旧系统\n{{char}} 🤍', postHistory: '' },
              },
            ],
          },
        }
        return route.fulfill({ json: stored })
      },
    )
    await page.goto('/ai/chat?characterId=' + characterId)
    await page.getByRole('button', { name: '上下文模板', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '私有上下文与 Instruct 模板', exact: true })
    const chooseSource = async () => {
      await dialog.getByRole('tab', { name: 'Instruct', exact: true }).click()
      const select = dialog.getByRole('combobox', {
        name: '选择预设（载入会替换上方当前模板草稿）',
        exact: true,
      })
      await select.focus()
      await select.press('ArrowDown')
      await page.getByRole('option', { name: 'Legacy', exact: true }).click()
    }
    await chooseSource()
    const preview = dialog.getByLabel('旧系统提示词预览', { exact: true })
    await expect(preview).toHaveValue('旧系统\n{{char}} 🤍')
    await expect(preview).toHaveAttribute('readonly', '')
    await dialog.getByLabel('迁移后的系统预设名称', { exact: true }).fill('独立系统')
    const migrate = dialog.getByRole('button', { name: '迁移为新系统预设', exact: true })
    await dialog.getByLabel('输出序列', { exact: true }).fill('未保存的序列')
    await expect(migrate).toBeDisabled()
    await dialog.getByLabel('输出序列', { exact: true }).fill('')
    failure = 409
    await migrate.click()
    await expect(dialog.getByRole('alert')).toContainText('当前草稿已保留')
    await expect(dialog.getByLabel('迁移后的系统预设名称', { exact: true })).toHaveValue('独立系统')
    expect(migrations).toBe(0)
    failure = 0
    await preview.scrollIntoViewIfNeeded()
    await dialog.screenshot({ path: testInfo.outputPath('legacy-system-preview.png') })
    await migrate.click()
    await expect(
      dialog.getByRole('tab', { name: '系统提示词 / Text', exact: true }),
    ).toHaveAttribute('aria-selected', 'true')
    await expect(
      dialog.getByRole('checkbox', { name: '启用 Text 系统提示词', exact: true }),
    ).not.toBeChecked()
    await expect(dialog.getByLabel('Text 系统提示词正文', { exact: true })).toHaveValue('')
    expect({ ...stored.draft, systemPromptPresets: [] }).toEqual(original)
    expect(migrations).toBe(1)
    await expect(dialog.getByLabel('预设名称', { exact: true })).toHaveValue('独立系统')
    await dialog.getByRole('button', { name: '载入所选预设', exact: true }).click()
    await expect(
      dialog.getByRole('checkbox', { name: '启用 Text 系统提示词', exact: true }),
    ).toBeChecked()
    await expect(dialog.getByLabel('Text 系统提示词正文', { exact: true })).toHaveValue(
      '旧系统\n{{char}} 🤍',
    )
    await dialog.getByLabel('Text 系统提示词正文', { exact: true }).scrollIntoViewIfNeeded()
    await dialog.screenshot({ path: testInfo.outputPath('legacy-system-loaded.png') })
    expect(stored.draft.systemPromptEnabled).toBe(false)
    await dialog.getByRole('button', { name: '保存设置', exact: true }).click()
    await expect(dialog).toBeHidden()
    expect(stored.draft.systemPromptEnabled).toBe(true)
    expect(stored.draft.instructPresets[0]!.source).toBe(source)
    await page.getByRole('button', { name: '上下文模板', exact: true }).click()
    await chooseSource()
    failure = 403
    await migrate.click()
    await expect(dialog).toBeHidden()
    await expect(page.getByText('旧系统提示词预览', { exact: true })).toHaveCount(0)
    expect(migrations).toBe(1)
  })
}

for (const width of [390, 1440]) {
  test(`built-in preset catalog imports private copies without activation at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 900 })
    await fixture(page, true)
    const manifest = JSON.parse(
      await readFile(
        '../src/WhaleDeck.Infrastructure/Vendor/SillyTavern/template-catalog.json',
        'utf8',
      ),
    ) as {
      revision: string
      entries: {
        id: string
        kind: 'context' | 'instruct' | 'sysprompt'
        name: string
        path: string
        sha256: string
      }[]
    }
    const entries = manifest.entries.map(({ id, kind, name, path, sha256 }) => ({
      id,
      kind,
      name,
      path,
      sha256,
    }))
    expect(entries).toHaveLength(85)
    let stored = emptyTemplateSettings(),
      failure = 0
    let writes = 0
    await page.route('**/api/v1/tavern/templates', (route) => {
      if (route.request().method() === 'PUT') {
        const input = route.request().postDataJSON()
        expect(input.expectedVersion).toBe(stored.version)
        stored = { version: stored.version + 1, draft: input.draft }
      }
      return route.fulfill({ json: stored })
    })
    await page.route('**/api/v1/tavern/templates/catalog', (route) =>
      failure === 403
        ? route.fulfill({ status: 403, json: {} })
        : route.fulfill({ json: { revision: manifest.revision, entries } }),
    )
    await page.route('**/api/v1/tavern/templates/catalog/*/import?*', (route) => {
      const url = new URL(route.request().url()),
        id = url.pathname.split('/').at(-2)!
      expect(route.request().method()).toBe('POST')
      expect(Number(url.searchParams.get('expectedVersion'))).toBe(stored.version)
      const entry = entries.find((item) => item.id === id)!
      const list =
        entry.kind === 'context'
          ? stored.draft.contextPresets
          : entry.kind === 'instruct'
            ? stored.draft.instructPresets
            : stored.draft.systemPromptPresets
      expect(url.searchParams.get('replace')).toBe(
        list.some((item) => item.id === id) ? 'true' : 'false',
      )
      if (failure) return route.fulfill({ status: failure, json: {} })
      writes++
      const draft = structuredClone(stored.draft)
      if (entry.kind === 'context')
        draft.contextPresets = [
          {
            id,
            name: entry.name,
            definition: { ...draft.context, storyString: 'BUILTIN {{description}}' },
          },
        ]
      else if (entry.kind === 'instruct')
        draft.instructPresets = [
          { id, name: entry.name, definition: { ...draft.instruct, outputSequence: 'BUILTIN' } },
        ]
      else
        draft.systemPromptPresets = [
          {
            id,
            name: entry.name,
            definition: { content: 'SYS {{char}}', postHistory: 'END' },
            source: '{"vendor":{"n":900719925474099312345}}',
          },
        ]
      stored = { version: stored.version + 1, draft }
      return route.fulfill({ json: stored })
    })
    await page.goto('/ai/chat?characterId=' + characterId)
    await page.getByRole('button', { name: '上下文模板', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '私有上下文与 Instruct 模板', exact: true })
    await dialog.getByRole('button', { name: '读取内置预设目录', exact: true }).click()
    await expect(dialog).toContainText('目录共 85 份')
    const select = dialog.getByRole('combobox', { name: '当前分类的内置预设', exact: true })
    await select.click()
    await expect(page.getByRole('option')).toHaveCount(34)
    await page.getByRole('option', { name: 'ChatML', exact: true }).click()
    const add = dialog.getByRole('button', { name: '加入私有预设库', exact: true })
    await dialog.getByLabel('Story String 模板', { exact: true }).fill('unsaved')
    await expect(add).toBeDisabled()
    await dialog.getByRole('button', { name: '重新加载模板', exact: true }).click()
    await select.click()
    await page.getByRole('option', { name: 'ChatML', exact: true }).click()
    await add.click()
    await expect.poll(() => stored.draft.contextPresets.length).toBe(1)
    const replace = dialog.getByRole('button', { name: '用内置版本替换已有私有副本', exact: true })
    await expect(replace).toBeEnabled()
    await expect(add).toBeDisabled()
    await expect(dialog.getByLabel('Story String 模板', { exact: true })).toHaveValue(
      '{{description}}',
    )
    expect(stored.draft.contextPresetId).toBeNull()
    expect(stored.draft.contextPresets).toHaveLength(1)
    failure = 409
    await replace.click()
    await expect(dialog.getByRole('alert')).toContainText('当前草稿已保留')
    expect(writes).toBe(1)
    failure = 0
    await replace.click()
    await expect.poll(() => writes).toBe(2)
    await expect(replace).toBeEnabled()
    expect(writes).toBe(2)
    expect(stored.draft.contextPresets).toHaveLength(1)
    await select.scrollIntoViewIfNeeded()
    await dialog.screenshot({ path: testInfo.outputPath('builtin-context.png') })
    await dialog.getByRole('tab', { name: 'Instruct', exact: true }).click()
    await select.click()
    await expect(page.getByRole('option')).toHaveCount(38)
    await page.getByRole('option', { name: 'ChatML', exact: true }).click()
    failure = 413
    await add.click()
    await expect(dialog.getByRole('alert')).toContainText('超出预算')
    expect(stored.version).toBe(2)
    failure = 0
    await add.click()
    await expect.poll(() => stored.draft.instructPresets.length).toBe(1)
    await expect(replace).toBeEnabled()
    await expect(add).toBeDisabled()
    expect(stored.draft.instructPresetId).toBeNull()
    expect(stored.draft.instruct.outputSequence).toBe('')
    await select.scrollIntoViewIfNeeded()
    await dialog.screenshot({ path: testInfo.outputPath('builtin-instruct.png') })
    await dialog.getByRole('tab', { name: '系统提示词 / Text', exact: true }).click()
    const enabled = dialog.getByRole('checkbox', { name: '启用 Text 系统提示词', exact: true })
    await expect(enabled).not.toBeChecked()
    await select.click()
    await expect(page.getByRole('option')).toHaveCount(13)
    await page.getByRole('option', { name: 'Actor', exact: true }).click()
    await add.click()
    await expect.poll(() => stored.draft.systemPromptPresets.length).toBe(1)
    await expect(replace).toBeEnabled()
    await expect(add).toBeDisabled()
    await expect(enabled).not.toBeChecked()
    await expect(dialog.getByLabel('Text 系统提示词正文', { exact: true })).toHaveValue('')
    expect(stored.draft.systemPromptPresetId).toBeNull()
    await dialog.getByRole('button', { name: '载入所选预设', exact: true }).click()
    await expect(enabled).toBeChecked()
    await expect(dialog.getByLabel('Text 系统提示词正文', { exact: true })).toHaveValue(
      'SYS {{char}}',
    )
    await dialog.getByLabel('Text 历史后指令', { exact: true }).fill('PRIVATE END')
    await dialog.getByLabel('预设名称', { exact: true }).fill('私有系统')
    await dialog.getByRole('button', { name: '更新所选预设与名称', exact: true }).click()
    await dialog.getByLabel('Text 系统提示词正文', { exact: true }).scrollIntoViewIfNeeded()
    await dialog.screenshot({ path: testInfo.outputPath('system-template.png') })
    await dialog.getByRole('button', { name: '保存设置', exact: true }).click()
    await expect(dialog).toBeHidden()
    expect(stored.draft.systemPromptEnabled).toBe(true)
    expect(stored.draft.systemPrompt.postHistory).toBe('PRIVATE END')
    expect(stored.draft.systemPromptPresets[0]!.source).toContain('900719925474099312345')
    expect(stored.draft.systemPromptPresets[0]!.name).toBe('私有系统')
    expect(stored.draft.context.storyString).toBe('{{description}}')
    await page.getByRole('button', { name: '上下文模板', exact: true }).click()
    await expect(dialog.getByLabel('Text 历史后指令', { exact: true })).toHaveValue('PRIVATE END')
    failure = 403
    await dialog.getByRole('button', { name: '读取内置预设目录', exact: true }).click()
    await expect(dialog).toBeHidden()
    expect(writes).toBe(4)
  })
  test(`private templates save presets and preserve conflicts at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 900 })
    await fixture(page, true)
    let stored = emptyTemplateSettings()
    let failure = 0
    await page.route('**/api/v1/tavern/templates', async (route) => {
      if (failure) return route.fulfill({ status: failure, json: { title: 'Rejected' } })
      if (route.request().method() === 'GET') return route.fulfill({ json: stored })
      const input = route.request().postDataJSON()
      expect(input.expectedVersion).toBe(stored.version)
      stored = { version: stored.version + 1, draft: input.draft }
      return route.fulfill({ json: stored })
    })
    const portable =
      '{"name":"上游 Context","story_string":"{{description}}","story_string_position":0,"vendor":{"n":900719925474099312345}}'
    await page.route('**/api/v1/tavern/templates/presets/**', async (route) => {
      const url = new URL(route.request().url()),
        id = url.pathname.split('/').at(-2)!
      expect(Number(url.searchParams.get('expectedVersion'))).toBe(stored.version)
      if (url.pathname.endsWith('/export'))
        return route.fulfill({ contentType: 'application/json', body: portable })
      expect(route.request().postData()).toBe(portable)
      stored = {
        version: stored.version + 1,
        draft: {
          ...stored.draft,
          contextPresets: [
            ...stored.draft.contextPresets,
            {
              id,
              name: '上游 Context',
              definition: { ...stored.draft.context, storyString: '{{description}}' },
              source: portable,
            },
          ],
        },
      }
      return route.fulfill({ json: stored })
    })
    await page.goto('/ai/chat?characterId=' + characterId)
    await page.getByRole('button', { name: '上下文模板', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '私有上下文与 Instruct 模板', exact: true })
    await expect(dialog.locator('.el-divider')).toHaveCount(2)
    await dialog.getByLabel('Story String 模板', { exact: true }).fill('私有模板 {{description}}')
    await dialog.getByLabel('预设名称', { exact: true }).fill('我的 Context')
    await dialog.getByRole('button', { name: '保存为新预设', exact: true }).click()
    await dialog.getByRole('button', { name: '保存设置', exact: true }).click()
    await expect(dialog).toBeHidden()
    expect(stored.draft.contextPresets).toHaveLength(1)
    expect(stored.draft.contextPresetId).toBe(stored.draft.contextPresets[0]!.id)
    await page.reload()
    await page.getByRole('button', { name: '上下文模板', exact: true }).click()
    await expect(dialog.getByLabel('Story String 模板', { exact: true })).toHaveValue(
      '私有模板 {{description}}',
    )
    const chooser = page.waitForEvent('filechooser')
    await dialog.screenshot({ path: testInfo.outputPath('context-templates.png') })
    await dialog.getByRole('button', { name: '导入为新预设', exact: true }).click()
    await (
      await chooser
    ).setFiles({
      name: 'context.json',
      mimeType: 'application/json',
      buffer: Buffer.from(portable),
    })
    await expect(
      dialog.getByRole('button', { name: '导出已保存的所选预设', exact: true }),
    ).toBeEnabled()
    const portableDownload = page.waitForEvent('download')
    await dialog.getByRole('button', { name: '导出已保存的所选预设', exact: true }).click()
    expect(await readFile((await (await portableDownload).path())!, 'utf8')).toBe(portable)
    expect(stored.draft.contextPresetId).not.toBe(stored.draft.contextPresets[1]!.id)
    const presetChoice = dialog.getByRole('combobox', {
      name: '选择预设（载入会替换上方当前模板草稿）',
      exact: true,
    })
    await presetChoice.focus()
    await presetChoice.press('ArrowDown')
    await page.getByRole('option', { name: '我的 Context', exact: true }).click()
    await dialog.getByLabel('Story String 模板', { exact: true }).fill('临时修改')
    await expect(dialog.getByRole('button', { name: '导入为新预设', exact: true })).toBeDisabled()
    await dialog.getByRole('button', { name: '载入所选预设', exact: true }).click()
    await expect(dialog.getByLabel('Story String 模板', { exact: true })).toHaveValue(
      '私有模板 {{description}}',
    )
    await dialog.getByRole('button', { name: '删除所选预设', exact: true }).click()
    await dialog.getByRole('tab', { name: 'Instruct', exact: true }).click()
    await dialog.getByLabel('输出序列', { exact: true }).fill('私有输出 {{char}}')
    await dialog.getByLabel('预设名称', { exact: true }).fill('我的 Instruct')
    await dialog.getByRole('button', { name: '保存为新预设', exact: true }).click()
    await dialog.getByLabel('预设名称', { exact: true }).fill('改名 Instruct')
    await dialog.getByRole('button', { name: '更新所选预设与名称', exact: true }).click()
    await dialog.screenshot({ path: testInfo.outputPath('instruct-templates.png') })
    const downloading = page.waitForEvent('download')
    await dialog.getByRole('button', { name: '导出模板草稿', exact: true }).click()
    const downloaded = await downloading
    const exported = JSON.parse(await readFile((await downloaded.path())!, 'utf8'))
    expect(exported.draft.contextPresets).toHaveLength(1)
    expect(exported.draft.contextPresets[0].source).toBe(portable)
    expect(exported.draft.instructPresets).toHaveLength(1)
    expect(exported.draft.instructPresets[0].name).toBe('改名 Instruct')
    expect(exported.draft.instructPresetId).toBe(exported.draft.instructPresets[0].id)
    exported.draft.context.storyString = '从文件导入 {{description}}'
    await dialog.getByLabel('WhaleDeck 模板草稿文件', { exact: true }).setInputFiles({
      name: 'templates.json',
      mimeType: 'application/json',
      buffer: Buffer.from(JSON.stringify(exported)),
    })
    await dialog.getByRole('tab', { name: 'Context / Story', exact: true }).click()
    await expect(dialog.getByLabel('Story String 模板', { exact: true })).toHaveValue(
      '从文件导入 {{description}}',
    )
    await dialog.getByRole('button', { name: '保存设置', exact: true }).click()
    await expect(dialog).toBeHidden()
    expect(stored.draft.instruct.outputSequence).toBe('私有输出 {{char}}')
    expect(stored.draft.instructPresetId).toBe(exported.draft.instructPresetId)
    await page.getByRole('button', { name: '上下文模板', exact: true }).click()
    await dialog.getByLabel('Story String 模板', { exact: true }).fill('保留冲突草稿')
    failure = 409
    await dialog.getByRole('button', { name: '保存设置', exact: true }).click()
    await expect(dialog.getByRole('alert')).toContainText('当前草稿已保留')
    await expect(dialog.getByLabel('Story String 模板', { exact: true })).toHaveValue(
      '保留冲突草稿',
    )
    failure = 413
    await dialog.getByRole('button', { name: '保存设置', exact: true }).click()
    await expect(dialog.getByRole('alert')).toContainText('超出预算')
    failure = 403
    await dialog.getByRole('button', { name: '重新加载模板', exact: true }).click()
    await expect(dialog).toBeHidden()
    expect(stored.version).toBe(3)
  })
}

test.describe('captured macro time', () => {
  test.use({ timezoneId: 'America/New_York', locale: 'en-US' })
  for (const width of [390, 768, 1440])
    test(`shows the server time and clears it after revocation at ${width}px`, async ({
      page,
    }, testInfo) => {
      await page.setViewportSize({ width, height: 900 })
      await fixture(page, true)
      let revoked = false
      let calls = 0
      await page.route('**/api/v1/ai/conversations/*/context?*', async (route) => {
        if (revoked) return route.fulfill({ status: 403, json: {} })
        const query = new URL(route.request().url()).searchParams
        expect(query.get('timeZoneId')).toBe('America/New_York')
        expect(query.get('locale')).toBe('en-US')
        expect(query.has('now')).toBe(false)
        calls++
        return route.fulfill({
          json: {
            conversationId: new URL(route.request().url()).pathname.split('/').at(-2),
            conversationVersion: Number(query.get('expectedVersion')),
            characterId,
            characterVersion: 1,
            tokenizer: query.get('tokenizer'),
            maximumTextTokens: 8192,
            textTokens: 4,
            fitsTextBudget: true,
            excludedMessages: 0,
            snapshotHash: 'c'.repeat(64),
            macroProfile: 'identity-history-text-time-choice-v1',
            macroTime: {
              now: '2024-03-10T06:59:59.123+00:00',
              timeZoneId: 'America/New_York',
              locale: 'en',
            },
            unresolvedMacroItems: 0,
            items: [
              {
                kind: 'prompt.auxiliary',
                role: 'system',
                content: '2024-03-10 01:59',
                textTokens: 4,
                messageId: null,
              },
            ],
          },
        })
      })
      await page.goto('/ai/chat?characterId=' + characterId)
      await page.getByLabel('新聊天标题', { exact: true }).fill('同一时间检查')
      await page.getByRole('button', { name: '新建聊天', exact: true }).click()
      await page.getByRole('button', { name: '检查基础上下文', exact: true }).click()
      const panel = page.getByRole('region', { name: '基础上下文检查', exact: true })
      const time = panel.getByLabel('宏时间快照', { exact: true })
      await expect(time).toContainText('2024-03-10T06:59:59.123+00:00')
      await expect(time).toContainText('America/New_York')
      await expect(time.locator('time')).toHaveAttribute(
        'datetime',
        '2024-03-10T06:59:59.123+00:00',
      )
      await expect(panel.getByText('2024-03-10 01:59', { exact: true })).toBeVisible()
      await expect(panel.getByText(/使用服务端捕获的同一时间/)).toBeVisible()
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
        true,
      )
      await page.screenshot({
        path: testInfo.outputPath('captured-time-' + width + '.png'),
        fullPage: true,
      })
      expect(calls).toBe(1)
      revoked = true
      await page.getByRole('button', { name: '检查基础上下文', exact: true }).click()
      await expect(page.getByLabel('宏时间快照', { exact: true })).toHaveCount(0)
      await expect(panel).toHaveCount(0)
    })
})

test('installed identity macro helper saves and restores prompt settings through the closing product dialog', async ({
  page,
}) => {
  await fixture(page, true)
  const original = {
    main: '保留主提示',
    auxiliary: '保留辅助提示',
    postHistory: '保留结尾',
    modules: [],
    preferCharacterMain: false,
    preferCharacterPostHistory: false,
  }
  let current: TavernPromptSettings = { version: 4, draft: structuredClone(original) }
  let writes = 0
  await page.route('**/api/v1/tavern/prompts', async (route) => {
    if (route.request().method() === 'GET') return route.fulfill({ json: current })
    const command = route.request().postDataJSON()
    expect(command.expectedVersion).toBe(current.version)
    expect(command.draft.main).toBe(original.main)
    expect(command.draft.postHistory).toBe(original.postHistory)
    expect(command.draft.modules).toEqual(original.modules)
    current = { version: current.version + 1, draft: command.draft }
    writes++
    return route.fulfill({ json: current })
  })
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('宏脚本提示词保存')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const { saveInstalledIdentityPromptSettings } =
    await import('../../deploy/validation/installed_tavern_identity_macros.mjs')
  await saveInstalledIdentityPromptSettings({
    page,
    expect,
    auxiliary: '{{user}}|{{char}}|{{getvar::unresolved}}',
    preferMain: true,
    preferPost: true,
  })
  expect(current.draft.auxiliary).toBe('{{user}}|{{char}}|{{getvar::unresolved}}')
  expect(current.draft.preferCharacterMain).toBe(true)
  expect(current.draft.preferCharacterPostHistory).toBe(true)
  await saveInstalledIdentityPromptSettings({
    page,
    expect,
    auxiliary: original.auxiliary,
    preferMain: false,
    preferPost: false,
  })
  expect(current.draft).toEqual(original)
  expect(writes).toBe(2)
})

for (const existing of [false, true])
  test(`installed identity Persona helper restores ${existing ? 'an existing world-book identity' : 'an empty original configuration'}`, async ({
    page,
  }) => {
    const control = await fixture(page, true)
    const id = '7e273940-99d8-474c-84c8-289ac4371fc7'
    const original: TavernPersonaSettings = {
      version: 7,
      draft: {
        personas: existing
          ? [
              {
                id,
                name: '已有世界书连接者',
                title: '原始标题',
                description: '原始 {{char}} 描述',
                position: 'prompt',
                depth: 4,
                role: 'system',
              },
            ]
          : [],
        activeId: existing ? id : null,
        defaultId: existing ? id : null,
        characterConnections: existing ? [{ characterId, personaId: id }] : [],
        allowMultipleCharacterConnections: true,
        autoLock: false,
      },
      avatarIds: [],
      worldBookBindings: existing
        ? [{ personaId: id, version: 3, bookId: 'b74da999-de88-45af-9f4f-419916f834a0' }]
        : [],
    }
    control.setPersonas(original)
    await page.goto('/ai/chat?characterId=' + characterId)
    await page.getByLabel('新聊天标题', { exact: true }).fill('宏脚本保留先行 Persona')
    await page.getByRole('button', { name: '新建聊天', exact: true }).click()
    await expect(page.getByRole('button', { name: /^我的 Persona/ })).toBeEnabled()
    const read = (target: Page, path: string) =>
      target.evaluate(async (path) => {
        const response = await fetch(path, { credentials: 'same-origin' })
        return { status: response.status, data: await response.json() }
      }, path)
    const initial = (await read(page, '/api/v1/tavern/personas')).data
    expect(initial.draft).toEqual(original.draft)
    const { addInstalledIdentityPersona, restoreInstalledIdentityPersona } =
      await import('../../deploy/validation/installed_tavern_identity_macros.mjs')
    const created = await addInstalledIdentityPersona({
      page,
      read,
      expect,
      initial,
      name: '独立宏检查者',
      description: '{{user}}认识{{char}}',
    })
    expect(created.id).not.toBe(id)
    expect(created.description).toBe('{{user}}认识{{char}}')
    await page.getByRole('textbox', { name: '发言', exact: true }).fill('独立宏身份的原始发言')
    await page.getByRole('button', { name: '保存发言', exact: true }).click()
    await expect(
      page.getByRole('button', { name: '我的 Persona：独立宏检查者', exact: true }),
    ).toBeVisible()
    const conversationPath =
      '/api/v1/ai/conversations/' + new URL(page.url()).pathname.split('/').at(-1)
    const saved = (await read(page, conversationPath)).data
    expect(saved.conversation.personaId).toBe(created.id)
    const users = saved.messages.filter((item: TavernChatMessage) => item.speaker === 'user')
    expect(users).toHaveLength(1)
    expect(users[0].identity.name).toBe('独立宏检查者')
    await restoreInstalledIdentityPersona({ page, read, expect, initial, ownId: created.id })
    const restored = (await read(page, '/api/v1/tavern/personas')).data
    expect(restored.draft).toEqual(original.draft)
    expect(restored.worldBookBindings).toEqual(original.worldBookBindings)
    expect(restored.draft.personas).toHaveLength(existing ? 1 : 0)
    const retained = (await read(page, conversationPath)).data
    expect(retained.conversation.personaId).toBeNull()
    const retainedUsers = retained.messages.filter(
      (item: TavernChatMessage) => item.speaker === 'user',
    )
    expect(retainedUsers).toHaveLength(1)
    expect(retainedUsers[0].text).toBe('独立宏身份的原始发言')
    expect(retainedUsers[0].identity.name).toBe('独立宏检查者')
  })

test.use({ baseURL: process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174' })
const characterId = '43b65c9a-c701-477a-ad69-282cf3656134'
const characterName = '岸边旅人'
const privateImage = 'https://chat-example.invalid/track.png'

type FixtureChatRow = { conversation: TavernConversation; messages: TavernChatMessage[] }
async function fixture(page: Page, allowed: boolean, rows = new Map<string, FixtureChatRow>()) {
  await page.addInitScript(() => sessionStorage.setItem('whaledeck-preview-authenticated', 'true'))
  const now = new Date().toISOString()
  const candidates = new Map<string, string[]>()
  const personaImages = new Map<string, Buffer>()
  let chatRequests = 0
  let personas: TavernPersonaSettings = {
    version: 0,
    draft: { personas: [], activeId: null, defaultId: null },
  }
  await page.route('**/api/v1/**', async (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname.replace('/api/v1/', '')
    const method = request.method()
    const respond = (json: unknown, status = 200) => route.fulfill({ json, status })
    if (path === 'auth/me')
      return respond({
        subject: 'private-tavern-browser',
        name: '酒馆用户',
        isAdministrator: false,
        groups: [],
        canUseTavern: allowed,
        permissionExpiresAtUtc: new Date(Date.now() + 3600000).toISOString(),
      })
    if (path === 'auth/csrf') return respond({ token: 'local-browser', headerName: 'X-XSRF-TOKEN' })
    if (path === 'tavern/characters/access') return respond({ allowed, canTransfer: false })
    if (path === 'tavern/characters/' + characterId)
      return respond({
        id: characterId,
        draft: { name: characterName },
        version: 1,
        updatedAtUtc: now,
      })
    const entryMatch = /^tavern\/personas\/conversations\/([a-f0-9-]{36})\/(enter|binding)$/.exec(
      path,
    )
    if (entryMatch) {
      if (!allowed) return respond({}, 403)
      const row = rows.get(entryMatch[1]!)
      if (!row) return respond({}, 404)
      const payload = request.postDataJSON() as {
        expectedVersion: number
        conversationVersion?: number
        personaId?: string | null
        choice?: string | null
      }
      if (payload.expectedVersion !== personas.version)
        return respond({ code: 'TAVERN_PERSONA_CHANGED' }, 409)
      if (entryMatch[2] === 'binding') {
        if (payload.conversationVersion !== row.conversation.version) return respond({}, 409)
        if (row.conversation.personaId !== payload.personaId) {
          row.conversation.personaId = payload.personaId
          row.conversation.version++
        }
        return respond({
          settings: personas,
          conversation: row.conversation,
          selectedId: personas.draft.activeId,
          reason: 'manual',
          choices: [],
        })
      }
      const connections = (personas.draft.characterConnections ?? []).filter(
        (item) => item.characterId === row.conversation.characterId,
      )
      const locked = row.conversation.personaId
      if (!locked && connections.length > 1 && !payload.choice)
        return respond({
          settings: personas,
          conversation: row.conversation,
          selectedId: null,
          reason: 'choice',
          choices: connections.map((item) => item.personaId),
        })
      const selectedId =
        locked ??
        (connections.length
          ? (payload.choice ?? connections[0]!.personaId)
          : (personas.draft.defaultId ?? personas.draft.activeId))
      const reason = locked
        ? 'chat'
        : connections.length
          ? 'character'
          : personas.draft.defaultId
            ? 'default'
            : selectedId
              ? 'current'
              : 'none'
      if (personas.draft.activeId !== selectedId)
        personas = {
          ...personas,
          version: personas.version + 1,
          draft: { ...personas.draft, activeId: selectedId },
        }
      if (personas.draft.autoLock && selectedId && row.conversation.personaId !== selectedId) {
        row.conversation.personaId = selectedId
        row.conversation.version++
      }
      return respond({
        settings: personas,
        conversation: row.conversation,
        selectedId,
        reason,
        choices: [],
      })
    }
    const imageMatch = /^tavern\/personas\/([a-f0-9-]{36})\/avatar\.png$/.exec(path)
    if (imageMatch) {
      if (!allowed) return respond({}, 403)
      const id = imageMatch[1]!
      if (!personas.draft.personas.some((item) => item.id === id)) return respond({}, 404)
      if (method === 'GET') {
        const image = personaImages.get(id)
        return image
          ? route.fulfill({
              body: image,
              contentType: 'image/png',
              headers: { 'Cache-Control': 'no-store' },
            })
          : route.fulfill({ status: 204 })
      }
      if (Number(new URL(request.url()).searchParams.get('expectedVersion')) !== personas.version)
        return respond({ code: 'TAVERN_PERSONA_CHANGED' }, 409)
      if (method === 'PUT') personaImages.set(id, request.postDataBuffer()!)
      else personaImages.delete(id)
      personas = {
        ...personas,
        version: personas.version + 1,
        avatarIds: [...personaImages.keys()],
      }
      return respond(personas)
    }
    if (path === 'tavern/personas/backup') {
      if (!allowed) return respond({}, 403)
      return route.fulfill({
        contentType: 'application/json',
        headers: { 'Content-Disposition': 'attachment; filename="whaledeck-personas.json"' },
        body: JSON.stringify({
          format: 'whaledeck.personas',
          schemaVersion: 2,
          draft: personas.draft,
          worldBooks: personas.draft.personas.map((item) => ({ personaId: item.id, bookId: null })),
        }),
      })
    }
    if (path === 'tavern/personas' || path === 'tavern/personas/restore') {
      if (!allowed) return respond({}, 403)
      if (method === 'PUT' || method === 'POST') {
        const command = request.postDataJSON() as {
          expectedVersion: number
          draft: TavernPersonaSettings['draft']
          backup?: { draft: TavernPersonaSettings['draft'] }
        }
        if (path.endsWith('/restore')) command.draft = command.backup!.draft
        if (command.expectedVersion !== personas.version)
          return respond({ code: 'TAVERN_PERSONA_CHANGED' }, 409)
        for (const id of personaImages.keys())
          if (!command.draft.personas.some((item) => item.id === id)) personaImages.delete(id)
        for (const row of rows.values()) {
          const target = row.conversation.personaId
          if (target && !command.draft.personas.some((item) => item.id === target)) {
            row.conversation.personaId = null
            row.conversation.version++
          }
        }
        const context = request.postDataJSON() as { conversationId?: string }
        const current = context.conversationId ? rows.get(context.conversationId) : null
        const selectedId = command.draft.activeId ?? command.draft.defaultId
        if (
          current &&
          command.draft.autoLock &&
          selectedId &&
          current.conversation.personaId !== selectedId
        ) {
          current.conversation.personaId = selectedId
          current.conversation.version++
        }
        personas = {
          version: personas.version + 1,
          draft: command.draft,
          avatarIds: [...personaImages.keys()],
          worldBookBindings: (personas.worldBookBindings ?? []).filter((item) =>
            command.draft.personas.some((persona) => persona.id === item.personaId),
          ),
          characterNames: (command.draft.characterConnections ?? []).map((item) => ({
            id: item.characterId,
            name: characterName,
          })),
        }
      }
      return respond(
        path.endsWith('/restore')
          ? { settings: personas, skippedCharacterConnections: 0 }
          : personas,
      )
    }
    if (!path.startsWith('ai/conversations')) return respond({ items: [] })
    chatRequests++
    if (!allowed) return respond({}, 403)
    if (path === 'ai/conversations')
      return respond({ items: [...rows.values()].map((row) => row.conversation), nextOffset: null })
    const [, , id, section, message, action] = path.split('/')
    if (!id) return respond({}, 404)
    if (section === 'archive.jsonl' && method === 'PUT') {
      const query = new URL(request.url()).searchParams
      const data =
        query.get('sourceFormat') === 'cai'
          ? [
              { chat_metadata: {} },
              ...request
                .postDataJSON()
                .histories.histories[Number(query.get('historyIndex'))].msgs.map(
                  (item: { text: string; src: { is_human: boolean } }) => ({
                    is_user: item.src.is_human,
                    mes: item.text,
                  }),
                ),
            ]
          : request
              .postData()!
              .trim()
              .split('\n')
              .map((line) => JSON.parse(line))
      const conversation = {
        id,
        characterId,
        characterName,
        title: data[0].chat_metadata.whaledeck?.title ?? '导入的聊天',
        version: 1,
        createdAtUtc: now,
        updatedAtUtc: now,
      }
      rows.set(id, {
        conversation,
        messages: data.slice(1).map((item, index) => {
          const messageId = crypto.randomUUID()
          if (!item.is_user && item.swipes) candidates.set(messageId, [...item.swipes])
          return {
            id: messageId,
            position: index + 1,
            speaker: item.is_user ? 'user' : 'character',
            text: item.mes,
            excluded: item.extra?.isSmallSys === true,
            createdAtUtc: now,
            updatedAtUtc: now,
            swipes:
              !item.is_user && item.swipes
                ? { count: item.swipes.length, selected: item.swipe_id ?? 0 }
                : undefined,
          }
        }),
      })
      return respond(conversation)
    }
    if (!section && method === 'PUT') {
      const { title } = request.postDataJSON() as { title: string }
      const conversation = {
        id,
        characterId,
        characterName,
        title,
        version: 1,
        createdAtUtc: now,
        updatedAtUtc: now,
      }
      const greeting: TavernChatMessage = {
        id: '5ef32d24-891e-4698-a967-bf5b64be9560',
        position: 1,
        speaker: 'character',
        text: '欢迎回来',
        excluded: false,
        createdAtUtc: now,
        updatedAtUtc: now,
      }
      rows.set(id, { conversation, messages: [greeting] })
      return respond(conversation)
    }
    const row = rows.get(id)
    if (!row) return respond({}, 404)
    if (section === 'archive.jsonl' && method === 'GET') {
      const lines = [
        {
          user_name: '我',
          character_name: characterName,
          chat_metadata: { whaledeck: { title: row.conversation.title } },
        },
        ...row.messages.map((item) => ({
          name: item.speaker === 'user' ? '我' : characterName,
          is_user: item.speaker === 'user',
          mes: item.text,
          extra: { isSmallSys: item.excluded },
          ...(item.swipes
            ? { swipes: candidates.get(item.id), swipe_id: item.swipes.selected }
            : {}),
        })),
      ]
      return route.fulfill({
        body: lines.map((line) => JSON.stringify(line)).join('\n') + '\n',
        contentType: 'application/x-ndjson',
        headers: { 'Content-Disposition': 'attachment; filename="chat.jsonl"' },
      })
    }
    if (section === 'transcript.txt' && method === 'GET') {
      const text =
        row.conversation.title +
        '\n\n' +
        row.messages
          .map(
            (item) =>
              (item.speaker === 'user' ? '我' : row.conversation.characterName) +
              '\n' +
              item.text +
              '\n\n',
          )
          .join('')
      return route.fulfill({
        body: text,
        contentType: 'text/plain; charset=utf-8',
        headers: { 'Content-Disposition': 'attachment; filename="chat.txt"' },
      })
    }
    if (section === 'context' && method === 'GET') {
      const query = new URL(request.url()).searchParams
      const items = [
        {
          kind: 'character.name',
          role: 'system',
          content: characterName,
          textTokens: 1,
          messageId: null,
        },
        ...row.messages
          .filter((message) => !message.excluded)
          .map((message) => ({
            kind: 'history',
            role: message.speaker === 'user' ? 'user' : 'assistant',
            content: message.text,
            textTokens: 1,
            messageId: message.id,
          })),
      ]
      const maximumTextTokens = Number(query.get('maximumTextTokens'))
      return respond({
        conversationId: id,
        conversationVersion: row.conversation.version,
        characterId,
        characterVersion: 1,
        tokenizer: query.get('tokenizer'),
        maximumTextTokens,
        textTokens: items.length,
        fitsTextBudget: items.length <= maximumTextTokens,
        excludedMessages: row.messages.filter((message) => message.excluded).length,
        snapshotHash: 'a'.repeat(64),
        generationMode: query.get('generationMode') ?? 'normal',
        macroProfile: 'identity-history-text-time-choice-v1',
        unresolvedMacroItems: 1,
        worldBooksApplied: false,
        worldBooks: [
          {
            id: 'f43433e3-064b-496c-b375-5c0afbe1f654',
            version: 7,
            name: '<script>私有世界书</script>',
            entries: 3,
            scopes: ['global', 'character', 'persona', 'chat'],
            characterPrimary: true,
          },
        ],
        items,
      })
    }
    if (method === 'GET')
      return respond({
        ...row,
        before: null,
        parentAvailable: row.conversation.origin
          ? rows.has(row.conversation.origin.parentId)
          : undefined,
      })
    if (method === 'DELETE') {
      rows.delete(id)
      return route.fulfill({ status: 204 })
    }
    const payload = request.postDataJSON() as {
      expectedVersion: number
      text: string
      id: string
      ids: string[]
      excluded: boolean
      title: string
      kind: TavernBranchKind
      messageId: string
      index: number
      persona?: TavernPersonaSelection
    }
    if (
      request.headers()['x-xsrf-token'] !== 'local-browser' ||
      payload.expectedVersion !== row.conversation.version
    )
      return respond({}, 409)
    if (section === 'branches' && message && method === 'PUT') {
      const cutoff = row.messages.findIndex((item) => item.id === payload.messageId)
      if (cutoff < 0) return respond({}, 404)
      const conversation = {
        ...row.conversation,
        id: message,
        title: payload.title,
        version: 1,
        origin: { parentId: id, messageId: payload.messageId, kind: payload.kind },
      }
      const prefix = row.messages.slice(0, cutoff + 1).map((item, index) => ({
        ...item,
        id: crypto.randomUUID(),
        position: index + 1,
      }))
      rows.set(message, { conversation, messages: prefix })
      return respond(conversation)
    }
    const persona = personas.draft.personas.find((item) => item.id === payload.persona?.id)
    const identity = persona
      ? { id: persona.id, name: persona.name, settingsVersion: personas.version }
      : undefined
    if (section === 'persona-sync' && identity)
      row.messages.forEach((item) => {
        if (item.speaker === 'user') item.identity = identity
      })
    row.conversation.version++
    if (section === 'title') row.conversation.title = payload.title
    if (section === 'messages' && !message) {
      row.messages.push({
        id: payload.id,
        position: (row.messages.at(-1)?.position ?? 0) + 1,
        speaker: 'user',
        text: payload.text,
        identity,
        excluded: false,
        createdAtUtc: now,
        updatedAtUtc: now,
      })
    } else if (message === 'remove') {
      row.messages = row.messages.filter((entry) => !payload.ids.includes(entry.id))
    } else if (message && method === 'PUT') {
      const entry = row.messages.find((item) => item.id === message)
      if (!entry) return respond({}, 404)
      if (action === 'swipe' && entry.swipes) {
        entry.swipes.selected = payload.index
        entry.text = candidates.get(entry.id)![payload.index]!
      } else {
        entry.text = payload.text
        entry.excluded = payload.excluded
        if (entry.swipes) candidates.get(entry.id)![entry.swipes.selected] = payload.text
      }
    }
    return respond(row.conversation)
  })
  return {
    rows,
    requests: () => chatRequests,
    setPersonas: (value: TavernPersonaSettings) => {
      personas = structuredClone(value)
    },
  }
}

test('creates, reopens and manages a private role chat at mobile width', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page, true)
  let remoteRequests = 0
  await page.route(privateImage, async (route) => {
    remoteRequests++
    await route.abort()
  })
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('起点')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await expect(page.getByText('欢迎回来', { exact: true })).toBeVisible()
  const record = page.getByRole('region', { name: '聊天记录' })
  await record
    .getByLabel('发言', { exact: true })
    .fill('**离线记录**\n\n```text\n测试\n```\n\n![](' + privateImage + ')')
  await record.getByRole('button', { name: '保存发言', exact: true }).click()
  await expect(record.locator('strong').getByText('离线记录', { exact: true })).toBeVisible()
  await expect(record.locator('pre code')).toHaveText('测试\n')
  await expect(record.locator('img')).toHaveCount(0)
  expect(remoteRequests).toBe(0)

  await page.reload()
  const message = record.getByRole('listitem').filter({
    has: page.getByRole('checkbox', { name: '选择消息 2', exact: true }),
  })
  await message.getByRole('button', { name: '排除出上下文', exact: true }).click()
  await expect(message.getByText('已排除出上下文', { exact: true })).toBeVisible()
  await message.getByRole('button', { name: '编辑', exact: true }).click()
  await message.getByLabel('编辑消息正文', { exact: true }).fill('修改后的发言')
  await message.getByRole('button', { name: '保存消息', exact: true }).click()
  await expect(record.getByText('修改后的发言', { exact: true })).toBeVisible()
  await expect(record.getByText('已排除出上下文', { exact: true })).toBeVisible()
  await record.getByRole('button', { name: '重命名', exact: true }).click()
  await record.getByLabel('聊天标题', { exact: true }).fill('改名后的档案')
  await record.getByRole('button', { name: '保存标题', exact: true }).click()
  await expect(record.getByRole('heading', { name: '改名后的档案' })).toBeVisible()
  const downloading = page.waitForEvent('download')
  await record.getByRole('button', { name: '下载纯文本', exact: true }).click()
  const file = await downloading
  expect(file.suggestedFilename()).toMatch(/^tavern-chat-[a-f0-9-]+\.txt$/)
  const text = await readFile((await file.path())!, 'utf8')
  expect(text).toBe('改名后的档案\n\n岸边旅人\n欢迎回来\n\n我\n修改后的发言\n\n')

  for (const box of await record.getByRole('checkbox', { name: /选择消息/ }).all())
    await box.check()
  await record.getByRole('button', { name: '删除选中消息（2）' }).click()
  await page
    .getByRole('dialog', { name: '确认删除' })
    .getByRole('button', { name: '删除', exact: true })
    .click()
  await expect(record.getByText('暂无消息。', { exact: true })).toBeVisible()
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
    .toBeLessThanOrEqual(390)
  await record.getByRole('button', { name: '删除聊天', exact: true }).click()
  await page
    .getByRole('dialog', { name: '确认删除' })
    .getByRole('button', { name: '删除', exact: true })
    .click()
  await expect(page.getByText('暂无聊天档案。', { exact: true })).toBeVisible()
})

test('denied chat deep link never fetches any conversation', async ({ page }) => {
  const control = await fixture(page, false)
  await page.goto('/ai/chat/25313638-44e9-4ac5-bbbf-8a82d863fa78')
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  await expect(page.getByRole('region', { name: '聊天记录', exact: true })).toHaveCount(0)
  expect(control.requests()).toBe(0)
})

test('imports a JSONL archive and downloads the saved messages as JSONL', async ({ page }) => {
  await fixture(page, true)
  await page.goto('/ai/chat?characterId=' + characterId)
  const contents =
    [
      {
        user_name: '我',
        character_name: characterName,
        chat_metadata: { whaledeck: { title: '迁移的聊天' } },
      },
      { is_user: true, mes: '来自文件的 **消息**', extra: { isSmallSys: true } },
      { is_user: false, mes: '保留回复', extra: {} },
    ]
      .map((item) => JSON.stringify(item))
      .join('\n') + '\n'
  await page.getByLabel('选择聊天 JSONL 文件', { exact: true }).setInputFiles({
    name: 'sample.jsonl',
    mimeType: 'application/x-ndjson',
    buffer: Buffer.from(contents),
  })
  const record = page.getByRole('region', { name: '聊天记录' })
  await expect(record.getByRole('heading', { name: '迁移的聊天', exact: true })).toBeVisible()
  await expect(record.getByText('已排除出上下文', { exact: true })).toBeVisible()
  await expect(record.getByText('保留回复', { exact: true })).toBeVisible()
  await page.reload()
  const downloading = page.waitForEvent('download')
  await record.getByRole('button', { name: '下载 JSONL', exact: true }).click()
  const download = await downloading
  expect(download.suggestedFilename()).toMatch(/^tavern-chat-[a-f0-9-]+\.jsonl$/)
  const saved = (await readFile((await download.path())!, 'utf8'))
    .trim()
    .split('\n')
    .map((line) => JSON.parse(line))
  expect(saved[0].chat_metadata.whaledeck.title).toBe('迁移的聊天')
  expect(saved[1].mes).toBe('来自文件的 **消息**')
  expect(saved[1].extra.isSmallSys).toBe(true)
  expect(saved[2].mes).toBe('保留回复')
})

test('foreign JSON import retries keep the original source, history, file and request identity', async ({
  page,
}) => {
  await fixture(page, true)
  const attempts: { url: string; body: string; type: string }[] = []
  await page.route('**/api/v1/ai/conversations/*/archive.jsonl?**', async (route) => {
    if (route.request().method() !== 'PUT') return route.fallback()
    const request = route.request()
    attempts.push({
      url: request.url(),
      body: request.postData()!,
      type: request.headers()['content-type']!,
    })
    if (attempts.length === 1) return route.fulfill({ status: 503, json: {} })
    return route.fallback()
  })
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByRole('combobox', { name: '聊天导入格式', exact: true }).focus()
  await page.getByRole('combobox', { name: '聊天导入格式', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: 'Character.AI · CAI Tools JSON', exact: true }).click()
  await page.getByRole('spinbutton', { name: '要导入的历史序号', exact: true }).fill('2')
  await page.getByRole('spinbutton', { name: '要导入的历史序号', exact: true }).blur()
  await page.getByLabel('选择聊天 JSON 文件', { exact: true }).setInputFiles({
    name: 'cai-tools.json',
    mimeType: 'application/json',
    buffer: Buffer.from(
      JSON.stringify({
        histories: {
          histories: [
            { msgs: [{ src: { is_human: true }, text: '第一段不应导入' }] },
            { msgs: [{ src: { is_human: false }, text: '选择的第二段' }] },
          ],
        },
      }),
    ),
  })
  await expect(page.getByRole('button', { name: '重试导入', exact: true })).toBeVisible()
  await page.getByRole('combobox', { name: '聊天导入格式', exact: true }).focus()
  await page.getByRole('combobox', { name: '聊天导入格式', exact: true }).press('ArrowDown')
  await page.getByRole('option', { name: 'RisuAI JSON', exact: true }).click()
  await page.getByRole('button', { name: '重试导入', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await expect(record.getByText('选择的第二段', { exact: true })).toBeVisible()
  await expect(record.getByText('第一段不应导入', { exact: true })).toHaveCount(0)
  expect(attempts).toHaveLength(2)
  expect(attempts[1]).toEqual(attempts[0])
  expect(new URL(attempts[0]!.url).searchParams.get('sourceFormat')).toBe('cai')
  expect(new URL(attempts[0]!.url).searchParams.get('historyIndex')).toBe('1')
  expect(attempts[0]!.type).toBe('application/json')
})

test('switches saved candidates, preserves edits and manages an empty candidate at mobile width', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page, true)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('选择聊天 JSONL 文件', { exact: true }).setInputFiles({
    name: 'swipes.jsonl',
    mimeType: 'application/x-ndjson',
    buffer: Buffer.from(
      [
        { chat_metadata: { whaledeck: { title: '候选档案' } } },
        { is_user: false, mes: '第一候选', swipes: ['第一候选', '第二候选', ''], swipe_id: 0 },
      ]
        .map((value) => JSON.stringify(value))
        .join('\n') + '\n',
    ),
  })
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  const controls = record.getByRole('group', { name: '候选回复', exact: true })
  await expect(controls.getByText('候选 1 / 3', { exact: true })).toBeVisible()
  await expect(controls.getByRole('button', { name: '上一个候选', exact: true })).toBeDisabled()
  await controls.getByRole('button', { name: '下一个候选', exact: true }).click()
  await expect(record.getByText('第二候选', { exact: true })).toBeVisible()
  await page.reload()
  await expect(controls.getByText('候选 2 / 3', { exact: true })).toBeVisible()
  await record.getByRole('button', { name: '编辑', exact: true }).click()
  await record.getByLabel('编辑消息正文', { exact: true }).fill('编辑后的第二候选')
  await record.getByRole('button', { name: '保存消息', exact: true }).click()
  await controls.getByRole('button', { name: '上一个候选', exact: true }).click()
  await expect(record.getByText('第一候选', { exact: true })).toBeVisible()
  await controls.getByRole('button', { name: '下一个候选', exact: true }).click()
  await expect(record.getByText('编辑后的第二候选', { exact: true })).toBeVisible()
  await controls.getByRole('button', { name: '下一个候选', exact: true }).click()
  await expect(controls.getByText('候选 3 / 3', { exact: true })).toBeVisible()
  await expect(controls.getByRole('button', { name: '下一个候选', exact: true })).toBeDisabled()
  await record.getByRole('button', { name: '排除出上下文', exact: true }).click()
  await expect(record.getByText('已排除出上下文', { exact: true })).toBeVisible()
  const downloading = page.waitForEvent('download')
  await record.getByRole('button', { name: '下载 JSONL', exact: true }).click()
  const download = await downloading
  const saved = JSON.parse(
    (await readFile((await download.path())!, 'utf8')).trim().split('\n')[1]!,
  )
  expect(saved.mes).toBe('')
  expect(saved.swipe_id).toBe(2)
  expect(saved.swipes).toEqual(['第一候选', '编辑后的第二候选', ''])
  expect(saved.extra.isSmallSys).toBe(true)
})

test('inspects saved context without drafts and clears private inspection after permission denial', async ({
  page,
}, testInfo) => {
  await fixture(page, true)
  let contextAttempts = 0
  await page.route('**/api/v1/ai/conversations/*/context?**', async (route) => {
    contextAttempts++
    if (contextAttempts === 1)
      return route.fulfill({
        status: 429,
        headers: { 'Retry-After': '2' },
        json: { code: 'API_RATE_LIMITED' },
      })
    if (contextAttempts === 2)
      return route.fulfill({ status: 413, json: { code: 'TAVERN_PROMPT_OVERRIDE_LIMIT' } })
    if (contextAttempts === 3)
      return route.fulfill({ status: 413, json: { code: 'TAVERN_MACRO_LIMIT' } })
    if (contextAttempts === 4)
      return route.fulfill({ status: 400, json: { code: 'TAVERN_MACRO_SEED_INVALID' } })
    return route.fallback()
  })
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('上下文检查')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  for (const text of ['保留的已保存发言', '应排除的发言']) {
    await record.getByLabel('发言', { exact: true }).fill(text)
    await record.getByRole('button', { name: '保存发言', exact: true }).click()
    await expect(record.getByText(text, { exact: true })).toBeVisible()
  }
  const excluded = record.getByRole('listitem').filter({ hasText: '应排除的发言' })
  await excluded.getByRole('button', { name: '排除出上下文', exact: true }).click()
  await expect(excluded.getByText('已排除出上下文', { exact: true })).toBeVisible()
  await record.getByLabel('发言', { exact: true }).fill('尚未发送的草稿')
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  await expect(page.getByText('请求过于频繁，请 2 秒后再试。', { exact: true })).toBeVisible()
  expect(contextAttempts).toBe(1)
  await expect(record.getByLabel('发言', { exact: true })).toHaveValue('尚未发送的草稿')
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  await expect(
    page.getByText('角色提示词展开后超过 128 KiB。请减少重复的占位符或覆盖正文。', { exact: true }),
  ).toBeVisible()
  await expect(record.getByLabel('发言', { exact: true })).toHaveValue('尚未发送的草稿')
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  await expect(
    page.getByText(
      '字段、历史、文本或选择宏展开达到大小或替换次数上限。请减少重复引用，原配置和发言保持。',
      {
        exact: true,
      },
    ),
  ).toBeVisible()
  await expect(record.getByLabel('发言', { exact: true })).toHaveValue('尚未发送的草稿')
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  await expect(
    page.getByText(
      '导入档案的固定选择种子无法读取。原档案和发言已保留，请核对 chat_metadata.chat_id_hash。',
      { exact: true },
    ),
  ).toBeVisible()
  await expect(record.getByLabel('发言', { exact: true })).toHaveValue('尚未发送的草稿')
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const context = record.getByRole('region', { name: '基础上下文检查', exact: true })
  await expect(context.getByText(/已替换用户名、角色和 Persona 基础字段宏/)).toBeVisible()
  await expect(
    context.getByText(/显式引用历史宏会读取整段聊天，包括已排除的发言，不受当前分页影响/),
  ).toBeVisible()
  await expect(
    context.getByText('1 个配置项目仍含未处理的宏，当前结果不是完整模型提示词。', { exact: true }),
  ).toBeVisible()
  await expect(context.getByText('{{reverse:文本}}', { exact: true })).toBeVisible()
  await expect(context.getByText('{{//注释}}', { exact: true })).toBeVisible()
  await expect(context.getByText('{{random:甲,乙}}', { exact: true })).toBeVisible()
  await expect(context.getByText('{{pick:甲,乙}}', { exact: true })).toBeVisible()
  await expect(context.getByText(/改名和分支保留种子/)).toBeVisible()
  await page.setViewportSize({ width: 390, height: 844 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  await page.screenshot({ path: testInfo.outputPath('identity-macros-390.png'), fullPage: true })
  await page.setViewportSize({ width: 1440, height: 900 })
  await expect(context.getByText('保留的已保存发言', { exact: true })).toBeVisible()
  await expect(context.getByText('应排除的发言', { exact: true })).toHaveCount(0)
  await expect(context.getByText('尚未发送的草稿', { exact: true })).toHaveCount(0)
  const worldBooks = context.getByRole('region', { name: '世界书来源快照', exact: true })
  await expect(worldBooks.getByText(/尚未扫描关键词或注入提示词/)).toBeVisible()
  await expect(worldBooks.getByRole('listitem')).toHaveCount(1)
  await expect(worldBooks.getByRole('listitem')).toContainText('<script>私有世界书</script>')
  await expect(worldBooks.getByRole('listitem')).toContainText(
    '版本 7 · 3 条 · 全局、角色、Persona、聊天 · 角色主世界书',
  )
  await expect(worldBooks.locator('script')).toHaveCount(0)
  await expect(record.getByLabel('发言', { exact: true })).toHaveValue('尚未发送的草稿')
  await context.getByRole('spinbutton', { name: '本次文本 token 上限', exact: true }).fill('1')
  await context.getByRole('spinbutton', { name: '本次文本 token 上限', exact: true }).blur()
  await context.getByRole('button', { name: '重新检查上下文', exact: true }).click()
  await expect(context.getByText('文本 token 已超过本次检查上限。', { exact: true })).toBeVisible()
  const encoding = context.getByRole('combobox', { name: '上下文分词器', exact: true })
  await encoding.focus()
  await encoding.press('ArrowDown')
  await page.getByRole('option', { name: 'o200k_base', exact: true }).click()
  await context.getByRole('button', { name: '重新检查上下文', exact: true }).click()
  await expect(context.getByText(/使用 o200k_base/)).toBeVisible()
  await excluded.getByRole('button', { name: '纳入上下文', exact: true }).click()
  await expect(context.getByText('保留的已保存发言', { exact: true })).toHaveCount(0)
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  await expect(context.getByText('应排除的发言', { exact: true })).toBeVisible()
  await page.route('**/api/v1/ai/conversations/*/context?**', (route) =>
    route.fulfill({ status: 403, json: {} }),
  )
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  await expect(context).toHaveCount(0)
  await expect(page.getByLabel('发言', { exact: true })).toHaveCount(0)
})

test('prompt modules preserve conflict drafts, ordering and privacy at mobile width', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page, true)
  let current: TavernPromptSettings = {
    version: 0,
    draft: { main: '', auxiliary: '', postHistory: '', modules: [] },
  }
  let writes = 0
  let denied = false
  await page.route('**/api/v1/tavern/prompts', async (route) => {
    if (denied) return route.fulfill({ status: 403, json: {} })
    if (route.request().method() === 'GET') return route.fulfill({ json: current })
    writes++
    const command = route.request().postDataJSON()
    if (writes === 1) {
      expect(command.draft.modules.map((module: { name: string }) => module.name)).toEqual([
        '第二模块',
        '角色约束',
      ])
      expect(command.draft.modules[0].enabled).toBe(false)
      expect(command.draft.modules[1].depth).toBe(2)
      expect(command.draft.preferCharacterMain).toBe(true)
      expect(command.draft.preferCharacterPostHistory).toBe(true)
      current = {
        version: 1,
        draft: { main: '另一个会话的设置', auxiliary: '', postHistory: '', modules: [] },
      }
      return route.fulfill({ status: 409, json: { code: 'TAVERN_PROMPT_CHANGED' } })
    }
    expect(command.expectedVersion).toBe(1)
    current = { version: 2, draft: command.draft }
    return route.fulfill({ json: current })
  })
  await page.goto('/ai/chat')
  const button = page.getByRole('button', { name: '提示词设置', exact: true })
  await button.click()
  const dialog = page.getByRole('dialog', { name: '我的提示词设置', exact: true })
  await dialog.getByLabel('主提示词', { exact: true }).fill('私有主提示词')
  await dialog.getByLabel('辅助提示词', { exact: true }).fill('私有辅助')
  await dialog.getByLabel('历史后指令', { exact: true }).fill('私有历史后指令')
  await dialog.getByText('优先使用角色卡主提示词', { exact: true }).click()
  await dialog.getByText('优先使用角色卡历史后指令', { exact: true }).click()
  await dialog.getByRole('button', { name: '添加提示词模块', exact: true }).click()
  await dialog.getByLabel('模块名称 1', { exact: true }).fill('角色约束')
  await dialog.getByLabel('模块正文 1', { exact: true }).fill('<img src=x onerror=alert(1)>')
  await dialog.getByRole('spinbutton', { name: '模块插入深度 1', exact: true }).fill('2')
  await dialog.getByRole('spinbutton', { name: '模块插入深度 1', exact: true }).blur()
  await dialog.getByRole('button', { name: '添加提示词模块', exact: true }).click()
  await dialog.getByLabel('模块名称 2', { exact: true }).fill('第二模块')
  await dialog.getByRole('switch', { name: '启用模块 2', exact: true }).press('Space')
  await dialog.getByRole('button', { name: '上移模块 2', exact: true }).click()
  await expect(dialog.getByLabel('模块名称 1', { exact: true })).toHaveValue('第二模块')
  await dialog.getByRole('button', { name: '保存提示词', exact: true }).click()
  await expect(
    dialog.getByText('提示词已被另一个会话修改。当前草稿已保留，请核对后决定是否重新加载。', {
      exact: true,
    }),
  ).toBeVisible()
  expect(writes).toBe(1)
  await expect(dialog.getByLabel('主提示词', { exact: true })).toHaveValue('私有主提示词')
  await dialog.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  await button.click()
  await expect(dialog.getByLabel('模块正文 2', { exact: true })).toHaveValue(
    '<img src=x onerror=alert(1)>',
  )
  await dialog.getByRole('button', { name: '放弃修改并重新加载', exact: true }).click()
  await expect(dialog.getByLabel('主提示词', { exact: true })).toHaveValue('另一个会话的设置')
  await dialog.getByLabel('主提示词', { exact: true }).fill('最终私有主提示词')
  await dialog.getByText('优先使用角色卡主提示词', { exact: true }).click()
  await dialog.getByRole('button', { name: '添加提示词模块', exact: true }).click()
  const roles = dialog.getByRole('combobox', { name: '模块消息角色 1', exact: true })
  await roles.focus()
  await roles.press('ArrowDown')
  await page.getByRole('option', { name: '助手', exact: true }).click()
  const triggers = dialog.getByRole('group', { name: '模块触发场景 1', exact: true })
  await triggers.getByText('普通生成', { exact: true }).click()
  await expect(triggers.getByRole('checkbox', { name: '普通生成', exact: true })).not.toBeChecked()
  await triggers.getByText('继续', { exact: true }).click()
  await expect(triggers.getByRole('checkbox', { name: '继续', exact: true })).toBeChecked()
  await dialog.getByRole('button', { name: '保存提示词', exact: true }).click()
  await expect(dialog).not.toBeVisible()
  expect(writes).toBe(2)
  expect(current.draft.modules[0]?.role).toBe('assistant')
  expect(current.draft.modules[0]?.triggers).toEqual(['continue'])
  expect(current.draft.preferCharacterMain).toBe(true)
  await page.reload()
  await button.click()
  await expect(dialog.getByLabel('主提示词', { exact: true })).toHaveValue('最终私有主提示词')
  await expect(
    dialog.getByRole('checkbox', { name: '优先使用角色卡主提示词', exact: true }),
  ).toBeChecked()
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  denied = true
  await dialog.getByRole('button', { name: '放弃修改并重新加载', exact: true }).click()
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
  await expect(dialog).toHaveCount(0)
  await expect(button).toHaveCount(0)
})

test('prompt modules work on a non-loopback HTTP origin', async ({ page }) => {
  await fixture(page, true)
  const origin = 'http://192.0.2.1:5175'
  const preview = process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174'
  const errors: string[] = []
  const capture = (code: string) => {
    if (errors.length < 8) errors.push(code)
  }
  page.on('pageerror', (error) =>
    capture(/randomUUID/.test(error.message) ? 'UUID_UNAVAILABLE' : error.name),
  )
  page.on('console', (message) => {
    if (message.type() === 'error' && /randomUUID/.test(message.text())) capture('UUID_UNAVAILABLE')
  })
  const writes: TavernPromptSettings[] = []
  await page.route('**/api/v1/tavern/prompts', (route) => {
    if (route.request().method() === 'PUT') {
      const saved = { version: 1, draft: route.request().postDataJSON().draft }
      writes.push(saved)
      return route.fulfill({ json: saved })
    }
    return route.fulfill({
      json: { version: 0, draft: { main: '', auxiliary: '', postHistory: '', modules: [] } },
    })
  })
  await page.route(origin + '/**', async (route) => {
    const url = new URL(route.request().url())
    if (url.pathname.startsWith('/api/v1/')) return route.fallback()
    const response = await route.fetch({
      url: new URL(url.pathname + url.search, preview).toString(),
    })
    return route.fulfill({ response })
  })
  await page.goto(origin + '/ai/chat')
  expect(await page.evaluate(() => window.isSecureContext)).toBe(false)
  expect(await page.evaluate(() => typeof crypto.randomUUID)).toBe('undefined')
  await page.getByRole('button', { name: '提示词设置', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '我的提示词设置', exact: true })
  try {
    await dialog.getByRole('button', { name: '添加提示词模块', exact: true }).click()
    await expect(dialog.getByLabel('模块名称 1', { exact: true })).toBeVisible({ timeout: 3000 })
    await dialog.getByRole('button', { name: '添加提示词模块', exact: true }).click()
    await expect(dialog.getByLabel('模块名称 2', { exact: true })).toBeVisible()
    await dialog.getByRole('button', { name: '保存提示词', exact: true }).click()
    await expect(dialog).not.toBeVisible()
    expect(writes).toHaveLength(1)
    const modules = writes[0]!.draft.modules
    expect(new Set(modules.map((module) => module.id)).size).toBe(2)
    for (const module of modules)
      expect(module.id).toMatch(
        /^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/,
      )
    expect(errors).toEqual([])
  } finally {
    await test.info().attach('bounded-client-errors', {
      body: JSON.stringify(errors),
      contentType: 'application/json',
    })
  }
})

test('context inspection paginates every saved item through a working control', async ({
  page,
}) => {
  await fixture(page, true)
  await page.route('**/api/v1/ai/conversations/*/context?**', (route) =>
    route.fulfill({
      json: {
        conversationId: 'fixture',
        conversationVersion: 1,
        characterId,
        characterVersion: 1,
        tokenizer: 'cl100k_base',
        maximumTextTokens: 8192,
        textTokens: 25,
        fitsTextBudget: true,
        excludedMessages: 0,
        snapshotHash: 'A'.repeat(64),
        promptVersion: 1,
        generationMode: 'normal',
        items: Array.from({ length: 25 }, (_, index) => ({
          kind: 'prompt.module',
          role: 'system',
          content: '分页项目 ' + (index + 1),
          textTokens: 1,
          messageId: null,
        })),
      },
    }),
  )
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('分页检查')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const context = record.getByRole('region', { name: '基础上下文检查', exact: true })
  await expect(context.getByText('分页项目 1', { exact: true })).toBeVisible()
  await expect(context.getByText('分页项目 25', { exact: true })).toHaveCount(0)
  await context.getByRole('button', { name: 'Go to next page', exact: true }).click()
  await expect(context.getByText('分页项目 25', { exact: true })).toBeVisible()
  await expect(context.getByText('分页项目 1', { exact: true })).toHaveCount(0)
  await context.getByRole('button', { name: 'Go to previous page', exact: true }).click()
  await expect(context.getByText('分页项目 1', { exact: true })).toBeVisible()
})

test('checkpoints stay in the parent while branches open and retain a working parent link', async ({
  page,
}) => {
  await fixture(page, true)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('故事的开始')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录' })
  const list = page.getByRole('region', { name: '聊天档案' })
  await expect(record.getByRole('heading', { name: '故事的开始' })).toBeVisible()
  const parentUrl = page.url()
  for (const text of ['经过岔路口', '只在父聊天出现']) {
    await record.getByLabel('发言', { exact: true }).fill(text)
    await record.getByRole('button', { name: '保存发言', exact: true }).click()
    await expect(record.getByText(text, { exact: true })).toBeVisible()
  }

  const cutoff = record.getByRole('listitem').filter({ hasText: '经过岔路口' })
  await cutoff.getByRole('button', { name: '保存检查点', exact: true }).click()
  await cutoff.getByLabel('新档案名称', { exact: true }).fill('路标')
  await cutoff.getByRole('button', { name: '创建检查点', exact: true }).click()
  await expect(
    record.getByRole('status').getByRole('link', { name: '路标', exact: true }),
  ).toBeVisible()
  await expect(page).toHaveURL(parentUrl)

  await cutoff.getByRole('button', { name: '从此分支', exact: true }).click()
  await cutoff.getByLabel('新档案名称', { exact: true }).fill('走向另一边')
  await cutoff.getByRole('button', { name: '创建并打开分支', exact: true }).click()
  await expect(record.getByRole('heading', { name: '走向另一边' })).toBeVisible()
  await expect(record.getByText('只在父聊天出现', { exact: true })).toHaveCount(0)
  await record.getByLabel('发言', { exact: true }).fill('仅在分支出现')
  await record.getByRole('button', { name: '保存发言', exact: true }).click()
  await expect(record.getByText('仅在分支出现', { exact: true })).toBeVisible()
  await record.getByRole('link', { name: '返回父聊天', exact: true }).click()
  await expect(page).toHaveURL(parentUrl)
  await expect(record.getByText('仅在分支出现', { exact: true })).toHaveCount(0)
  await record.getByRole('button', { name: '重命名', exact: true }).click()
  await record.getByLabel('聊天标题', { exact: true }).fill('改名的父聊天')
  await record.getByRole('button', { name: '保存标题', exact: true }).click()
  await expect(record.getByRole('heading', { name: '改名的父聊天' })).toBeVisible()

  await list.getByRole('link', { name: /^路标/ }).click()
  await expect(record.getByRole('heading', { name: '路标' })).toBeVisible()
  await page.reload()
  await expect(record.getByText('经过岔路口', { exact: true })).toBeVisible()
  await expect(record.getByText('只在父聊天出现', { exact: true })).toHaveCount(0)
  await record.getByRole('link', { name: '返回父聊天', exact: true }).click()
  await expect(record.getByRole('heading', { name: '改名的父聊天' })).toBeVisible()
  await record.getByRole('button', { name: '删除聊天', exact: true }).click()
  await page
    .getByRole('dialog', { name: '确认删除' })
    .getByRole('button', { name: '删除', exact: true })
    .click()
  await expect(record).toHaveCount(0)
  await list.getByRole('link', { name: /^路标/ }).click()
  await expect(record.getByText('父聊天已删除', { exact: true })).toBeVisible()
  await expect(record.getByRole('link', { name: '返回父聊天', exact: true })).toHaveCount(0)
  await expect(record.getByText('经过岔路口', { exact: true })).toBeVisible()
})

test('keeps past persona names and requires explicit history synchronization', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page, true)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('身份记录')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await expect(page.getByText('欢迎回来', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('旅人')
  await panel.getByLabel('Persona 管理标题 1', { exact: true }).fill('私有整理标题')
  await panel.getByLabel('Persona 描述 1', { exact: true }).fill('喜欢旅行。')
  await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
  await panel.getByLabel('Persona 名称 2', { exact: true }).fill('记录者')
  await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
  await expect(page.getByRole('button', { name: '我的 Persona：旅人', exact: true })).toBeVisible()
  const record = page.getByRole('region', { name: '聊天记录' })
  await record.getByLabel('发言', { exact: true }).fill('第一种身份的记录')
  await record.getByRole('button', { name: '保存发言', exact: true }).click()
  const original = record
    .getByRole('listitem')
    .filter({ hasText: '第一种身份的记录', has: page.getByRole('checkbox', { name: /选择消息/ }) })
  await expect(original.locator('strong').first()).toHaveText('旅人')
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const currentPersona = panel.getByRole('combobox', { name: '当前 Persona', exact: true })
  await currentPersona.focus()
  await currentPersona.press('ArrowDown')
  await page.getByRole('option', { name: '记录者', exact: true }).click()
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('改名后的旅人')
  await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
  await expect(
    page.getByRole('button', { name: '我的 Persona：记录者', exact: true }),
  ).toBeVisible()
  await expect(original.locator('strong').first()).toHaveText('旅人')
  await record.getByLabel('发言', { exact: true }).fill('第二种身份的记录')
  await record.getByRole('button', { name: '保存发言', exact: true }).click()
  await expect(
    record.getByRole('listitem').filter({ hasText: '第二种身份的记录' }).locator('strong').first(),
  ).toHaveText('记录者')
  await page.reload()
  await expect(original.locator('strong').first()).toHaveText('旅人')
  await record.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  await expect(record.getByRole('region', { name: '基础上下文检查', exact: true })).toBeVisible()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  await panel.getByRole('button', { name: '将历史发言归属到已保存 Persona', exact: true }).click()
  const confirm = page.getByRole('dialog', { name: '同步历史身份', exact: true })
  await expect(confirm).toBeVisible()
  await confirm.getByRole('button', { name: '取消', exact: true }).click()
  await expect(original.locator('strong').first()).toHaveText('旅人')
  await panel.getByRole('button', { name: '将历史发言归属到已保存 Persona', exact: true }).click()
  await confirm.getByRole('button', { name: '同步身份', exact: true }).click()
  await panel.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  await expect(original.locator('strong').first()).toHaveText('记录者')
  await expect(
    record.getByRole('listitem').filter({ hasText: '欢迎回来' }).locator('strong').first(),
  ).toHaveText(characterName)
})

test('private persona images preserve drafts and render saved message identities', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page, true)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('带头像的聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await expect(page.getByText('欢迎回来', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('戴帽的旅人')
  await expect(
    panel.getByRole('button', { name: '替换 Persona 头像 1', exact: true }),
  ).toBeDisabled()
  await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  await panel.getByLabel('Persona 描述 1', { exact: true }).fill('待保存的描述')
  const upload = panel.getByRole('button', { name: '替换 Persona 头像 1', exact: true })
  await expect(upload).toBeDisabled()
  await panel.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  await expect(panel.getByLabel('Persona 描述 1', { exact: true })).toHaveValue('待保存的描述')
  await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const choosing = page.waitForEvent('filechooser')
  await upload.click()
  const png = Buffer.from(
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMQsUn5DwAC0AG0vqck9wAAAABJRU5ErkJggg==',
    'base64',
  )
  await (await choosing).setFiles({ name: 'persona.png', mimeType: 'image/png', buffer: png })
  const image = panel.getByRole('img', { name: 'Persona 头像 1', exact: true })
  await expect(image).toHaveJSProperty('naturalWidth', 1)
  expect(await image.getAttribute('src')).toContain('still=true')
  await expect(panel.getByLabel('Persona 描述 1', { exact: true })).toHaveValue('待保存的描述')
  await panel.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByLabel('发言', { exact: true }).fill('头像与名字都已保存')
  await record.getByRole('button', { name: '保存发言', exact: true }).click()
  await expect(
    record.getByRole('img', { name: '发言头像 戴帽的旅人', exact: true }),
  ).toHaveJSProperty('naturalWidth', 1)
  await page.reload()
  await expect(
    record.getByRole('img', { name: '发言头像 戴帽的旅人', exact: true }),
  ).toHaveJSProperty('naturalWidth', 1)
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  await panel.getByRole('button', { name: '移除 Persona 头像 1', exact: true }).click()
  await expect(image).toHaveCount(0)
  await expect(panel.getByLabel('Persona 描述 1', { exact: true })).toHaveValue('待保存的描述')
  await panel.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  await expect(record.getByRole('img', { name: '发言头像 戴帽的旅人', exact: true })).toHaveCount(0)
  await expect(
    record
      .getByRole('listitem')
      .filter({ hasText: '头像与名字都已保存' })
      .locator('strong')
      .first(),
  ).toHaveText('戴帽的旅人')
})

test('backs up saved personas and requires explicit confirmation before replacing configuration', async ({
  page,
}) => {
  test.setTimeout(90_000)
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page, true)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('备份聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  const show = () => page.getByRole('button', { name: /^我的 Persona/ }).click()
  const save = async () => {
    await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
    await expect(panel).toBeHidden()
  }
  await show()
  await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('备份旅人')
  await panel.getByLabel('Persona 描述 1', { exact: true }).fill('需要恢复的描述')
  await panel
    .getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true })
    .click()
  await expect(
    panel.getByRole('button', { name: '下载 Persona 配置备份', exact: true }),
  ).toBeDisabled()
  await save()
  await show()
  await panel.getByRole('button', { name: '绑定当前聊天到已保存 Persona', exact: true }).click()
  await expect(panel.getByRole('button', { name: '解除当前聊天绑定', exact: true })).toBeVisible()
  const download = page.waitForEvent('download')
  await panel.getByRole('button', { name: '下载 Persona 配置备份', exact: true }).click()
  const file = await download
  expect(file.suggestedFilename()).toBe('whaledeck-personas.json')
  const data = await readFile((await file.path())!)
  const backup = JSON.parse(data.toString())
  expect(backup.draft.personas[0].name).toBe('备份旅人')
  expect(backup.draft.characterConnections).toHaveLength(1)
  expect(backup).not.toHaveProperty('avatarIds')
  expect(backup).not.toHaveProperty('chatBindings')
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('后来修改的身份')
  await save()
  await show()
  const input = panel.getByLabel('Persona 备份文件', { exact: true })
  const upload = { name: 'persona-backup.json', mimeType: 'application/json', buffer: data }
  let writes = 0
  page.on('request', (request) => {
    if (new URL(request.url()).pathname.endsWith('/personas/restore')) writes++
  })
  await input.setInputFiles(upload)
  const confirmation = panel.getByRole('region', { name: '确认恢复 Persona 配置', exact: true })
  await expect(confirmation).toBeVisible()
  await expect(confirmation.getByText(/persona-backup.json：1 个 Persona/)).toBeVisible()
  await expect(
    confirmation.getByRole('button', { name: '确认恢复 Persona 配置', exact: true }),
  ).toBeDisabled()
  await confirmation.getByRole('button', { name: '取消恢复 Persona 配置', exact: true }).click()
  await expect(confirmation).toHaveCount(0)
  expect(writes).toBe(0)
  await expect(panel.getByLabel('Persona 名称 1', { exact: true })).toHaveValue('后来修改的身份')
  await input.setInputFiles({
    name: 'broken.json',
    mimeType: 'application/json',
    buffer: Buffer.from('{'),
  })
  await expect(
    panel.getByText('无法读取备份，请选择有效的 JSON 文件。', { exact: true }),
  ).toBeVisible()
  await expect(confirmation).toHaveCount(0)
  await input.setInputFiles({
    name: 'future.json',
    mimeType: 'application/json',
    buffer: Buffer.from(JSON.stringify({ ...backup, schemaVersion: 99 })),
  })
  await expect(
    panel.getByText('备份内容或版本不受支持，请使用有效的 Persona 配置备份。', { exact: true }),
  ).toBeVisible()
  expect(writes).toBe(0)
  await input.setInputFiles(upload)
  await confirmation.getByText('我已核对，替换当前 Persona 配置', { exact: true }).click()
  await confirmation.getByRole('button', { name: '确认恢复 Persona 配置', exact: true }).click()
  await expect(panel).toBeHidden()
  await expect(
    page.getByText('已恢复 1 个 Persona；跳过 0 个不可用的角色连接、0 个不可用的世界书连接。', {
      exact: true,
    }),
  ).toBeVisible()
  expect(writes).toBe(1)
  await show()
  await expect(panel.getByLabel('Persona 名称 1', { exact: true })).toHaveValue('备份旅人')
  await expect(panel.getByLabel('Persona 描述 1', { exact: true })).toHaveValue('需要恢复的描述')
  await expect(panel.getByRole('button', { name: '解除当前聊天绑定', exact: true })).toBeVisible()
  // Server conflict preserves the pending review; a subsequent permission loss clears it.
  await input.setInputFiles(upload)
  await page.route('**/api/v1/tavern/personas/restore', (route) =>
    route.fulfill({ status: 409, json: { code: 'TAVERN_PERSONA_CHANGED' } }),
  )
  await confirmation.getByText('我已核对，替换当前 Persona 配置', { exact: true }).click()
  await confirmation.getByRole('button', { name: '确认恢复 Persona 配置', exact: true }).click()
  await expect(
    panel.getByText('Persona 已在其他页面修改。草稿已保留，请核对后重新加载。', { exact: true }),
  ).toBeVisible()
  await expect(confirmation).toBeVisible()
  await page.route('**/api/v1/tavern/personas/restore', (route) =>
    route.fulfill({ status: 403, json: { code: 'TAVERN_USE_NOT_GRANTED' } }),
  )
  await confirmation.getByRole('button', { name: '确认恢复 Persona 配置', exact: true }).click()
  await expect(panel).toBeHidden()
  await expect(page.getByRole('button', { name: /^我的 Persona/ })).toHaveCount(0)
})

test('restores persona bindings and asks before choosing among multiple connections', async ({
  page,
}) => {
  test.setTimeout(90_000)
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page, true)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('绑定聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await expect(page.getByText('欢迎回来', { exact: true })).toBeVisible()
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  const show = () => page.getByRole('button', { name: /^我的 Persona/ }).click()
  const close = () => panel.getByRole('button', { name: '暂时关闭并保留草稿', exact: true }).click()
  async function select(name: string) {
    const input = panel.getByRole('combobox', { name: '当前 Persona', exact: true })
    await input.focus()
    await input.press('ArrowDown')
    await page.getByRole('option', { name, exact: true }).click()
  }
  async function save() {
    await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
    await expect(panel).toBeHidden()
  }
  await show()
  for (const [index, name] of ['旅人', '默认记录者', '角色联络人'].entries()) {
    await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
    await panel.getByLabel('Persona 名称 ' + (index + 1), { exact: true }).fill(name)
  }
  const fallback = panel.getByRole('combobox', { name: '默认 Persona', exact: true })
  await fallback.focus()
  await fallback.press('ArrowDown')
  await page.getByRole('option', { name: '默认记录者', exact: true }).click()
  await save()
  const record = page.getByRole('region', { name: '聊天记录', exact: true })
  await record.getByLabel('发言', { exact: true }).fill('保留旅人的旧身份')
  await record.getByRole('button', { name: '保存发言', exact: true }).click()
  await expect(record.getByText('保留旅人的旧身份', { exact: true })).toBeVisible()
  await page.reload()
  await expect(
    page.getByRole('button', { name: '我的 Persona：默认记录者', exact: true }),
  ).toBeVisible()
  await show()
  await select('角色联络人')
  await panel
    .getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true })
    .click()
  await save()
  await show()
  await panel.getByRole('button', { name: '绑定当前聊天到已保存 Persona', exact: true }).click()
  await expect(panel.getByRole('button', { name: '解除当前聊天绑定', exact: true })).toBeVisible()
  await select('旅人')
  await save()
  await show()
  await expect(
    panel.getByText('当前为临时 Persona，重新进入聊天时会恢复绑定或默认选择。', { exact: true }),
  ).toBeVisible()
  await close()
  await page.reload()
  await expect(
    page.getByRole('button', { name: '我的 Persona：角色联络人', exact: true }),
  ).toBeVisible()
  await show()
  await panel.getByRole('button', { name: '解除当前聊天绑定', exact: true }).click()
  await expect(
    panel.getByRole('button', { name: '绑定当前聊天到已保存 Persona', exact: true }),
  ).toBeVisible()
  await panel
    .getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true })
    .click()
  await save()
  await page.reload()
  await expect(
    page.getByRole('button', { name: '我的 Persona：默认记录者', exact: true }),
  ).toBeVisible()
  await show()
  await select('旅人')
  await panel
    .getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true })
    .click()
  await save()
  await show()
  await select('角色联络人')
  await panel.getByText('允许一个角色连接多个 Persona', { exact: true }).click()
  await panel
    .getByRole('button', { name: '切换当前角色与所选 Persona 的连接', exact: true })
    .click()
  await save()
  await page.reload()
  const choosing = panel.getByRole('region', { name: '选择聊天 Persona', exact: true })
  await expect(choosing).toBeVisible()
  await expect(record.getByRole('button', { name: '保存发言', exact: true })).toBeDisabled()
  await panel.getByText('自动把选择绑定到聊天', { exact: true }).click()
  await expect(
    choosing.getByRole('button', { name: '使用所选 Persona', exact: true }),
  ).toBeDisabled()
  await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
  await expect(choosing).toBeVisible()
  const initialChoice = choosing.getByRole('radio', { name: '角色联络人', exact: true })
  await initialChoice.focus()
  await initialChoice.press('Space')
  await choosing.getByRole('button', { name: '使用所选 Persona', exact: true }).click()
  await expect(panel).toBeHidden()
  await show()
  await panel.getByRole('button', { name: '解除当前聊天绑定', exact: true }).click()
  await close()
  await page.reload()
  await expect(choosing).toBeVisible()
  const radio = choosing.getByRole('radio', { name: '旅人', exact: true })
  await radio.focus()
  await radio.press('Space')
  await choosing.getByRole('button', { name: '使用所选 Persona', exact: true }).click()
  await expect(panel).toBeHidden()
  await page.reload()
  await expect(page.getByRole('button', { name: '我的 Persona：旅人', exact: true })).toBeVisible()
  await expect(choosing).toHaveCount(0)
  await expect(
    record
      .getByRole('listitem')
      .filter({
        hasText: '保留旅人的旧身份',
        has: page.getByRole('checkbox', { name: /选择消息/ }),
      })
      .locator('strong')
      .first(),
  ).toHaveText('旅人')
})

test('installed persona binding proof waits for delayed chat and Persona entry refreshes before selecting', async ({
  page,
}, testInfo) => {
  test.setTimeout(90_000)
  page.setDefaultTimeout(7000)
  await fixture(page, true)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('安装脚本的原聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await expect(
    page
      .getByRole('region', { name: '聊天记录', exact: true })
      .getByRole('heading', { name: '安装脚本的原聊天', exact: true }),
  ).toBeVisible()
  let delayRefresh = false
  let delayEntry = false
  page.on('request', (request) => {
    if (request.method() === 'PUT' && new URL(request.url()).pathname.endsWith('/binding'))
      delayRefresh = true
    if (
      request.method() === 'PUT' &&
      new URL(request.url()).pathname === '/api/v1/tavern/personas' &&
      request.postDataJSON()?.draft?.autoLock === true
    )
      delayEntry = true
  })
  await page.route('**/api/v1/ai/conversations/*', async (route) => {
    if (route.request().method() === 'GET' && delayRefresh) {
      delayRefresh = false
      await new Promise((resolve) => setTimeout(resolve, 1500))
    }
    await route.fallback()
  })
  await page.route('**/api/v1/tavern/personas/conversations/*/enter', async (route) => {
    if (delayEntry && route.request().method() === 'POST') {
      delayEntry = false
      await new Promise((resolve) => setTimeout(resolve, 1500))
    }
    await route.fallback()
  })
  const { verifyInstalledPersonaBindings } =
    await import('../../deploy/validation/installed_tavern_persona_bindings.mjs')
  const lab = testInfo.outputPath('installed-helper')
  await mkdir(lab, { recursive: true })
  const read = (target: Page, path: string) =>
    target.evaluate(async (path) => {
      const response = await fetch(path, { credentials: 'same-origin' })
      return { status: response.status, data: await response.json() }
    }, path)
  const proof = await verifyInstalledPersonaBindings({ page, read, lab })
  expect(proof.chatBeforeCharacter).toBe(true)
  expect(proof.characterBeforeDefault).toBe(true)
  expect(proof.autoLockBypassesRepeatedChoice).toBe(true)
})

test('chat and saved Persona world book controls keep separate target scopes', async ({ page }) => {
  await fixture(page, true)
  const bindings = await bindingFixture(page)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('世界书连接的聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await page.getByRole('button', { name: '聊天世界书', exact: true }).click()
  await chooseBinding(page, '潮汐资料')
  await saveBinding(page, '聊天世界书')
  expect(bindings.writes[0]?.scope).toBe('chat')
  expect(bindings.writes[0]?.targetId).toBe(new URL(page.url()).pathname.split('/').at(-1))
  await page
    .getByRole('dialog', { name: '聊天世界书', exact: true })
    .getByRole('button', { name: '关闭', exact: true })
    .click()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  await panel.getByRole('button', { name: '添加 Persona', exact: true }).click()
  await expect(panel.getByRole('button', { name: 'Persona 世界书', exact: true })).toHaveCount(0)
  await panel.getByLabel('Persona 名称 1', { exact: true }).fill('世界书的 Persona')
  await panel.getByRole('button', { name: '保存 Persona', exact: true }).click()
  await expect(panel).toBeHidden()
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  await panel.getByRole('button', { name: 'Persona 世界书', exact: true }).click()
  await chooseBinding(page, '灯塔资料')
  await saveBinding(page, 'Persona 世界书')
  expect(bindings.writes[1]?.scope).toBe('persona')
  expect(bindings.writes[1]?.targetId).not.toBe(bindings.writes[0]?.targetId)
  expect(bindings.writes[1]?.bookIds).toEqual([bindings.books[1]!.id])
})

test('Persona backup review fixes current world book versions and distinguishes legacy preservation', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const control = await fixture(page, true)
  const personaId = 'f0dd07ed-8849-426e-a49b-25e7c39cf0a3'
  const bookId = '49835dad-026d-4552-861f-b430b5928874'
  const state: TavernPersonaSettings = {
    version: 3,
    draft: {
      personas: [
        {
          id: personaId,
          name: '连接备份身份',
          title: '',
          description: '',
          position: 'prompt',
          depth: 4,
          role: 'system',
        },
      ],
      activeId: personaId,
      defaultId: null,
    },
    worldBookBindings: [{ personaId, version: 7, bookId }],
  }
  control.setPersonas(state)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByRole('button', { name: /^我的 Persona/ }).click()
  const panel = page.getByRole('dialog', { name: '我的 Persona', exact: true })
  const input = panel.getByLabel('Persona 备份文件', { exact: true })
  const backup = {
    format: 'whaledeck.personas',
    schemaVersion: 2,
    draft: state.draft,
    worldBooks: [{ personaId, bookId: null }],
  }
  const upload = (value: unknown) =>
    input.setInputFiles({
      name: 'links.json',
      mimeType: 'application/json',
      buffer: Buffer.from(JSON.stringify(value)),
    })
  await upload(backup)
  const review = panel.getByRole('region', { name: '确认恢复 Persona 配置', exact: true })
  await expect(
    review.getByText('同时替换专属世界书连接，无法使用的书籍会跳过；不会恢复世界书正文。', {
      exact: true,
    }),
  ).toBeVisible()
  const changed = { ...state, worldBookBindings: [{ personaId, version: 8, bookId: null }] }
  control.setPersonas(changed)
  const commands: unknown[] = []
  await page.route('**/api/v1/tavern/personas/restore', (route) => {
    commands.push(route.request().postDataJSON())
    return route.fulfill({ status: 409, json: { code: 'TAVERN_PERSONA_CHANGED' } })
  })
  await review.getByText('我已核对，替换当前 Persona 配置', { exact: true }).click()
  await review.getByRole('button', { name: '确认恢复 Persona 配置', exact: true }).click()
  await expect(
    panel.getByText('Persona 已在其他页面修改。草稿已保留，请核对后重新加载。', { exact: true }),
  ).toBeVisible()
  expect(commands).toEqual([
    { expectedVersion: 3, backup, expectedWorldBookBindings: state.worldBookBindings },
  ])
  await expect(review).toBeVisible()
  await review.getByRole('button', { name: '取消恢复 Persona 配置', exact: true }).click()
  await upload(backup)
  await review.getByText('我已核对，替换当前 Persona 配置', { exact: true }).click()
  await review.getByRole('button', { name: '确认恢复 Persona 配置', exact: true }).click()
  await expect.poll(() => commands.length).toBe(2)
  expect(commands[1]).toEqual({
    expectedVersion: 3,
    backup,
    expectedWorldBookBindings: changed.worldBookBindings,
  })
  await review.getByRole('button', { name: '取消恢复 Persona 配置', exact: true }).click()
  await upload({ format: backup.format, schemaVersion: 1, draft: backup.draft })
  await expect(
    review.getByText('这是旧版备份：相同身份的现有世界书连接保持。', { exact: true }),
  ).toBeVisible()
  expect(commands).toHaveLength(2)
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
    .toBeLessThanOrEqual(390)
})

test('context inspection waits for automatic Persona entry before enabling a stable inspection', async ({
  page,
}) => {
  await fixture(page, true)
  let release!: () => void,
    entered!: () => void,
    calls = 0
  const held = new Promise<void>((resolve) => {
    release = resolve
  })
  const started = new Promise<void>((resolve) => {
    entered = resolve
  })
  await page.route('**/api/v1/tavern/personas/conversations/*/enter', async (route) => {
    entered()
    await held
    await route.fallback()
  })
  await page.route('**/api/v1/ai/conversations/*/context?**', async (route) => {
    calls++
    await route.fallback()
  })
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('等待身份进入的上下文')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await started
  const inspect = page.getByRole('button', { name: '检查基础上下文', exact: true })
  try {
    await expect(inspect).toBeDisabled()
    expect(calls).toBe(0)
  } finally {
    release()
  }
  await expect(inspect).toBeEnabled()
  await inspect.click()
  const panel = page.getByRole('region', { name: '基础上下文检查', exact: true })
  await expect(panel.getByRole('region', { name: '世界书来源快照', exact: true })).toBeVisible()
  expect(calls).toBe(1)
})

test('world scan follows every saved context generation mode and clears results between modes', async ({
  page,
}) => {
  await fixture(page, true)
  const queries: string[] = []
  await page.route('**/api/v1/ai/conversations/*/worldbook-scan?*', (route) => {
    const mode = new URL(route.request().url()).searchParams.get('generationMode')!
    queries.push(mode)
    return route.fulfill({
      json: {
        settingsVersion: 1,
        settings: { depth: 2, includeNames: true, caseSensitive: false, wholeWords: false },
        entries: 5,
        matched: 0,
        unresolved: 2,
        workBytes: 0,
        nextOffset: null,
        snapshotHash: mode,
        activationEvaluated: false,
        promptApplied: false,
        generationMode: mode,
        items: [
          'generation-filtered',
          'character-filtered',
          'tag-filtered',
          'requires-filter-mapping',
          'invalid-filter',
        ].map((status, uid) => ({
          bookId: 'filter-book',
          bookVersion: 1,
          uid,
          title: mode + '-' + uid,
          status,
          depth: 2,
          sourceScope: ['global', 'character', 'persona', 'chat', 'global'][uid],
        })),
      },
    })
  })
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('过滤生成场景')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await page.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const panel = page.getByRole('region', { name: '世界书关键词检查', exact: true })
  const promptModes = [
    ['normal', '普通生成'],
    ['continue', '继续'],
    ['impersonate', '代写'],
    ['swipe', '候选回复'],
    ['regenerate', '重新生成'],
    ['quiet', '静默生成'],
  ] as const
  const { inspectInstalledWorldFilterMode } =
    await import('../../deploy/validation/installed_tavern_world_filters.mjs')
  const read = (target: Page, path: string) =>
    target.evaluate(async (path) => {
      const response = await fetch(path, { credentials: 'same-origin' })
      return { status: response.status, data: await response.json() }
    }, path)
  const conversationId = new URL(page.url()).pathname.split('/').at(-1)!
  for (const [mode, label] of promptModes) {
    await inspectInstalledWorldFilterMode({
      page,
      read,
      expect,
      conversationId,
      mode,
      label,
      verifyCleared: mode !== 'normal',
    })
    await expect(panel.getByRole('listitem')).toHaveCount(5)
    await expect(panel.getByRole('listitem').first()).toContainText(mode + '-0')
    await expect(panel.getByRole('listitem').nth(0)).toContainText('当前生成场景不适用')
    await expect(panel.getByRole('listitem').nth(0)).toContainText('全局来源')
    await expect(panel.getByRole('listitem').nth(1)).toContainText('角色来源')
    await expect(panel.getByRole('listitem').nth(2)).toContainText('Persona来源')
    await expect(panel.getByRole('listitem').nth(3)).toContainText('聊天来源')
    await expect(panel.getByRole('listitem').nth(1)).toContainText('当前角色不符合过滤条件')
    await expect(panel.getByRole('listitem').nth(2)).toContainText('当前角色标签不符合过滤条件')
    await expect(panel.getByRole('listitem').nth(3)).toContainText(
      '角色或标签引用需要明确映射，尚未判定',
    )
    await expect(panel.getByRole('listitem').nth(4)).toContainText('条目过滤字段无效，尚未判定')
  }
  expect(queries).toEqual(promptModes.flatMap(([mode]) => [mode, mode]))
})

test('world book keyword inspection paginates one snapshot and clears private results after changes', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await fixture(page, true)
  let failure = 0
  const queries: URLSearchParams[] = []
  await page.route('**/api/v1/ai/conversations/*/worldbook-scan?*', (route) => {
    const query = new URL(route.request().url()).searchParams
    queries.push(query)
    if (failure)
      return route.fulfill({
        status: failure,
        json: { code: failure === 409 ? 'TAVERN_WORLD_SCAN_CHANGED' : 'TAVERN_USE_NOT_GRANTED' },
      })
    const offset = Number(query.get('offset'))
    return route.fulfill({
      json: {
        settingsVersion: 7,
        settings: { depth: 2, includeNames: true, caseSensitive: false, wholeWords: false },
        entries: 31,
        matched: 30,
        unresolved: 1,
        workBytes: 1000,
        nextOffset: offset ? null : 30,
        snapshotHash: 'FIXED_SCAN_SNAPSHOT',
        activationEvaluated: false,
        promptApplied: false,
        items: Array.from({ length: offset ? 1 : 30 }, (_, index) => ({
          bookId: 'book',
          bookVersion: 3,
          uid: offset + index,
          title: offset ? '<img src=x onerror=alert(1)>' : '关键词条目 ' + index,
          status: offset ? 'regex-timeout' : 'matched',
          depth: 2,
        })),
      },
    })
  })
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('关键词检查聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await page.getByRole('button', { name: '检查基础上下文', exact: true }).click()
  const panel = page.getByRole('region', { name: '世界书关键词检查', exact: true })
  await panel.getByRole('button', { name: '检查已保存世界书关键词', exact: true }).click()
  await expect(panel.getByRole('listitem')).toHaveCount(30)
  await expect(panel.getByText(/最终激活与注入尚未执行/)).toBeVisible()
  await panel.getByRole('button', { name: '下一页扫描结果', exact: true }).click()
  await expect(panel.getByRole('listitem')).toHaveCount(1)
  await expect(panel.getByRole('listitem')).toContainText('<img src=x onerror=alert(1)>')
  await expect(panel.locator('img')).toHaveCount(0)
  await expect(panel.getByRole('listitem')).toContainText('正则达到时限，尚未判定')
  expect(queries[1]?.get('snapshot')).toBe('FIXED_SCAN_SNAPSHOT')
  failure = 409
  await panel.getByRole('button', { name: '上一页扫描结果', exact: true }).click()
  await expect(
    panel.getByText('扫描来源或时间偏好已变化，或结果已过期，请重新检查全部条目。', {
      exact: true,
    }),
  ).toBeVisible()
  await expect(panel.getByRole('listitem')).toHaveCount(0)
  failure = 0
  await panel.getByRole('button', { name: '检查已保存世界书关键词', exact: true }).click()
  await expect(panel.getByRole('listitem')).toHaveCount(30)
  expect(queries.at(-1)?.has('snapshot')).toBe(false)
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
    .toBeLessThanOrEqual(390)
  failure = 403
  await panel.getByRole('button', { name: '下一页扫描结果', exact: true }).click()
  await expect(panel).toHaveCount(0)
  await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
})

const globalRegexTarget = '00000000-0000-0000-0000-000000000000'
function regexFixtureState() {
  const script: TavernRegexScript = {
    id: 'original',
    scriptName: '原有正则',
    findRegex: '/seed/g',
    replaceString: 'one',
    trimStrings: [],
    placement: [5],
    disabled: false,
    markdownOnly: false,
    promptOnly: true,
    runOnEdit: false,
    substituteRegex: 0,
    minDepth: null,
    maxDepth: null,
    source: { vendor: { keep: '<img src=x onerror=alert(1)>' }, legacy: null },
  }
  return {
    scopes: new Map<string, TavernRegexSettings>([
      [
        globalRegexTarget,
        { targetId: globalRegexTarget, version: 3, enabled: true, scripts: [script] },
      ],
      [characterId, { targetId: characterId, version: 0, enabled: false, scripts: [] }],
    ]),
    denied: false,
    compareKnownRules: false,
    characterVersion: 1,
    writes: 0,
    tests: 0,
  }
}
async function regexFixtureRoutes(page: Page, state: ReturnType<typeof regexFixtureState>) {
  await page.route('**/api/v1/tavern/regex/**', async (route) => {
    if (state.denied) return route.fulfill({ status: 403, json: {} })
    const request = route.request(),
      url = new URL(request.url())
    const rest = url.pathname.split('/tavern/regex/')[1]!,
      [id, operation] = rest.split('/')
    const respond = (json: unknown, status = 200) => route.fulfill({ json, status })
    if (rest === 'test') {
      const body = request.postDataJSON()
      expect(request.headers()['x-xsrf-token']).toBe('local-browser')
      expect(body.globalVersion).toBe(state.scopes.get(globalRegexTarget)!.version)
      expect(body.characterVersion).toBe(state.scopes.get(characterId)!.version)
      expect(body.conversationVersion).toBeGreaterThan(0)
      expect(body.text).toBe('seed')
      expect(body.context.isPrompt).toBe(true)
      state.tests++
      if (state.compareKnownRules) {
        expect(body.context.depth).toBe(2)
        const global = state.scopes.get(globalRegexTarget)!,
          role = state.scopes.get(characterId)!
        // Contract fixture for these two known literal patterns; real ECMAScript is verified natively and in the VM.
        const output = role.enabled
          ? characterName + ':stage <img src=x onerror=alert(1)>'
          : 'stage'
        return respond({
          globalVersion: global.version,
          characterVersion: role.version,
          conversationVersion: body.conversationVersion,
          persisted: false,
          result: {
            text: output,
            decisions: [
              { scope: 'global', id: global.scripts[0]!.id, status: 'applied', matches: 1 },
              {
                scope: 'character',
                id: role.scripts[0]!.id,
                status: role.enabled ? 'applied' : 'scope-not-allowed',
                matches: role.enabled ? 1 : 0,
              },
            ],
          },
        })
      }
      return respond({
        globalVersion: body.globalVersion,
        characterVersion: body.characterVersion,
        conversationVersion: body.conversationVersion,
        persisted: false,
        result: {
          text: '<img src=x onerror=alert(1)> 对照输出',
          decisions: [
            {
              scope: 'character',
              id: state.scopes.get(characterId)!.scripts[0]?.id,
              status: 'applied',
              matches: 1,
            },
          ],
        },
      })
    }
    const current = state.scopes.get(id!)!
    if (request.method() === 'GET' && !operation) return respond(current)
    if (request.method() === 'GET' && operation === 'export') {
      if (Number(url.searchParams.get('expectedVersion')) !== current.version)
        return respond({ code: 'TAVERN_REGEX_CHANGED' }, 409)
      return respond({
        schemaVersion: 1,
        scripts: current.scripts.map((rule) => ({
          ...rule.source,
          ...Object.fromEntries(Object.entries(rule).filter(([key]) => key !== 'source')),
        })),
      })
    }
    expect(request.headers()['x-xsrf-token']).toBe('local-browser')
    const body = request.postDataJSON()
    const expected =
      operation === 'import'
        ? Number(url.searchParams.get('expectedVersion'))
        : body.expectedVersion
    if (expected !== current.version) return respond({ code: 'TAVERN_REGEX_CHANGED' }, 409)
    if (operation === 'move') {
      const target = state.scopes.get(body.targetId)!
      if (body.targetExpectedVersion !== target.version)
        return respond({ code: 'TAVERN_REGEX_CHANGED' }, 409)
      const script = current.scripts.find((rule) => rule.id === body.scriptId)!
      expect(script).toBeTruthy()
      expect(target.scripts.some((rule) => rule.id === script.id)).toBe(false)
      const from = {
        ...current,
        version: current.version + 1,
        scripts: current.scripts.filter((rule) => rule.id !== script.id),
      }
      const to = {
        ...target,
        version: target.version + 1,
        scripts: [...target.scripts, structuredClone(script)],
      }
      state.scopes.set(id!, from)
      state.scopes.set(body.targetId, to)
      if (id === characterId || body.targetId === characterId) state.characterVersion++
      state.writes++
      return respond({ source: from, target: to })
    }
    if (operation === 'import') {
      if (!Array.isArray(body.scripts)) return respond({ code: 'TAVERN_REGEX_INVALID' }, 400)
      const scripts: TavernRegexScript[] = body.scripts.map((raw: Record<string, unknown>) => ({
        id: String(raw.id),
        scriptName: String(raw.scriptName),
        findRegex: String(raw.findRegex),
        replaceString: String(raw.replaceString),
        trimStrings: (raw.trimStrings as string[] | undefined) ?? [],
        placement: (raw.placement as number[] | undefined) ?? [5],
        disabled: Boolean(raw.disabled),
        markdownOnly: Boolean(raw.markdownOnly),
        promptOnly: Boolean(raw.promptOnly),
        runOnEdit: Boolean(raw.runOnEdit),
        substituteRegex: Number(raw.substituteRegex ?? 0),
        minDepth: (raw.minDepth as number | null | undefined) ?? null,
        maxDepth: (raw.maxDepth as number | null | undefined) ?? null,
        source: structuredClone(raw),
      }))
      const next = { ...current, version: current.version + 1, scripts }
      state.scopes.set(id!, next)
      if (id === characterId) state.characterVersion++
      state.writes++
      return respond(next)
    }
    const next = {
      ...current,
      version: current.version + 1,
      enabled: body.enabled,
      scripts: body.scripts,
    }
    state.scopes.set(id!, structuredClone(next))
    if (id === characterId) state.characterVersion++
    state.writes++
    return respond(next)
  })
}
async function openRegexFixture(page: Page, state: ReturnType<typeof regexFixtureState>) {
  await fixture(page, true)
  await regexFixtureRoutes(page, state)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('正则配置与对照')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await page.getByRole('button', { name: '正则规则', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '正则规则', exact: true })
  await expect(dialog.getByLabel('规则名称', { exact: true })).toHaveValue(
    state.scopes.get(globalRegexTarget)!.scripts[0]!.scriptName,
  )
  return dialog
}
async function respondRegexConfirmation(page: Page, name: '确认' | '取消' = '确认') {
  const confirmation = page.getByRole('dialog', { name: '确认操作', exact: true })
  await confirmation.getByRole('button', { name, exact: true }).click()
  await expect(confirmation).toBeHidden()
}
for (const width of [1440, 390])
  test(`regex scopes preserve opaque metadata, import atomically, move with consent and render tests safely at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 900 })
    await page.emulateMedia({ colorScheme: 'dark' })
    const errors: string[] = []
    page.on('pageerror', (reason) => errors.push(reason.message))
    const state = regexFixtureState(),
      dialog = await openRegexFixture(page, state)
    const longName = 'R'.repeat(120)
    await dialog.getByLabel('规则名称', { exact: true }).fill(longName)
    await dialog.getByText('限制最小深度', { exact: true }).click()
    await expect(dialog.getByRole('checkbox', { name: '限制最小深度', exact: true })).toBeChecked()
    await dialog.getByRole('spinbutton', { name: '最小深度', exact: true }).fill('2')
    await dialog.getByRole('spinbutton', { name: '最小深度', exact: true }).blur()
    await dialog.getByRole('button', { name: '新增移除片段', exact: true }).click()
    await dialog.getByLabel('移除片段 1', { exact: true }).fill('第一行\n第二行')
    await dialog.getByRole('button', { name: '复制当前规则', exact: true }).click()
    await dialog.getByLabel('规则名称', { exact: true }).fill('复制规则')
    await dialog.getByText('停用此规则', { exact: true }).click()
    await expect(dialog.getByRole('checkbox', { name: '停用此规则', exact: true })).toBeChecked()
    await dialog.getByRole('button', { name: '上移规则', exact: true }).click()
    await dialog.getByRole('button', { name: '保存正则规则', exact: true }).click()
    await expect(dialog.getByText('正则规则已保存。', { exact: true })).toBeVisible()
    const saved = state.scopes.get(globalRegexTarget)!
    expect(saved.scripts.map((rule) => rule.scriptName)).toEqual(['复制规则', longName])
    expect(saved.scripts[0]!.id).not.toBe(saved.scripts[1]!.id)
    expect(saved.scripts[0]!.source).toEqual(saved.scripts[1]!.source)
    expect(saved.scripts[0]!.trimStrings).toEqual(['第一行\n第二行'])
    expect(saved.scripts[0]!.minDepth).toBe(2)
    expect(saved.scripts[0]!.disabled).toBe(true)
    await dialog.getByLabel('规则名称', { exact: true }).fill('失败后保留草稿')
    await dialog
      .getByLabel('导入正则文件', { exact: true })
      .setInputFiles({ name: 'bad.json', mimeType: 'application/json', buffer: Buffer.from('{}') })
    await respondRegexConfirmation(page)
    await expect(
      dialog.getByText('规则字段、文件格式或捕获引用无效。草稿已保留。', { exact: true }),
    ).toBeVisible()
    await expect(dialog.getByLabel('规则名称', { exact: true })).toHaveValue('失败后保留草稿')
    expect(state.scopes.get(globalRegexTarget)!.version).toBe(4)
    await dialog.getByRole('button', { name: '重新读取规则', exact: true }).click()
    await respondRegexConfirmation(page)
    const raw = {
      id: 'imported',
      scriptName: '导入规则',
      findRegex: '/seed/g',
      replaceString: '{{char}}-$0',
      placement: [5],
      promptOnly: true,
      vendor: { keep: '<img src=x onerror=alert(1)>' },
      characterAllowed: true,
    }
    await dialog.getByLabel('导入正则文件', { exact: true }).setInputFiles({
      name: 'rules.json',
      mimeType: 'application/json',
      buffer: Buffer.from(JSON.stringify({ schemaVersion: 1, enabled: true, scripts: [raw] })),
    })
    await respondRegexConfirmation(page)
    await expect(dialog.getByLabel('规则名称', { exact: true })).toHaveValue('导入规则')
    const downloading = page.waitForEvent('download')
    await dialog.getByRole('button', { name: '导出已保存规则', exact: true }).click()
    const file = await downloading,
      exported = JSON.parse(await readFile((await file.path())!, 'utf8'))
    expect(exported.scripts[0].vendor).toEqual(raw.vendor)
    await dialog.getByRole('button', { name: '移动到当前角色', exact: true }).click()
    await respondRegexConfirmation(page)
    await expect(dialog.getByText('规则已完整移动。', { exact: true })).toBeVisible()
    expect(state.scopes.get(globalRegexTarget)!.scripts).toHaveLength(0)
    expect(state.scopes.get(characterId)!.enabled).toBe(false)
    await dialog.getByRole('button', { name: '当前角色规则', exact: true }).click()
    await expect(
      dialog.getByRole('checkbox', { name: '允许执行当前角色规则', exact: true }),
    ).not.toBeChecked()
    await dialog.getByText('允许执行当前角色规则', { exact: true }).click()
    await expect(
      dialog.getByRole('checkbox', { name: '允许执行当前角色规则', exact: true }),
    ).toBeChecked()
    await dialog.getByRole('button', { name: '保存正则规则', exact: true }).click()
    await expect(dialog.getByText('正则规则已保存。', { exact: true })).toBeVisible()
    await dialog.getByLabel('正则测试输入', { exact: true }).fill('seed')
    await dialog.getByRole('button', { name: '运行正则对照', exact: true }).click()
    await expect(dialog.getByLabel('正则测试输出', { exact: true })).toHaveText(
      '<img src=x onerror=alert(1)> 对照输出',
    )
    await expect(dialog.locator('img')).toHaveCount(0)
    expect(state.tests).toBe(1)
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    await page.screenshot({ path: testInfo.outputPath(`regex-${width}.png`), fullPage: true })
    await dialog.getByRole('button', { name: '移除当前规则', exact: true }).click()
    await dialog.getByRole('button', { name: '保存正则规则', exact: true }).click()
    await expect(dialog.getByText('正则规则已保存。', { exact: true })).toBeVisible()
    expect(state.scopes.get(characterId)!.scripts).toHaveLength(0)
    expect(errors).toEqual([])
  })

test('regex competing tabs retain drafts on actual version conflict and clear private forms after denial', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const state = regexFixtureState(),
    first = await openRegexFixture(page, state)
  await first.getByLabel('替换文本', { exact: true }).fill('首个标签页的草稿')
  const secondPage = await page.context().newPage()
  try {
    const second = await openRegexFixture(secondPage, state)
    await second.getByLabel('替换文本', { exact: true }).fill('竞争标签页已保存')
    await second.getByRole('button', { name: '保存正则规则', exact: true }).click()
    await expect(second.getByText('正则规则已保存。', { exact: true })).toBeVisible()
    await first.getByRole('button', { name: '保存正则规则', exact: true }).click()
    await expect(
      first.getByText('规则已被其他会话修改。草稿保留，请明确保留或放弃后重新读取。', {
        exact: true,
      }),
    ).toBeVisible()
    await expect(first.getByLabel('替换文本', { exact: true })).toHaveValue('首个标签页的草稿')
    await first.getByRole('button', { name: '保留正则草稿', exact: true }).click()
    await first.getByRole('button', { name: '放弃正则草稿并重载', exact: true }).click()
    await respondRegexConfirmation(page, '取消')
    await expect(first.getByLabel('替换文本', { exact: true })).toHaveValue('首个标签页的草稿')
    await first.getByRole('button', { name: '放弃正则草稿并重载', exact: true }).click()
    await respondRegexConfirmation(page)
    await expect(first.getByLabel('替换文本', { exact: true })).toHaveValue('竞争标签页已保存')
    state.denied = true
    await first.getByRole('button', { name: '保存正则规则', exact: true }).click()
    await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
    await expect(first).toHaveCount(0)
    expect(state.scopes.get(globalRegexTarget)!.version).toBe(4)
  } finally {
    await secondPage.close()
  }
})

test('installed regex helper verifies consent, read-only comparison, conflicts and restoration through product controls', async ({
  page,
}, testInfo) => {
  test.setTimeout(120_000)
  const control = await fixture(page, true),
    state = regexFixtureState()
  state.scopes.get(globalRegexTarget)!.scripts = []
  state.compareKnownRules = true
  await regexFixtureRoutes(page, state)
  await page.route(
    (url) =>
      url.pathname === '/api/v1/tavern/characters/' + characterId ||
      url.pathname === '/api/v1/tavern/characters/' + characterId + '/card',
    async (route) => {
      const url = new URL(route.request().url())
      if (!url.pathname.endsWith('/card'))
        return route.fulfill({
          json: {
            id: characterId,
            version: state.characterVersion,
            draft: { name: characterName },
          },
        })
      if (Number(url.searchParams.get('expectedVersion')) !== state.characterVersion)
        return route.fulfill({ status: 409, json: { code: 'TAVERN_CHARACTER_VERSION_CHANGED' } })
      return route.fulfill({
        json: {
          data: {
            extensions: {
              regex_scripts: state.scopes.get(characterId)!.scripts.map((rule) => ({
                ...rule.source,
                ...Object.fromEntries(Object.entries(rule).filter(([key]) => key !== 'source')),
              })),
            },
          },
        },
      })
    },
  )
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('共享正则实装验收')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  const lab = testInfo.outputPath('installed-helper')
  await mkdir(lab, { recursive: true })
  const errors: string[] = []
  page.on('pageerror', (reason) => errors.push(reason.message))
  const read = (target: Page, path: string) =>
    target.evaluate(async (path) => {
      const response = await fetch(path, { credentials: 'same-origin' })
      return { status: response.status, data: await response.json() }
    }, path)
  const { verifyInstalledRegex } =
    await import('../../deploy/validation/installed_tavern_regex.mjs')
  const proof = await verifyInstalledRegex({
    page,
    read,
    expect,
    lab,
    preparePage: async (other: Page) => {
      await fixture(other, true, control.rows)
      await regexFixtureRoutes(other, state)
    },
  })
  expect(proof.createdCopiedReorderedAndDeleted).toBe(true)
  expect(proof.moveFencedBothVersions).toBe(true)
  expect(proof.importedScopeConsentPreserved).toBe(true)
  expect(proof.opaqueMetadataRoundTripped).toBe(true)
  expect(proof.readOnlyIdentityMacroComparison).toBe(true)
  expect(proof.literalOutputVerified).toBe(true)
  expect(proof.invalidImportAtomic).toBe(true)
  expect(proof.competingTabConflictVerified).toBe(true)
  expect(proof.explicitKeepCancelDiscardVerified).toBe(true)
  expect(proof.originalEmptyScopesRestored).toBe(true)
  expect(proof.chatAndHistoryUnchanged).toBe(true)
  expect(proof.cardScopeExportVerified).toBe(true)
  expect(proof.staleCardExportRejected).toBe(true)
  expect(proof.cardRulesClearedOnRestore).toBe(true)
  expect(proof.finalModelPromptVerified).toBe(false)
  expect(proof.stscriptIntegrationVerified).toBe(false)
  expect(state.tests).toBe(2)
  expect(errors).toEqual([])
})

test('installed Tavern runner rejects cross-account variable scope mistakes before a VM launch', async () => {
  const { spawnSync } = await import('node:child_process')
  const { fileURLToPath } = await import('node:url')
  const result = spawnSync(
    process.execPath,
    [
      '--test',
      fileURLToPath(
        new URL('../../deploy/validation/test_installed_tavern_runner.mjs', import.meta.url),
      ),
    ],
    { encoding: 'utf8' },
  )
  expect(result.status, result.stdout + result.stderr).toBe(0)
})

async function authorNoteFixture(page: Page) {
  const control = await fixture(page, true)
  let defaults: TavernAuthorNoteSettings = {
    version: 0,
    allowWorldScan: false,
    draft: { content: '', interval: 1, position: 1, depth: 4, role: 0 },
  }
  const chats = new Map<string, TavernChatAuthorNote>()
  const state = { conflict: false, revoked: false, writes: 0 }
  await page.route(
    /\/api\/v1\/(tavern\/author-note-defaults|ai\/conversations\/[^/]+\/author-note)(\?|$)/,
    async (route) => {
      if (state.revoked) return route.fulfill({ status: 403, json: {} })
      const request = route.request(),
        url = new URL(request.url())
      const body = request.method() === 'PUT' ? request.postDataJSON() : null
      if (body) {
        state.writes++
        expect(request.headers()['x-xsrf-token']).toBe('local-browser')
        if (state.conflict)
          return route.fulfill({ status: 409, json: { code: 'TAVERN_AUTHOR_NOTE_CHANGED' } })
      }
      if (url.pathname.endsWith('/author-note-defaults')) {
        if (body) {
          expect(body.expectedVersion).toBe(defaults.version)
          defaults = {
            version: defaults.version + 1,
            draft: body.draft,
            allowWorldScan: body.allowWorldScan,
          }
        }
        return route.fulfill({ json: defaults })
      }
      const id = url.pathname.split('/').at(-2)!,
        row = control.rows.get(id)
      if (!row) return route.fulfill({ status: 404, json: {} })
      const current = chats.get(id) ?? {
        conversationId: id,
        conversationVersion: row.conversation.version,
        draft: structuredClone(defaults.draft),
      }
      if (body) {
        if (body.expectedVersion !== row.conversation.version)
          return route.fulfill({ status: 409, json: { code: 'TAVERN_CHAT_VERSION_CHANGED' } })
        row.conversation.version++
        current.draft = body.draft
      } else expect(url.searchParams.get('expectedVersion')).toBe(String(row.conversation.version))
      current.conversationVersion = row.conversation.version
      chats.set(id, current)
      return route.fulfill({ json: current })
    },
  )
  return { ...control, state, chats, defaults: () => defaults }
}

for (const width of [390, 768, 1440])
  test(`author note defaults and empty chat overrides persist independently at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 1000 })
    const control = await authorNoteFixture(page)
    await page.goto('/ai/chat?characterId=' + characterId)
    await page.getByRole('button', { name: '作者注释', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '我的作者注释', exact: true })
    await dialog.getByLabel('作者注释正文', { exact: true }).fill('默认 {{user}}\n下一行')
    await dialog.getByText('允许世界书扫描作者注释（影响我的所有聊天）', { exact: true }).click()
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog.getByRole('status')).toContainText('作者注释已保存')
    expect(control.defaults().draft.content).toBe('默认 {{user}}\n下一行')
    expect(control.defaults().allowWorldScan).toBe(true)
    await dialog.getByRole('button', { name: '暂时关闭并保留草稿' }).click()
    await page.getByLabel('新聊天标题', { exact: true }).fill('作者注释独立配置')
    await page.getByRole('button', { name: '新建聊天', exact: true }).click()
    await page.getByRole('button', { name: '作者注释', exact: true }).click()
    await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue(
      '默认 {{user}}\n下一行',
    )
    await dialog.getByLabel('作者注释正文', { exact: true }).fill('')
    await dialog.getByRole('spinbutton', { name: '作者注释插入频率', exact: true }).fill('0')
    await dialog.getByRole('spinbutton', { name: '作者注释历史深度', exact: true }).fill('0')
    const roles = dialog.getByRole('combobox', { name: '作者注释消息角色', exact: true })
    await roles.focus()
    await roles.press('ArrowDown')
    await page.getByRole('option', { name: '助手', exact: true }).click()
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog.getByRole('status')).toContainText('作者注释已保存')
    expect([...control.chats.values()][0]!.draft).toEqual({
      content: '',
      interval: 0,
      position: 1,
      depth: 0,
      role: 2,
    })
    expect(control.defaults().draft.content).toBe('默认 {{user}}\n下一行')
    expect([...control.rows.values()][0]!.messages).toHaveLength(1)
    await page.screenshot({
      path: testInfo.outputPath('author-notes-' + width + '.png'),
      fullPage: true,
    })
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    await page.reload()
    await page.getByRole('button', { name: '作者注释', exact: true }).click()
    await expect(
      dialog.getByRole('spinbutton', { name: '作者注释插入频率', exact: true }),
    ).toHaveValue('0')
    await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('')
    expect(control.state.writes).toBe(2)
  })

for (const isChat of [false, true])
  test(`author note ${isChat ? 'chat' : 'default'} conflict retains drafts until explicit reload`, async ({
    page,
  }) => {
    const control = await authorNoteFixture(page)
    await page.goto('/ai/chat?characterId=' + characterId)
    if (isChat) {
      await page.getByLabel('新聊天标题', { exact: true }).fill('注释冲突')
      await page.getByRole('button', { name: '新建聊天', exact: true }).click()
    }
    await page.getByRole('button', { name: '作者注释', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '我的作者注释', exact: true })
    await dialog.getByLabel('作者注释正文', { exact: true }).fill('本地草稿 {{char}}')
    control.state.conflict = true
    if (isChat) [...control.rows.values()][0]!.conversation.version++
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog.getByText(/草稿已保留，请核对后重新加载/)).toBeVisible()
    await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue(
      '本地草稿 {{char}}',
    )
    await dialog.getByRole('button', { name: '暂时关闭并保留草稿' }).click()
    await page.getByRole('button', { name: '作者注释', exact: true }).click()
    await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue(
      '本地草稿 {{char}}',
    )
    await dialog.getByRole('button', { name: '放弃修改并重新加载', exact: true }).click()
    await page.getByRole('button', { name: '保留草稿', exact: true }).click()
    await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue(
      '本地草稿 {{char}}',
    )
    await dialog.getByRole('button', { name: '放弃修改并重新加载', exact: true }).click()
    await page.getByRole('button', { name: '放弃并重新加载', exact: true }).click()
    await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('')
    control.state.conflict = false
    await dialog.getByLabel('作者注释正文', { exact: true }).fill('重新核对后的草稿')
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog.getByRole('status')).toContainText('作者注释已保存')
    expect(control.state.writes).toBe(2)
  })

for (const isChat of [false, true])
  test(`author note ${isChat ? 'chat' : 'default'} permission revocation clears private drafts and closes dialog`, async ({
    page,
  }) => {
    const control = await authorNoteFixture(page)
    await page.goto('/ai/chat?characterId=' + characterId)
    if (isChat) {
      await page.getByLabel('新聊天标题', { exact: true }).fill('注释撤权')
      await page.getByRole('button', { name: '新建聊天', exact: true }).click()
    }
    await page.getByRole('button', { name: '作者注释', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: '我的作者注释', exact: true })
    await dialog.getByLabel('作者注释正文', { exact: true }).fill('撤权后必须清理的私有草稿')
    control.state.revoked = true
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog).toHaveCount(0)
    await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
    await expect(page.getByRole('button', { name: '作者注释', exact: true })).toHaveCount(0)
    expect(await page.locator('body').textContent()).not.toContain('撤权后必须清理的私有草稿')
    expect(control.state.writes).toBe(0)
  })

test('author note scope changes retain independent drafts and chat navigation clears the old draft', async ({
  page,
}) => {
  await authorNoteFixture(page)
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByLabel('新聊天标题', { exact: true }).fill('第一个注释聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await page.getByRole('button', { name: '作者注释', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '我的作者注释', exact: true })
  await dialog.getByLabel('作者注释正文', { exact: true }).fill('第一聊天的未保存草稿')
  await dialog.getByText('新聊天默认值', { exact: true }).click()
  await dialog.getByLabel('作者注释正文', { exact: true }).fill('独立默认草稿')
  await dialog.getByText('当前聊天', { exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue(
    '第一聊天的未保存草稿',
  )
  await dialog.getByText('新聊天默认值', { exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('独立默认草稿')
  await dialog.getByRole('button', { name: '暂时关闭并保留草稿' }).click()
  await page.getByLabel('新聊天标题', { exact: true }).fill('第二个注释聊天')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await page.getByRole('button', { name: '作者注释', exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('')
  await dialog.getByText('新聊天默认值', { exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('')
})

for (const width of [390, 768, 1440])
  test(`author note context shows the server counter and clears it after permission denial at ${width}px`, async ({
    page,
  }, testInfo) => {
    await fixture(page, true)
    await page.setViewportSize({ width, height: 1000 })
    let denied = false
    await page.route('**/api/v1/ai/conversations/*/context?*', async (route) => {
      if (denied) return route.fulfill({ status: 403, json: {} })
      return route.fulfill({
        json: {
          conversationId: new URL(route.request().url()).pathname.split('/').at(-2),
          conversationVersion: 1,
          characterId,
          characterVersion: 1,
          tokenizer: 'cl100k_base',
          maximumTextTokens: 8192,
          textTokens: 2,
          fitsTextBudget: true,
          excludedMessages: 1,
          snapshotHash: 'd'.repeat(64),
          authorNote: {
            settingsVersion: 3,
            userMessages: 3,
            messagesUntilInsertion: 0,
            counterDisabled: false,
            position: 1,
            depth: 0,
            role: 2,
            allowWorldScan: true,
            interval: 3,
          },
          items: [
            {
              kind: 'author-note',
              role: 'assistant',
              content: '服务端已保存注释',
              textTokens: 2,
              messageId: null,
            },
          ],
        },
      })
    })
    await page.goto('/ai/chat?characterId=' + characterId)
    await page.getByLabel('新聊天标题', { exact: true }).fill('服务端注释计数')
    await page.getByRole('button', { name: '新建聊天', exact: true }).click()
    await page.getByRole('button', { name: '检查基础上下文', exact: true }).click()
    const status = page.getByRole('region', { name: '作者注释状态', exact: true })
    await expect(status).toContainText('本次插入')
    await expect(status).toContainText('已读取 3 条用户发言')
    await expect(status).toContainText('频率计数 0')
    await expect(page.getByText('服务端已保存注释', { exact: true })).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    await page.screenshot({
      path: testInfo.outputPath('author-note-context-' + width + '.png'),
      fullPage: true,
    })
    denied = true
    await page.getByRole('button', { name: '检查基础上下文', exact: true }).click()
    await expect(status).toHaveCount(0)
    await expect(page.getByText('服务端已保存注释', { exact: true })).toHaveCount(0)
  })

async function characterAuthorNoteFixture(page: Page) {
  const control = await authorNoteFixture(page)
  const state = { characterVersion: 1, budget: false, denied: 0, writes: 0 }
  let current: TavernCharacterAuthorNoteSettings = {
    characterId,
    characterVersion: 1,
    version: 0,
    draft: { content: '', enabled: false, position: 0 },
  }
  await page.route('**/api/v1/tavern/characters/*/author-note', async (route) => {
    if (state.denied) return route.fulfill({ status: state.denied, json: {} })
    const request = route.request()
    expect(new URL(request.url()).pathname.split('/').at(-2)).toBe(characterId)
    if (request.method() === 'PUT') {
      state.writes++
      expect(request.headers()['x-xsrf-token']).toBe('local-browser')
      const body = request.postDataJSON()
      expect(Object.keys(body).sort()).toEqual([
        'draft',
        'expectedCharacterVersion',
        'expectedVersion',
      ])
      expect(Object.keys(body.draft).sort()).toEqual(['content', 'enabled', 'position'])
      if (state.budget)
        return route.fulfill({ status: 409, json: { code: 'TAVERN_AUTHOR_NOTE_BUDGET' } })
      if (
        body.expectedCharacterVersion !== state.characterVersion ||
        body.expectedVersion !== current.version
      )
        return route.fulfill({
          status: 409,
          json: { code: 'TAVERN_CHARACTER_AUTHOR_NOTE_CHANGED' },
        })
      current = { ...current, version: current.version + 1, draft: body.draft }
    }
    return route.fulfill({ json: { ...current, characterVersion: state.characterVersion } })
  })
  return { ...control, characterState: state, characterNote: () => current }
}

async function openCharacterAuthorNote(page: Page) {
  await page.goto('/ai/chat?characterId=' + characterId)
  await page.getByRole('button', { name: '作者注释', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '我的作者注释', exact: true })
  await dialog.getByText('当前角色', { exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('')
  return dialog
}

for (const width of [390, 768, 1440])
  test(`character author note saves composition and retains disabled content at ${width}px`, async ({
    page,
  }, testInfo) => {
    await page.setViewportSize({ width, height: 1000 })
    const control = await characterAuthorNoteFixture(page)
    const dialog = await openCharacterAuthorNote(page)
    const content = dialog.getByLabel('作者注释正文', { exact: true })
    await expect(
      dialog.getByRole('checkbox', { name: '启用当前角色作者注释', exact: true }),
    ).not.toBeChecked()
    await expect(dialog.getByRole('spinbutton')).toHaveCount(0)
    await content.fill('角色专属 {{char}}\n保留换行与宏')
    await dialog.getByText('启用当前角色作者注释', { exact: true }).click()
    const position = dialog.getByRole('combobox', { name: '角色注释组合方式', exact: true })
    await position.focus()
    await position.press('ArrowDown')
    await page.getByRole('option', { name: '放在聊天注释之后', exact: true }).click()
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog.getByRole('status')).toContainText('作者注释已保存')
    expect(control.characterNote().draft).toEqual({
      content: '角色专属 {{char}}\n保留换行与宏',
      enabled: true,
      position: 2,
    })
    expect(control.defaults().version).toBe(0)
    expect(control.rows.size).toBe(0)
    await page.screenshot({
      path: testInfo.outputPath('character-author-notes-' + width + '.png'),
      fullPage: true,
    })
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    await page.reload()
    await page.getByRole('button', { name: '作者注释', exact: true }).click()
    await dialog.getByText('当前角色', { exact: true }).click()
    await expect(content).toHaveValue('角色专属 {{char}}\n保留换行与宏')
    await expect(
      dialog.getByRole('checkbox', { name: '启用当前角色作者注释', exact: true }),
    ).toBeChecked()
    await dialog.getByText('启用当前角色作者注释', { exact: true }).click()
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog.getByRole('status')).toContainText('作者注释已保存')
    expect(control.characterNote().draft).toEqual({
      content: '角色专属 {{char}}\n保留换行与宏',
      enabled: false,
      position: 2,
    })
    expect(control.characterState.writes).toBe(2)
  })

for (const changed of ['note', 'character'])
  test(`character author note ${changed} conflict retains draft until confirmed reload`, async ({
    page,
  }) => {
    const control = await characterAuthorNoteFixture(page)
    const dialog = await openCharacterAuthorNote(page)
    const content = dialog.getByLabel('作者注释正文', { exact: true })
    await content.fill('冲突时保留的角色私有草稿')
    if (changed === 'character') control.characterState.characterVersion++
    else control.characterNote().version++
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog.getByText(/草稿已保留，请核对后重新加载/)).toBeVisible()
    await expect(content).toHaveValue('冲突时保留的角色私有草稿')
    await dialog.getByRole('button', { name: '暂时关闭并保留草稿' }).click()
    await page.getByRole('button', { name: '作者注释', exact: true }).click()
    await expect(content).toHaveValue('冲突时保留的角色私有草稿')
    await dialog.getByRole('button', { name: '放弃修改并重新加载', exact: true }).click()
    await page.getByRole('button', { name: '保留草稿', exact: true }).click()
    await expect(content).toHaveValue('冲突时保留的角色私有草稿')
    await dialog.getByRole('button', { name: '放弃修改并重新加载', exact: true }).click()
    await page.getByRole('button', { name: '放弃并重新加载', exact: true }).click()
    await expect(content).toHaveValue('')
    await content.fill('读取双版本后的角色草稿')
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog.getByRole('status')).toContainText('作者注释已保存')
    expect(control.characterNote().draft.content).toBe('读取双版本后的角色草稿')
    expect(control.characterState.writes).toBe(2)
  })

for (const denied of [403, 404])
  test(`character author note ${denied} clears private draft and closes its dialog`, async ({
    page,
  }) => {
    const control = await characterAuthorNoteFixture(page)
    const dialog = await openCharacterAuthorNote(page)
    await dialog.getByLabel('作者注释正文', { exact: true }).fill('不得残留的角色注释私有正文')
    control.characterState.denied = denied
    await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
    await expect(dialog).toHaveCount(0)
    expect(await page.locator('body').textContent()).not.toContain('不得残留的角色注释私有正文')
    expect(control.characterState.writes).toBe(0)
    if (denied === 403) {
      await expect(page.getByText('当前账号没有酒馆使用权限', { exact: true })).toBeVisible()
      await expect(page.getByRole('button', { name: '作者注释', exact: true })).toHaveCount(0)
    } else {
      control.characterState.denied = 0
      await page.getByRole('button', { name: '作者注释', exact: true }).click()
      await dialog.getByText('当前角色', { exact: true }).click()
      await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('')
    }
  })

test('character author note budget rejection keeps draft and recovers after capacity is freed', async ({
  page,
}) => {
  const control = await characterAuthorNoteFixture(page)
  const dialog = await openCharacterAuthorNote(page)
  await dialog.getByLabel('作者注释正文', { exact: true }).fill('预算恢复后原草稿')
  control.characterState.budget = true
  await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
  await expect(
    dialog.getByText('角色注释预算已满，请清空不再使用的角色注释后重试。', { exact: true }),
  ).toBeVisible()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('预算恢复后原草稿')
  expect(control.characterNote().version).toBe(0)
  control.characterState.budget = false
  await dialog.getByRole('button', { name: '保存作者注释', exact: true }).click()
  await expect(dialog.getByRole('status')).toContainText('作者注释已保存')
  expect(control.characterNote().draft.content).toBe('预算恢复后原草稿')
})

test('character and default author note drafts remain separate and chat navigation clears both', async ({
  page,
}) => {
  const control = await characterAuthorNoteFixture(page)
  const dialog = await openCharacterAuthorNote(page)
  await dialog.getByLabel('作者注释正文', { exact: true }).fill('独立角色草稿')
  await dialog.getByText('新聊天默认值', { exact: true }).click()
  await dialog.getByLabel('作者注释正文', { exact: true }).fill('独立新聊天默认草稿')
  await dialog.getByText('当前角色', { exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('独立角色草稿')
  await dialog.getByText('新聊天默认值', { exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('独立新聊天默认草稿')
  await dialog.getByRole('button', { name: '暂时关闭并保留草稿' }).click()
  await page.getByLabel('新聊天标题', { exact: true }).fill('作用域清理')
  await page.getByRole('button', { name: '新建聊天', exact: true }).click()
  await page.getByRole('button', { name: '作者注释', exact: true }).click()
  await dialog.getByText('当前角色', { exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('')
  await dialog.getByText('新聊天默认值', { exact: true }).click()
  await expect(dialog.getByLabel('作者注释正文', { exact: true })).toHaveValue('')
  expect(control.characterState.writes).toBe(0)
})
