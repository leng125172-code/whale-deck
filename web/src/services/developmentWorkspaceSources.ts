import { apiRequest, apiUrl } from './apiClient'
import {
  isSourceFormat,
  sameSourceArchive,
  sourceArchiveLimit,
  sourceChunkBytes,
  SourceInputError,
  type SourceArchive,
} from './workspaceSourcePayload'

const hex = /^[a-f0-9]{64}$/
const uuid = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/
const repositoryId = /^[a-z0-9]+(?:-[a-z0-9]+)*$/
const objectId = /^(?:[a-f0-9]{40}|[a-f0-9]{64})$/
const terminal = ['Published', 'Canceled', 'Failed']
export const sourceStates = {
  Uploading: '等待上传',
  Acquiring: '正在获取 Git 源码',
  Ready: '等待暂存',
  Staged: '待确认发布',
  Publishing: '正在发布',
  Canceling: '正在清理',
  Published: '已发布',
  Canceled: '已取消',
  Failed: '导入失败',
} as const

export interface SourcePlan {
  planSha256: string
  contentSha256: string
  fileCount: number
  totalBytes: number
  update?: SourceUpdatePlan
}

export interface SourceDiffNode {
  kind: 'File' | 'Directory'
  sizeBytes: number | null
  executable: boolean | null
}

export interface SourceDiffPage {
  offset: number
  nextOffset: number | null
  visibleEntries: number
  redactedEntries: number
  entries: {
    path: string
    change: 'added' | 'removed' | 'changed'
    before: SourceDiffNode | null
    after: SourceDiffNode | null
  }[]
}

export interface SourceTextDiff {
  path: string
  status: 'text' | 'binary' | 'protected' | 'tooLarge' | 'nonFile'
  patch: string | null
}

export interface SourceMergePreview {
  keepLocal: string[]
  contentSha256: string
  mergeSha256: string
  fileCount: number
  entryCount: number
  retainedEntries: number
  totalBytes: number
}

interface SourceUpdatePlan {
  previousContentSha256: string
  workContentSha256: string
  dirty: boolean
  addedEntries: number
  removedEntries: number
  changedEntries: number
}

export type SourceConflictResolution = 'clean-only' | 'retain-and-replace' | 'selective-merge'

export interface SourceImport {
  workspaceId: string
  importId: string
  state: keyof typeof sourceStates
  archive: SourceArchive
  receivedBytes: number
  plan: SourcePlan | null
  code: string | null
  expiresAtUtc: string
  finishedAtUtc?: string
  git?: GitSource
  previousImportId?: string
  conflictResolution?: SourceConflictResolution
  mergeSha256?: string
}

export interface GitSourceInput {
  repositoryId: string
  ref: string
  previousImportId?: string
}

interface GitSource extends Omit<GitSourceInput, 'previousImportId'> {
  snapshot: {
    resolvedObject: string
    commit: string
    archive: SourceArchive
    fileCount: number
    totalBytes: number
  } | null
}

export interface SourceHistory {
  items: SourceImport[]
  nextBefore: string | null
}

function validRepository(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    value.length <= 48 &&
    value.trim() === value &&
    repositoryId.test(value)
  )
}

function isObjectId(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    (value.length === 40 || value.length === 64) &&
    objectId.test(value) &&
    /[1-9a-f]/.test(value)
  )
}

export function validGitRef(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    value.length <= 255 &&
    value.trim() === value &&
    (value === 'HEAD' || isObjectId(value) || /^refs\/[A-Za-z0-9_./-]+$/.test(value))
  )
}

export function sameSourceOrigin(previous: SourceImport, next: SourceImport) {
  if (previous.previousImportId !== next.previousImportId) return false
  if (!previous.git || !next.git)
    return !previous.git && !next.git && sameSourceArchive(previous.archive, next.archive)
  if (previous.git.repositoryId !== next.git.repositoryId || previous.git.ref !== next.git.ref)
    return false
  const pinned = previous.git.snapshot
  const candidate = next.git.snapshot
  return (
    !pinned ||
    (!!candidate &&
      sameSourceArchive(previous.archive, next.archive) &&
      pinned.resolvedObject === candidate.resolvedObject &&
      pinned.commit === candidate.commit &&
      pinned.fileCount === candidate.fileCount &&
      pinned.totalBytes === candidate.totalBytes)
  )
}

export function sameSourcePlan(left: SourcePlan | null, right: SourcePlan | null) {
  return (
    left === right ||
    (!!left &&
      !!right &&
      left.planSha256 === right.planSha256 &&
      left.contentSha256 === right.contentSha256 &&
      left.fileCount === right.fileCount &&
      left.totalBytes === right.totalBytes &&
      sameUpdatePlan(left.update, right.update))
  )
}

function sameUpdatePlan(left?: SourceUpdatePlan, right?: SourceUpdatePlan) {
  return (
    left === right ||
    (!!left &&
      !!right &&
      left.previousContentSha256 === right.previousContentSha256 &&
      left.workContentSha256 === right.workContentSha256 &&
      left.dirty === right.dirty &&
      left.addedEntries === right.addedEntries &&
      left.removedEntries === right.removedEntries &&
      left.changedEntries === right.changedEntries)
  )
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function isInt(value: unknown, min: number, max: number): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= min && value <= max
}

function isDigest(value: unknown): value is string {
  return typeof value === 'string' && value.length === 64 && hex.test(value)
}

function validUpdatePlan(value: unknown) {
  return (
    isRecord(value) &&
    isDigest(value.previousContentSha256) &&
    isDigest(value.workContentSha256) &&
    typeof value.dirty === 'boolean' &&
    isInt(value.addedEntries, 0, 9999) &&
    isInt(value.removedEntries, 0, 9999) &&
    isInt(value.changedEntries, 0, 9999)
  )
}

function malformed(): never {
  throw new SourceInputError('导入回执未通过核验。请刷新服务器状态。')
}

function validGitSource(git: unknown, archive: SourceArchive, state: string) {
  if (git === undefined) return state !== 'Acquiring' && archive.archiveBytes > 0
  if (
    !isRecord(git) ||
    !validRepository(git.repositoryId) ||
    !validGitRef(git.ref) ||
    state === 'Uploading' ||
    archive.format !== 'tar'
  )
    return false
  if (git.snapshot === null)
    return (
      ['Acquiring', 'Canceled', 'Failed'].includes(state) &&
      archive.archiveBytes === 0 &&
      archive.archiveSha256 === ''
    )
  const snapshot = git.snapshot
  return (
    isRecord(snapshot) &&
    isObjectId(snapshot.resolvedObject) &&
    isObjectId(snapshot.commit) &&
    snapshot.resolvedObject.length === snapshot.commit.length &&
    (!isObjectId(git.ref) || git.ref === snapshot.resolvedObject) &&
    isRecord(snapshot.archive) &&
    snapshot.archive.format === archive.format &&
    snapshot.archive.archiveBytes === archive.archiveBytes &&
    snapshot.archive.archiveSha256 === archive.archiveSha256 &&
    archive.archiveBytes > 0 &&
    isInt(snapshot.fileCount, 1, 9999) &&
    isInt(snapshot.totalBytes, 0, archive.archiveBytes)
  )
}

function sourceReceipt(value: unknown, workspaceId: string, importId?: string): SourceImport {
  if (
    !isRecord(value) ||
    value.workspaceId !== workspaceId ||
    typeof value.importId !== 'string' ||
    !uuid.test(value.importId) ||
    (importId !== undefined && importId !== value.importId) ||
    typeof value.state !== 'string' ||
    !Object.prototype.hasOwnProperty.call(sourceStates, value.state) ||
    !isRecord(value.archive) ||
    !isSourceFormat(value.archive.format) ||
    !isInt(value.archive.archiveBytes, 0, sourceArchiveLimit) ||
    (value.archive.archiveBytes === 0
      ? value.archive.archiveSha256 !== ''
      : !isDigest(value.archive.archiveSha256)) ||
    !isInt(value.receivedBytes, 0, value.archive.archiveBytes) ||
    typeof value.expiresAtUtc !== 'string' ||
    !Number.isFinite(Date.parse(value.expiresAtUtc)) ||
    (value.code !== null &&
      (typeof value.code !== 'string' || !/^WORKSPACE_SOURCE_[A-Za-z_]{1,45}$/.test(value.code)))
  )
    return malformed()

  const archiveBytes = value.archive.archiveBytes
  const updating = value.previousImportId !== undefined
  const choice = value.conflictResolution
  if (
    !validGitSource(value.git, value.archive as unknown as SourceArchive, value.state) ||
    (updating &&
      (!value.git ||
        typeof value.previousImportId !== 'string' ||
        !uuid.test(value.previousImportId) ||
        value.previousImportId === '00000000-0000-0000-0000-000000000000' ||
        value.previousImportId === value.importId)) ||
    (choice !== undefined &&
      (!updating ||
        !['Publishing', 'Published', 'Canceling', 'Canceled', 'Failed'].includes(value.state) ||
        (choice !== 'clean-only' &&
          choice !== 'retain-and-replace' &&
          choice !== 'selective-merge'))) ||
    (choice === 'selective-merge'
      ? !isDigest(value.mergeSha256)
      : value.mergeSha256 !== undefined) ||
    (updating && ['Publishing', 'Published'].includes(value.state) && choice === undefined) ||
    (value.finishedAtUtc !== undefined &&
      (!terminal.includes(value.state) ||
        typeof value.finishedAtUtc !== 'string' ||
        !Number.isFinite(Date.parse(value.finishedAtUtc))))
  )
    return malformed()
  if (
    (value.receivedBytes !== archiveBytes && value.receivedBytes % sourceChunkBytes !== 0) ||
    (value.state === 'Uploading' && value.receivedBytes === archiveBytes) ||
    (['Ready', 'Staged', 'Publishing', 'Published'].includes(value.state) &&
      value.receivedBytes !== archiveBytes)
  )
    return malformed()

  if (value.plan === null) {
    if (choice !== undefined || ['Staged', 'Publishing', 'Published'].includes(value.state))
      return malformed()
  } else if (
    !isRecord(value.plan) ||
    ['Uploading', 'Acquiring', 'Ready'].includes(value.state) ||
    !isDigest(value.plan.planSha256) ||
    !isDigest(value.plan.contentSha256) ||
    !isInt(value.plan.fileCount, 1, 9999) ||
    !isInt(value.plan.totalBytes, 0, Math.min(1024 * sourceChunkBytes, 256 * archiveBytes)) ||
    (updating ? !validUpdatePlan(value.plan.update) : value.plan.update !== undefined) ||
    (choice === 'clean-only' && isRecord(value.plan.update) && value.plan.update.dirty)
  )
    return malformed()

  return value as unknown as SourceImport
}

const scope = (id: string) => `development/workspaces/${encodeURIComponent(id)}/source-imports`
const target = (id: string, importId: string) => `${scope(id)}/${encodeURIComponent(importId)}`

export function previousSourceDownloadUrl(item: SourceImport | null) {
  if (
    item?.state === 'Published' &&
    item.previousImportId &&
    item.plan?.update &&
    item.conflictResolution
  )
    return apiUrl(target(item.workspaceId, item.importId) + '/previous')
}

const request = async (
  id: string,
  importId: string,
  init: RequestInit,
  suffix = '',
): Promise<SourceImport> =>
  sourceReceipt(await apiRequest<unknown>(target(id, importId) + suffix, init), id, importId)

function validDiffNode(node: unknown) {
  return (
    node === null ||
    (isRecord(node) &&
      (node.kind === 'Directory'
        ? node.sizeBytes === null && node.executable === null
        : node.kind === 'File' &&
          isInt(node.sizeBytes, 0, 1024 ** 3) &&
          typeof node.executable === 'boolean'))
  )
}

function validDiffEntry(entry: unknown) {
  if (
    !isRecord(entry) ||
    typeof entry.path !== 'string' ||
    !entry.path ||
    entry.path.length > 4096 ||
    /[\\:\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(entry.path) ||
    entry.path.split('/').some((part) => !part || part === '.' || part === '..') ||
    !validDiffNode(entry.before) ||
    !validDiffNode(entry.after)
  )
    return false
  switch (entry.change) {
    case 'added':
      return entry.before === null && entry.after !== null
    case 'removed':
      return entry.before !== null && entry.after === null
    case 'changed':
      return entry.before !== null && entry.after !== null
    default:
      return false
  }
}

export const workspaceSources = {
  async mergePreview(
    item: SourceImport,
    keepLocal: string[],
    signal: AbortSignal,
  ): Promise<SourceMergePreview> {
    if (item.state !== 'Staged' || !item.previousImportId || !item.plan?.update) return malformed()
    const result = await apiRequest<unknown>(
      target(item.workspaceId, item.importId) + '/merge-preview',
      {
        method: 'POST',
        body: JSON.stringify({ planSha256: item.plan.planSha256, keepLocal }),
        signal,
      },
    )
    if (
      !isRecord(result) ||
      result.workspaceId !== item.workspaceId ||
      result.importId !== item.importId ||
      result.previousImportId !== item.previousImportId ||
      result.planSha256 !== item.plan.planSha256 ||
      result.workContentSha256 !== item.plan.update.workContentSha256 ||
      result.candidateContentSha256 !== item.plan.contentSha256 ||
      !isDigest(result.contentSha256) ||
      !isDigest(result.mergeSha256) ||
      !Array.isArray(result.keepLocal) ||
      result.keepLocal.length !== keepLocal.length ||
      new Set(result.keepLocal).size !== keepLocal.length ||
      !result.keepLocal.every((path) => keepLocal.includes(path)) ||
      !isInt(result.entryCount, 1, 9999) ||
      !isInt(result.fileCount, 1, result.entryCount) ||
      !isInt(result.retainedEntries, keepLocal.length, 19999) ||
      !isInt(result.totalBytes, 0, 1024 ** 3)
    )
      return malformed()
    return result as unknown as SourceMergePreview
  },

  async textDiff(item: SourceImport, path: string, signal: AbortSignal): Promise<SourceTextDiff> {
    if (item.state !== 'Staged' || !item.previousImportId || !item.plan?.update) return malformed()
    const result = await apiRequest<unknown>(
      target(item.workspaceId, item.importId) + '/diff/text',
      {
        method: 'POST',
        body: JSON.stringify({ planSha256: item.plan.planSha256, path }),
        signal,
      },
    )
    if (
      !isRecord(result) ||
      result.workspaceId !== item.workspaceId ||
      result.importId !== item.importId ||
      result.previousImportId !== item.previousImportId ||
      result.planSha256 !== item.plan.planSha256 ||
      result.path !== path
    )
      return malformed()
    if (result.status === 'text') {
      if (
        typeof result.patch !== 'string' ||
        new TextEncoder().encode(result.patch).length > 48 * 1024 ||
        (result.patch !== '' &&
          (!result.patch.startsWith('--- current\n+++ candidate\n@@ ') ||
            !result.patch.endsWith('\n') ||
            /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(result.patch.replace(/\r?\n|\t/g, ''))))
      )
        return malformed()
    } else if (
      result.patch !== null ||
      typeof result.status !== 'string' ||
      !['binary', 'protected', 'tooLarge', 'nonFile'].includes(result.status)
    )
      return malformed()
    return result as unknown as SourceTextDiff
  },
  async diff(item: SourceImport, offset: number, signal: AbortSignal): Promise<SourceDiffPage> {
    const update = item.plan?.update
    if (item.state !== 'Staged' || !item.previousImportId || !item.plan || !update)
      return malformed()
    const query = new URLSearchParams({ planSha256: item.plan.planSha256, offset: String(offset) })
    const result = await apiRequest<unknown>(
      target(item.workspaceId, item.importId) + '/diff?' + query,
      { signal },
    )
    if (
      !isRecord(result) ||
      result.workspaceId !== item.workspaceId ||
      result.importId !== item.importId ||
      result.previousImportId !== item.previousImportId ||
      result.planSha256 !== item.plan.planSha256 ||
      result.offset !== offset ||
      !isInt(result.visibleEntries, offset, 19999) ||
      !isInt(result.redactedEntries, 0, 19999) ||
      result.visibleEntries + result.redactedEntries !==
        update.addedEntries + update.removedEntries + update.changedEntries ||
      !Array.isArray(result.entries) ||
      result.entries.length > 50 ||
      !result.entries.every(validDiffEntry) ||
      new Set(result.entries.map((entry) => entry.path)).size !== result.entries.length
    )
      return malformed()
    const end = offset + result.entries.length
    if (
      end > result.visibleEntries ||
      (end < result.visibleEntries
        ? end === offset || result.nextOffset !== end
        : result.nextOffset !== null)
    )
      return malformed()
    return result as unknown as SourceDiffPage
  },
  async current(id: string, signal: AbortSignal): Promise<SourceImport | null> {
    const result = await apiRequest<unknown>(scope(id), { signal })
    return result === undefined ? null : sourceReceipt(result, id)
  },
  async published(id: string, signal: AbortSignal): Promise<SourceImport | null> {
    const result = await apiRequest<unknown>(scope(id) + '/published', { signal })
    if (result === undefined) return null
    const item = sourceReceipt(result, id)
    return item.state === 'Published' ? item : malformed()
  },
  async gitRepositories(id: string, signal: AbortSignal): Promise<string[]> {
    const result = await apiRequest<unknown>(scope(id) + '/git-repositories', { signal })
    if (!Array.isArray(result) || result.length > 128 || !result.every(validRepository))
      return malformed()
    if (new Set(result).size !== result.length) return malformed()
    return result
  },
  async history(id: string, before: string | null, signal: AbortSignal): Promise<SourceHistory> {
    const query = new URLSearchParams({ take: '10' })
    if (before) query.set('before', before)
    const result = await apiRequest<unknown>(scope(id) + '/history?' + query, { signal })
    if (!isRecord(result) || !Array.isArray(result.items) || result.items.length > 10)
      return malformed()
    const items = result.items.map((item: unknown) => sourceReceipt(item, id))
    if (
      items.some(
        (item) => !terminal.includes(item.state) || !item.finishedAtUtc || item.importId === before,
      ) ||
      new Set(items.map((item) => item.importId)).size !== items.length ||
      (result.nextBefore !== null &&
        (items.length !== 10 || result.nextBefore !== items[items.length - 1]?.importId))
    )
      return malformed()
    return { items, nextBefore: result.nextBefore as string | null }
  },
  async beginGit(id: string, importId: string, git: GitSourceInput, signal: AbortSignal) {
    const result = await request(
      id,
      importId,
      { method: 'PUT', body: JSON.stringify(git), signal },
      '/git',
    )
    if (
      result.git?.repositoryId !== git.repositoryId ||
      result.git.ref !== git.ref ||
      result.previousImportId !== git.previousImportId
    )
      return malformed()
    return result
  },
  async begin(id: string, importId: string, archive: SourceArchive, signal: AbortSignal) {
    const result = await request(id, importId, {
      method: 'PUT',
      body: JSON.stringify(archive),
      signal,
    })
    if (result.git || !sameSourceArchive(archive, result.archive)) return malformed()
    return result
  },
  async chunk(id: string, current: SourceImport, body: Blob, signal: AbortSignal) {
    const offset = current.receivedBytes
    const result = await request(
      id,
      current.importId,
      { method: 'PUT', body, signal, headers: { 'Content-Type': 'application/octet-stream' } },
      `/chunks/${offset}`,
    )
    if (
      current.git ||
      result.git ||
      !sameSourceArchive(current.archive, result.archive) ||
      !['Uploading', 'Ready'].includes(result.state) ||
      result.receivedBytes < offset + body.size
    )
      return malformed()
    return result
  },
  async publish(
    id: string,
    current: SourceImport,
    planSha256: string,
    signal: AbortSignal,
    conflictResolution?: SourceConflictResolution,
    merge?: Pick<SourceMergePreview, 'mergeSha256' | 'keepLocal'>,
  ) {
    if (conflictResolution === 'selective-merge' ? !merge : merge !== undefined) return malformed()
    const result = await request(
      id,
      current.importId,
      {
        method: 'POST',
        body: JSON.stringify(merge ? { planSha256, ...merge } : { planSha256, conflictResolution }),
        signal,
      },
      merge ? '/publish-merge' : '/publish',
    )
    if (
      !sameSourceOrigin(current, result) ||
      result.plan?.planSha256 !== planSha256 ||
      result.conflictResolution !== conflictResolution ||
      result.mergeSha256 !== merge?.mergeSha256 ||
      !sameSourcePlan(current.plan, result.plan) ||
      !['Publishing', 'Published'].includes(result.state)
    )
      return malformed()
    return result
  },
  async cancel(id: string, current: SourceImport, signal: AbortSignal) {
    const result = await request(id, current.importId, { method: 'POST', signal }, '/cancel')
    if (
      !sameSourceOrigin(current, result) ||
      (current.plan && !sameSourcePlan(current.plan, result.plan)) ||
      !['Canceling', 'Canceled', 'Failed'].includes(result.state)
    )
      return malformed()
    return result
  },
}
