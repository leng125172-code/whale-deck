import { expect, type Page } from '@playwright/test'
import type { TavernWorldBookBinding, WorldBookScope } from '../../src/services/tavernWorldBooks'

export async function bindingFixture(page: Page) {
  const books = [
    {
      id: 'b74da999-de88-45af-9f4f-419916f834a0',
      name: '潮汐资料',
      version: 1,
      entries: 1,
      updatedAtUtc: new Date().toISOString(),
    },
    {
      id: 'f3d98524-3467-45e6-85a9-e2affb197d1f',
      name: '灯塔资料',
      version: 1,
      entries: 2,
      updatedAtUtc: new Date().toISOString(),
    },
  ]
  const rows = new Map<string, TavernWorldBookBinding>()
  const writes: {
    scope: WorldBookScope
    targetId: string
    bookIds: string[]
    primaryBookId?: string | null
  }[] = []
  const reads: string[] = []
  await page.route('**/api/v1/tavern/worldbooks/bindings/**', async (route) => {
    const request = route.request(),
      path = new URL(request.url()).pathname.split('/'),
      scope = path.at(-2) as WorldBookScope,
      targetId = path.at(-1)!
    const key = scope + '/' + targetId
    const current = rows.get(key) ?? {
      scope,
      targetId,
      version: 0,
      targetVersion: scope === 'global' ? 0 : 7,
      bookIds: [],
      availableBooks: books,
    }
    if (request.method() === 'GET') {
      reads.push(key)
      return route.fulfill({ json: current })
    }
    const command = request.postDataJSON() as {
      expectedVersion: number
      targetVersion: number
      bookIds: string[]
      primaryBookId?: string | null
    }
    if (
      command.expectedVersion !== current.version ||
      command.targetVersion !== current.targetVersion
    )
      return route.fulfill({ status: 409, json: { code: 'TAVERN_WORLDBOOK_BINDING_CHANGED' } })
    const result = {
      ...current,
      version: current.version + 1,
      bookIds: command.bookIds,
      primaryBookId: command.primaryBookId,
    }
    rows.set(key, result)
    writes.push({
      scope,
      targetId,
      bookIds: [...command.bookIds],
      primaryBookId: command.primaryBookId,
    })
    return route.fulfill({ json: result })
  })
  return { books, rows, writes, reads }
}

export async function chooseBinding(page: Page, name: string) {
  const select = page
    .getByRole('dialog')
    .last()
    .getByRole('combobox', { name: '连接的世界书', exact: true })
  await select.focus()
  await select.press('ArrowDown')
  await page.getByRole('option', { name, exact: true }).click()
  await select.press('Escape')
}

export async function saveBinding(page: Page, title: string) {
  const dialog = page.getByRole('dialog', { name: title, exact: true })
  await dialog.getByRole('button', { name: '保存世界书绑定', exact: true }).click()
  await expect(dialog.getByText('世界书绑定已保存。', { exact: true })).toBeVisible()
}
