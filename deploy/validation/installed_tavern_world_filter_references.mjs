import assert from 'node:assert/strict'

// Isolated installed QA only; requests use the signed-in browser's same-origin BFF session.
export async function readInstalledWorldFilterReferences({ page, read, kind, ids, withCsrf = true }) {
  assert.ok(['tag', 'character'].includes(kind))
  const csrf = await read(page, '/api/v1/auth/csrf')
  assert.equal(csrf.status, 200)
  return page.evaluate(async ({ kind, ids, withCsrf, csrf }) => {
    const headers = { 'Content-Type': 'application/json', Accept: 'application/json' }
    if (withCsrf) headers[csrf.headerName] = csrf.token
    const response = await fetch('/api/v1/tavern/worldbooks/' + kind + '-references/resolve', {
      method: 'POST', credentials: 'same-origin', headers, body: JSON.stringify(ids), redirect: 'manual',
    })
    return { status: response.status, data: response.ok ? await response.json() : null,
      cacheControl: response.headers.get('Cache-Control') ?? '' }
  }, { kind, ids, withCsrf, csrf: csrf.data })
}

export async function verifyInstalledWorldFilterReferences({ page, read, proof }) {
  const tags = await readInstalledWorldFilterReferences({ page, read, kind: 'tag', ids: [...proof.oldTagIds, proof.recreatedTagId] })
  assert.equal(tags.status, 200); assert.match(tags.cacheControl, /no-store/)
  assert.deepEqual(tags.data.filter(item => !item.active).map(item => item.id).sort(), [...proof.oldTagIds].sort())
  assert.ok(tags.data.filter(item => !item.active).every(item => item.name === null))
  assert.deepEqual(tags.data.filter(item => item.active).map(item => item.id), [proof.recreatedTagId])
  const roles = await readInstalledWorldFilterReferences({ page, read, kind: 'character', ids: [proof.characterId, proof.otherCharacterId] })
  assert.equal(roles.status, 200); assert.match(roles.cacheControl, /no-store/)
  assert.equal(roles.data.length, 2); assert.ok(roles.data.every(item => item.available && item.name))
  for (const [kind, ids] of [['tag', [proof.recreatedTagId]], ['character', [proof.characterId]]]) {
    const rejected = await readInstalledWorldFilterReferences({ page, read, kind, ids, withCsrf: false })
    // Exact ASP.NET antiforgery contract, independently asserted against real native Kestrel.
    // Do not conflate it with the 403 produced by Origin or current resource authorization.
    assert.equal(rejected.status, 400)
    assert.equal(rejected.data, null)
  }
  return { referenceReadsNoStore: true, missingCsrfRejected: true, missingCsrfStatus: 400 }
}
