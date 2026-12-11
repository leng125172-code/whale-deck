import { expect, it } from 'vitest'
import { instructFlags, instructTextFields, readTemplateFile } from '@/services/tavernTemplates'

function fixture() {
  return {
    format: 'whaledeck.templates.v1',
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
        ...Object.fromEntries(instructTextFields.map(([key]) => [key, ''])),
        ...Object.fromEntries(instructFlags.map(([key]) => [key, true])),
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
  }
}
it('imports complete template drafts without changing multiline fields or stable preset references', () => {
  const input = fixture()
  input.draft.context.storyString = '私有\n{{#if description}}{{description}}{{/if}}'
  expect(readTemplateFile(JSON.stringify(input))).toEqual(input.draft)
})
it('rejects unrelated files and structurally incomplete or incorrectly typed presets before replacing the draft', () => {
  expect(() => readTemplateFile('{}')).toThrow('TEMPLATE_FILE_INVALID')
  const input = fixture()
  expect(() => readTemplateFile(JSON.stringify({ ...input, format: 'other' }))).toThrow(
    'TEMPLATE_FILE_INVALID',
  )
  expect(() =>
    readTemplateFile(JSON.stringify({ ...input, draft: { ...input.draft, instruct: {} } })),
  ).toThrow('TEMPLATE_FILE_INVALID')
  expect(() =>
    readTemplateFile(
      JSON.stringify({
        ...input,
        draft: { ...input.draft, contextPresets: [{ id: 'id', name: 'bad', definition: {} }] },
      }),
    ),
  ).toThrow('TEMPLATE_FILE_INVALID')
  expect(readTemplateFile(JSON.stringify(input))).toEqual(input.draft)
})

it('upgrades older draft files to empty disabled Text system prompts without changing Chat prompts', () => {
  const input = fixture()
  const {
    systemPrompt,
    systemPromptEnabled,
    systemPromptPresets,
    systemPromptPresetId,
    ...legacy
  } = input.draft
  expect(readTemplateFile(JSON.stringify({ ...input, draft: legacy }))).toEqual(input.draft)
  expect(systemPrompt).toEqual({ content: '', postHistory: '' })
  expect(systemPromptEnabled).toBe(false)
  expect(systemPromptPresets).toEqual([])
  expect(systemPromptPresetId).toBeNull()
})
it('preserves system-prompt metadata and rejects malformed Text settings before replacing a draft', () => {
  const input = fixture()
  input.draft.systemPrompt.content = 'Text\n{{original}}'
  expect(readTemplateFile(JSON.stringify(input)).systemPrompt.content).toBe('Text\n{{original}}')
  for (const systemPrompt of [null, {}, { content: true, postHistory: '' }])
    expect(() =>
      readTemplateFile(JSON.stringify({ ...input, draft: { ...input.draft, systemPrompt } })),
    ).toThrow('TEMPLATE_FILE_INVALID')
})
