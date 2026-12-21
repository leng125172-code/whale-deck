import { test } from 'node:test'
import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { verifyMigrationFiles } from './installed_website_migration.mjs'

const hash = data => createHash('sha256').update(data).digest('hex').toUpperCase()
const body = Buffer.from('QA website contents')
const siteId = 'ab4e7159-4427-419f-b89d-4cbc48b393fc'
const operationId = 'b315acb3-aa33-4649-bc0a-be934bd57c34'

function fixture(change = '') {
  const bytes = execFileSync('python3', ['-IB', '-c', `
import io,sys,tarfile
data=sys.stdin.buffer.read()
change=sys.argv[1]
with tarfile.open(fileobj=sys.stdout.buffer,mode='w|gz') as out:
 root=tarfile.TarInfo('.')
 root.type=tarfile.DIRTYPE
 root.mode=0o755
 out.addfile(root)
 home=tarfile.TarInfo('index.html')
 home.mode=0o600 if change=='permissions' else 0o644
 home.size=len(data)
 out.addfile(home,io.BytesIO(data))
 if change=='extra':out.addfile(tarfile.TarInfo('private'))
`, change], { input: body, timeout: 10000 })
  const data = {
    format: 'whaledeck.static-migration.v1',
    routing: {
      format: 'whaledeck.static-routing.v1', displayName: '本机网站验证', hostnames: ['website-qa.test'],
      isDefault: false, allowHttp01: false, listeners: [{ address: '127.0.0.1', port: 19087, tls: false }],
      httpsRedirect: null, transferLimits: { maxConcurrentRequests: 8, downloadKiBPerSecond: 1024 },
    },
    archive: { bytes: bytes.length, sha256: hash(bytes), draftVersion: 1 },
  }
  const manifest = Buffer.from(JSON.stringify(data, null, 2) + '\n')
  const proof = { siteId, operationId, name: 'website-' + siteId.replaceAll('-', '') + '-' + operationId + '.tar.gz',
    manifestSha256: hash(manifest), archiveSha256: hash(bytes) }
  return { bytes, manifest, proof }
}
test('accept only matching QA source, routing, archive and actual homepage', () => {
  const { manifest, bytes, proof } = fixture()
  verifyMigrationFiles(manifest, bytes, proof, body)
  assert.throws(() => verifyMigrationFiles(manifest, bytes, { ...proof, siteId: operationId }, body))
  assert.throws(() => verifyMigrationFiles(manifest, bytes.subarray(1), proof, body))
  assert.throws(() => verifyMigrationFiles(manifest, bytes, proof, Buffer.from('wrong')))
  const altered = Buffer.from(manifest.toString().replace('website-qa.test', 'other.test'))
  assert.throws(() => verifyMigrationFiles(altered, bytes, { ...proof, manifestSha256: hash(altered) }, body))
})
for (const change of ['extra', 'permissions']) {
  test('reject ' + change + ' even if the supplied checksums match', () => {
    const { manifest, bytes, proof } = fixture(change)
    assert.throws(() => verifyMigrationFiles(manifest, bytes, proof, body))
  })
}
