import { assertPackingIntent, type TreePackingIntent } from './fileTreePackings'
import { readRoutingCopy, routingCopyLimit, serializeRoutingCopy } from './websiteRoutingCopy'
import type { WebsiteDraft } from './websites'

const format = 'whaledeck.static-migration.v1'
const root = 'whaledeck.files.sites'
const storageKey = 'whaledeck-site-archive-bindings-v1'
export interface WebsiteArchive {
  bytes: number
  sha256: string
  draftVersion: number
}
function requireMatch(value: unknown): asserts value {
  if (!value) throw new Error('INVALID_WEBSITE_MIGRATION')
}
function archiveFields(value: WebsiteArchive) {
  requireMatch(value && typeof value.sha256 === 'string' && /^[A-F0-9]{64}$/.test(value.sha256))
  requireMatch(
    Number.isSafeInteger(value.bytes) && value.bytes > 0 && value.bytes <= 17 * 1024 ** 3,
  )
  requireMatch(Number.isSafeInteger(value.draftVersion) && value.draftVersion > 0)
  return { bytes: value.bytes, sha256: value.sha256, draftVersion: value.draftVersion }
}
export function siteForPacking(path: string) {
  requireMatch(/^[a-f0-9]{32}\/public$/.test(path) && !path.startsWith('0'.repeat(32)))
  return path.slice(0, 32).replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5')
}
export function snapshotRouting(draft: WebsiteDraft, path: string) {
  requireMatch(draft.siteId === siteForPacking(path) && draft.contentRootId === root)
  requireMatch(Number.isSafeInteger(draft.version) && draft.version > 0)
  return { siteId: draft.siteId, version: draft.version, routing: serializeRoutingCopy(draft) }
}
export function migrationManifest(
  before: ReturnType<typeof snapshotRouting>,
  draft: WebsiteDraft,
  receipt: TreePackingIntent,
) {
  assertPackingIntent(receipt)
  const { source, target, format: compression } = receipt.command
  requireMatch(
    receipt.state === 'Succeeded' &&
      source.rootId === root &&
      target.rootId === root &&
      compression === 'tar.gz',
  )
  const folder = siteForPacking(source.path).replace(/-/g, '')
  const prefix = folder + '/website-' + folder + '-'
  requireMatch(
    target.path.startsWith(prefix) &&
      /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\.tar\.gz$/.test(
        target.path.slice(prefix.length),
      ),
  )
  const after = snapshotRouting(draft, source.path)
  requireMatch(
    before.siteId === after.siteId &&
      before.version === after.version &&
      before.routing === after.routing,
  )
  const archive = archiveFields({
    bytes: receipt.archiveBytes!,
    sha256: receipt.archiveSha256!,
    draftVersion: after.version,
  })
  const raw =
    JSON.stringify({ format, routing: readRoutingCopy(after.routing), archive }, null, 2) + '\n'
  requireMatch(new TextEncoder().encode(raw).length <= routingCopyLimit)
  return raw
}

export function readMigration(raw: string) {
  requireMatch(new TextEncoder().encode(raw).length <= routingCopyLimit)
  const data = JSON.parse(raw)
  if (data?.format !== format) return { routing: readRoutingCopy(raw), archive: null }
  const routing = readRoutingCopy(JSON.stringify(data.routing, null, 2))
  const archive = archiveFields(data.archive)
  requireMatch(JSON.stringify({ format, routing, archive }, null, 2) === raw.trim())
  return { routing, archive }
}

// A tab-local cross-check only. Authorization and the actual archive scan stay on the server.
function bindings(subject: string) {
  const raw = sessionStorage.getItem(storageKey)
  if (!raw) return {}
  const value = JSON.parse(raw)
  if (value.subject !== subject) return {}
  requireMatch(value.items && typeof value.items === 'object' && !Array.isArray(value.items))
  return value.items as Record<string, WebsiteArchive>
}
export function rememberArchive(subject: string, siteId: string, archive: WebsiteArchive) {
  const key = siteId.replace(/-/g, '')
  requireMatch(subject && siteForPacking(key + '/public') === siteId)
  const items = { ...bindings(subject), [key]: archiveFields(archive) }
  sessionStorage.setItem(storageKey, JSON.stringify({ subject, items }))
}
export function expectedSiteArchive(subject: string, path: string) {
  const key = siteForPacking(path).replace(/-/g, '')
  const value = bindings(subject)[key]
  return value === undefined ? null : archiveFields(value)
}
export function clearSiteArchives() {
  try {
    sessionStorage.removeItem(storageKey)
  } catch {
    /* Storage may be disabled. */
  }
}
