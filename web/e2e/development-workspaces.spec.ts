import { createHash } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { crc32 } from 'node:zlib'
import { expect, test, type Page } from '@playwright/test'
import { installTerminalFixture } from './fixtures/terminal.mjs'
import type { WorkspaceArchive } from '../src/services/workspaceArchives'
import type {
  WorkspacePipeline,
  WorkspacePipelineStep,
} from '../src/services/developmentWorkspaces'
import type { WorkspaceRetirement } from '../src/services/workspaceRetirements'

test.use({ baseURL: process.env.WHALEDECK_PRODUCTION_PREVIEW_URL || 'http://127.0.0.1:5174' })

const workspacePath = '/development/workspaces'
const api = '/api/v1' + workspacePath
const id = '784bbbe8-e60d-4f2a-a839-c64c9f474504'
const runId = 'c42e390c-8cdd-4371-8afe-b20994d209ef'
const pipelineId = 'e451448d-575a-4448-9d33-822416f2fdcc'
const archiveId = 'a44984f7-2960-458b-91a5-4bb96f553d77'
const retirementId = 'b44984f7-2960-458b-91a5-4bb96f553d77'
const failedRetirementTaskId = 'c44984f7-2960-458b-91a5-4bb96f553d77'
const recoveredRetirementTaskId = 'd44984f7-2960-458b-91a5-4bb96f553d77'
const digest = 'a'.repeat(64)
const planDigest = 'b'.repeat(64)
const markdown = '# 开发空间运行报告\n\n已取消\n'
const report = {
  workspaceId: id,
  runId,
  outcome: 'Canceled',
  exitCode: null,
  finalizedAtUtc: '2026-11-09T13:00:00Z',
  retainUntilUtc: '2026-11-23T13:00:00Z',
  source: { fingerprint: null, gitCommit: null },
  environment: { digest, version: 3, tools: [{ name: 'node', version: '22' }] },
  steps: [
    {
      stepId: runId,
      key: 'node-test',
      outcome: 'Canceled',
      exitCode: null,
      tests: [
        {
          artifactId: id,
          format: 'JUnit',
          integrity: 'Missing',
          collection: 'Unavailable',
          result: null,
        },
      ],
    },
  ],
}
const json = JSON.stringify(report)
const reportUrl = `${workspacePath}/${id}/reports/${runId}`

async function fixture(page: Page, developer = true, administrator = false) {
  await installTerminalFixture(page, { administrator })
  const state = {
    previewReady: false,
    previewOrigin: '',
    developer,
    reportAllowed: true,
    reportJson: json,
    badDigest: false,
    registered: false,
    templateVersion: '',
    withPostgres: false,
    refreshedTemplateVersion: '',
    registrationKeys: [] as string[],
    allocated: false,
    ideOrigin: null as string | null,
    ideAction: null as string | null,
    ideRuntime: false,
    pythonRuntime: false,
    queued: false,
    canceled: false,
    liveResourceRequests: 0,
    showLiveResources: false,
    activityStep: '' as '' | 'Dispatch' | 'ReportStored' | 'Retired',
    pipeline: null as WorkspacePipeline | null,
    pipelineKeys: [] as string[],
    pipelineRequests: [] as Array<{ steps: WorkspacePipelineStep[]; isolatedParallel?: boolean }>,
    losePipelineReply: false,
    loseQueueReply: true,
    queueKeys: [] as string[],
    allocationBody: null as unknown,
    lifecycleState: 'Active',
    lifecycleVersion: 1,
    lifecycleKeys: [] as string[],
    loseLifecycleReply: false,
    archive: null as WorkspaceArchive | null,
    retirement: null as WorkspaceRetirement | null,
    retirementKeys: [] as string[],
    retirementConfirmations: [] as unknown[],
    retirementRecoveryKeys: [] as string[],
    retirementRecoveryRequests: [] as unknown[],
    loseRetirementRecoveryReply: false,
    archiveKeys: [] as string[],
    archiveConfirmations: [] as string[],
    archiveReads: 0,
    archiveStatus: 200,
    loseArchiveReply: false,
    loseArchiveConfirmation: false,
    loseArchiveCancel: false,
    lifecycleAuthorization: false,
    lifecycleIdeDraining: false,
    lifecycleOperation: null as null | {
      operationId: string
      workspaceId: string
      action: string
      state: string
      phase: string
      code: string | null
      completedAtUtc: string | null
    },
  }
  const runtime = { key: 'node', version: '22', image: 'registry.example/node@sha256:' + digest }
  const dotnet = {
    key: 'dotnet',
    version: '10.0.402',
    image: 'registry.example/dotnet@sha256:' + digest,
  }
  const templateRuntimes = [dotnet, runtime]
  const testRuntime = () =>
    state.pythonRuntime
      ? { key: 'python', version: '3.13', image: 'registry.example/python@sha256:' + digest }
      : runtime
  const workspaceTask = () =>
    state.ideRuntime
      ? { runtime: 'code-server', task: 'ide' }
      : { runtime: testRuntime().key, task: 'test' }
  const budget = { cpuMillis: 500, memoryMiB: 512, diskMiB: 1024 }
  const postgres = { key: 'postgres', version: '18.6', image: 'postgres@sha256:' + planDigest }
  const workspace = () => ({
    id,
    slug: 'browser-space',
    ownerSubject: 'preview-user',
    storageRootId: 'qa-root',
    state: state.allocated ? 'StorageAllocated' : 'Registered',
    version: state.allocated ? 3 : 1,
    lifecycleState: state.lifecycleState,
    lifecycleVersion: state.lifecycleVersion,
    budget,
    environment: {
      version: state.withPostgres ? 2 : 1,
      ...(state.withPostgres && { services: [postgres] }),
      runtimes: state.ideRuntime
        ? [
            {
              key: 'code-server',
              version: '4.146.0',
              image: 'registry.example/code-server@sha256:' + digest,
            },
          ]
        : state.templateVersion
          ? templateRuntimes
          : [testRuntime()],
    },
    environmentSha256: digest,
    ...(state.templateVersion && {
      template: { key: 'dotnet-vue', manifestSha256: state.templateVersion },
    }),
  })
  const run = () => {
    const failed = state.activityStep === 'ReportStored' || state.activityStep === 'Retired'
    const completed = state.canceled || failed
    return {
      workspaceId: id,
      runId,
      ...workspaceTask(),
      state: state.canceled ? 'Canceled' : failed ? 'Failed' : 'Running',
      phase: state.canceled ? 'CanceledAtHost' : failed ? 'TaskFailed' : 'DispatchCommitted',
      createdAtUtc: '2026-11-09T12:58:00Z',
      completedAtUtc: completed ? report.finalizedAtUtc : null,
      cancellationRequested: state.canceled,
      errorCode: null,
      hostStatus: null,
      reportStatus: completed ? 'Available' : null,
      exitCode: failed ? 1 : null,
      ...(state.activityStep && {
        activity: {
          isSettled: state.activityStep === 'Retired',
          items: [
            'Queued',
            'DispatchCommitted',
            ...(failed ? ['TaskFailed', 'ReportStored'] : []),
            ...(state.activityStep === 'Retired' ? ['ReportArtifactRetired'] : []),
          ].map((kind, index) => ({
            sequence: index + 1,
            kind,
            occurredAtUtc: new Date(Date.UTC(2026, 10, 9, 12, 58 + index)).toISOString(),
          })),
        },
      }),
    }
  }
  await page.route(
    (url) => url.pathname === api || url.pathname.startsWith(api + '/'),
    async (route) => {
      const request = route.request()
      const suffix = new URL(request.url()).pathname.slice(api.length)
      const fulfill = (body: unknown, status = 200) => route.fulfill({ status, json: body })
      if (suffix.startsWith(`/${id}/runs/${runId}/report/`)) {
        if (!state.reportAllowed) return fulfill({ code: 'WORKSPACE_REPORT_READER_REQUIRED' }, 403)
        const isJson = suffix.endsWith('/json')
        const isBundle = suffix.endsWith('/diagnostics')
        const body = isBundle ? sampleZip(0x44) : isJson ? state.reportJson : markdown
        const hash = state.badDigest
          ? '0'.repeat(64)
          : createHash('sha256').update(body).digest('hex')
        return route.fulfill({
          body,
          contentType: isBundle ? 'application/zip' : isJson ? 'application/json' : 'text/markdown',
          headers: { 'X-Content-SHA256': hash },
        })
      }
      if (!state.developer) return fulfill({ code: 'WORKSPACE_CREATE_PERMISSION_REQUIRED' }, 403)
      if (request.method() === 'POST')
        expect(request.headers()['x-xsrf-token']).toBe('ui-fixture-only')
      if (suffix === '/catalog')
        return fulfill({
          runtimes: state.templateVersion ? templateRuntimes : [runtime],
          storageRootIds: ['qa-root'],
          capacity: budget,
          ...(state.templateVersion && {
            templates: [
              {
                key: 'dotnet-vue',
                manifestSha256: state.templateVersion,
                runtimes: templateRuntimes,
                ...(state.withPostgres && { services: [postgres] }),
                budget,
              },
            ],
          }),
        })
      if (suffix === '') {
        if (request.method() === 'GET')
          return fulfill({ items: state.registered ? [workspace()] : [], nextAfter: null })
        expect(request.headers()['idempotency-key']).toMatch(/^[0-9a-f-]{36}$/)
        state.registrationKeys.push(request.headers()['idempotency-key'])
        expect(request.postDataJSON()).toEqual({
          slug: 'browser-space',
          storageRootId: 'qa-root',
          runtimes: state.templateVersion ? ['dotnet', 'node'] : ['node'],
          budget,
          ...(state.templateVersion && {
            template: { key: 'dotnet-vue', manifestSha256: state.templateVersion },
          }),
        })
        if (state.refreshedTemplateVersion) {
          state.templateVersion = state.refreshedTemplateVersion
          state.refreshedTemplateVersion = ''
          return fulfill({ code: 'WORKSPACE_TEMPLATE_CHANGED' }, 409)
        }
        state.registered = true
        return fulfill({ workspace: workspace(), replayed: false }, 201)
      }
      if (suffix === `/${id}`)
        return route.fulfill({
          json: workspace(),
          headers: state.ideOrigin ? { 'X-Workspace-Ide-Origin': state.ideOrigin } : {},
        })
      if (suffix === `/${id}/ide/launch` && request.method() === 'POST')
        return fulfill({
          action: state.ideAction ?? state.ideOrigin + '/.well-known/whaledeck/workspace-session',
          handoff: 'fixture-opaque-ide-handoff',
          expiresAtUtc: new Date(Date.now() + 30_000).toISOString(),
        })
      if (suffix === `/${id}/previews` && request.method() === 'GET')
        return fulfill(
          state.previewOrigin
            ? [
                {
                  service: 'frontend',
                  origin: state.previewOrigin,
                  slot: 1,
                  ready: state.previewReady,
                },
              ]
            : [],
        )
      if (suffix === `/${id}/previews/frontend/launch` && request.method() === 'POST')
        return fulfill({
          action: state.previewOrigin + '/.well-known/whaledeck/workspace-session',
          handoff: 'fixture-opaque-preview-handoff',
          expiresAtUtc: new Date(Date.now() + 30_000).toISOString(),
        })
      if (suffix.startsWith(`/${id}/retirements`)) {
        if (request.method() === 'GET' && suffix.endsWith('/attempts'))
          return fulfill([
            {
              taskId: failedRetirementTaskId,
              attempt: 0,
              previousTaskId: null,
              status: 'Interrupted',
              proofSha256: digest,
            },
            ...(state.retirement?.executionAttempt
              ? [
                  {
                    taskId: recoveredRetirementTaskId,
                    attempt: 1,
                    previousTaskId: failedRetirementTaskId,
                    status: 'Running',
                    proofSha256: null,
                  },
                ]
              : []),
          ])
        if (request.method() === 'GET') return fulfill(state.retirement)
        if (suffix.endsWith('/recover') && state.retirement) {
          const key = request.headers()['idempotency-key'] ?? ''
          expect(key).toMatch(/^[a-f0-9-]{36}$/)
          expect(request.postDataJSON()).toEqual({
            previousTaskId: failedRetirementTaskId,
            planSha256: planDigest,
            continueDeletionAndReleaseBudget: true,
          })
          state.retirementRecoveryRequests.push(request.postDataJSON())
          if (!state.retirementRecoveryKeys.includes(key)) {
            state.retirementRecoveryKeys.push(key)
            Object.assign(state.retirement, {
              phase: 'Execute',
              attentionRequired: false,
              executionAttempt: 1,
              executeTaskId: recoveredRetirementTaskId,
            })
          }
          if (state.loseRetirementRecoveryReply) {
            state.loseRetirementRecoveryReply = false
            return route.abort('failed')
          }
          return fulfill(state.retirement, 202)
        }
        if (suffix === `/${id}/retirements`) {
          const key = request.headers()['idempotency-key'] ?? ''
          expect(key).toMatch(/^[a-f0-9-]{36}$/)
          expect(request.postDataJSON()).toEqual({
            archiveId,
            expectedEpoch: state.lifecycleVersion,
          })
          state.retirementKeys.push(key)
          state.retirement ??= retirementView(state.lifecycleVersion)
          state.lifecycleState = 'Retiring'
          return fulfill(state.retirement, 202)
        }
        if (suffix === `/${id}/retirements/${retirementId}/confirm` && state.retirement) {
          expect(request.postDataJSON()).toEqual({
            planSha256: planDigest,
            deleteSourceAndReleaseBudget: true,
          })
          state.retirementConfirmations.push(request.postDataJSON())
          state.retirement.phase = 'Execute'
          state.retirement.awaitingConfirmation = false
          return fulfill(state.retirement, 202)
        }
      }
      if (suffix.startsWith(`/${id}/archives`)) {
        if (request.method() === 'GET') {
          state.archiveReads++
          if (state.archiveStatus !== 200)
            return fulfill({ code: 'AUTH_FORBIDDEN' }, state.archiveStatus)
          return fulfill(state.archive)
        }
        if (suffix === `/${id}/archives`) {
          const key = request.headers()['idempotency-key'] ?? ''
          expect(key).toMatch(/^[a-f0-9-]{36}$/)
          expect(request.postDataJSON()).toEqual({ expectedEpoch: state.lifecycleVersion })
          if (!state.archiveKeys.includes(key)) {
            state.archiveKeys.push(key)
            state.archive = archiveView()
          }
          if (state.loseArchiveReply) {
            state.loseArchiveReply = false
            return route.abort('failed')
          }
          return fulfill(state.archive, 202)
        }
        if (suffix === `/${id}/archives/${archiveId}/confirm` && state.archive) {
          expect(request.postDataJSON()).toEqual({ planSha256: planDigest })
          if (!state.archiveConfirmations.includes(archiveId))
            state.archiveConfirmations.push(archiveId)
          state.archive.awaitingConfirmation = false
          state.archive.phase = 'Capture'
          if (state.loseArchiveConfirmation) {
            state.loseArchiveConfirmation = false
            return route.abort('failed')
          }
          return fulfill(state.archive, 202)
        }
        if (suffix === `/${id}/archives/${archiveId}/cancel` && state.archive) {
          state.archive.cancelRequested = true
          if (state.loseArchiveCancel) {
            state.loseArchiveCancel = false
            return route.abort('failed')
          }
          return fulfill(state.archive, 202)
        }
        if (suffix === `/${id}/archives/${archiveId}/authorize` && state.archive) {
          state.archive.authorizationRequired = false
          state.archive.code = null
          return fulfill(state.archive, 202)
        }
      }
      if (suffix === `/${id}/lifecycle/plan`) {
        const action = new URL(request.url()).searchParams.get('action')
        return fulfill({
          workspaceId: id,
          action,
          expectedVersion: state.lifecycleVersion,
          planSha256: planDigest,
          retainsData: true,
          reservesBudget: true,
          requiresIdle: true,
          ideRunId: action === 'stop' && state.lifecycleIdeDraining ? runId : undefined,
        })
      }
      if (suffix === `/${id}/lifecycle` && request.method() === 'POST') {
        const body = request.postDataJSON()
        expect(body.planSha256).toBe(planDigest)
        const key = request.headers()['idempotency-key'] ?? ''
        expect(key).toMatch(/^[a-f0-9-]{36}$/)
        if (!state.lifecycleKeys.includes(key)) {
          state.lifecycleKeys.push(key)
          state.lifecycleVersion++
          state.lifecycleState = body.action === 'stop' ? 'Stopping' : 'Resuming'
          state.lifecycleOperation = {
            operationId: runId,
            workspaceId: id,
            action: body.action,
            state: 'Running',
            phase: state.lifecycleIdeDraining ? 'WaitingForIde' : 'HostConfirmation',
            completedAtUtc: null,
            code: state.lifecycleAuthorization
              ? 'WORKSPACE_LIFECYCLE_AUTHORIZATION_REQUIRED'
              : state.lifecycleIdeDraining
                ? 'WORKSPACE_LIFECYCLE_IDE_DRAINING'
                : null,
          }
        }
        if (state.loseLifecycleReply) {
          state.loseLifecycleReply = false
          return route.abort('failed')
        }
        return fulfill(state.lifecycleOperation, 202)
      }
      if (suffix === `/${id}/lifecycle/${runId}/authorize`) {
        state.lifecycleAuthorization = false
        if (state.lifecycleOperation) state.lifecycleOperation.code = null
        return fulfill(state.lifecycleOperation, 202)
      }
      if (suffix === `/${id}/lifecycle` || suffix === `/${id}/lifecycle/${runId}`) {
        const operation = state.lifecycleOperation
        if (operation && !state.lifecycleAuthorization && !state.lifecycleIdeDraining) {
          state.lifecycleState = operation.action === 'stop' ? 'Stopped' : 'Active'
          operation.state = 'Succeeded'
          operation.phase = state.lifecycleState
          operation.code = null
          operation.completedAtUtc = '2026-11-10T06:00:00Z'
        }
        return fulfill(operation)
      }
      if (suffix === `/${id}/storage-plan`)
        return fulfill({
          workspaceId: id,
          storageRootId: 'qa-root',
          environmentSha256: digest,
          diskMiB: 1024,
          planSha256: planDigest,
        })
      if (suffix === `/${id}/storage-allocation`) {
        state.allocationBody = request.postDataJSON()
        state.allocated = true
        return fulfill(workspace())
      }
      if (suffix === `/${id}/runner-preflight`)
        return fulfill({
          workspaceId: id,
          workspaceVersion: 3,
          environmentSha256: digest,
        })
      if (suffix === `/${id}/pipelines/${pipelineId}` && request.method() === 'GET') {
        return state.pipeline ? fulfill(state.pipeline) : fulfill({}, 404)
      }
      if (suffix === `/${id}/pipelines`) {
        if (request.method() === 'GET') return fulfill(state.pipeline ? [state.pipeline] : [])
        const input = request.postDataJSON() as {
          steps: WorkspacePipelineStep[]
          isolatedParallel?: boolean
        }
        state.pipelineKeys.push(request.headers()['idempotency-key'] ?? '')
        state.pipelineRequests.push(input)
        state.pipeline ??= {
          pipelineId,
          workspaceId: id,
          state: 'Queued',
          cancellationRequested: false,
          createdAtUtc: '2026-11-09T13:00:00Z',
          completedAtUtc: null,
          isolatedParallel: input.isolatedParallel,
          steps: input.steps.map((step) => ({
            ...step,
            state: 'Waiting',
            skipReason: null,
            runId: null,
            startedAtUtc: null,
            completedAtUtc: null,
            exitCode: null,
          })),
        }
        if (state.losePipelineReply) {
          state.losePipelineReply = false
          return route.abort('failed')
        }
        return fulfill(state.pipeline, 202)
      }
      if (suffix === `/${id}/pipelines/${pipelineId}/cancel` && state.pipeline) {
        state.pipeline = {
          ...state.pipeline,
          state: 'Canceled',
          cancellationRequested: true,
          completedAtUtc: '2026-11-09T13:05:00Z',
          steps: state.pipeline.steps.map((step) =>
            step.runId ? step : { ...step, state: 'Skipped', skipReason: 'Canceled' },
          ),
        }
        return fulfill(state.pipeline, 202)
      }
      if (suffix === `/${id}/runs`) {
        if (request.method() === 'GET')
          return fulfill({ items: state.queued ? [run()] : [], nextAfter: null })
        state.queueKeys.push(request.headers()['idempotency-key'] ?? '')
        expect(request.postDataJSON()).toEqual(workspaceTask())
        state.queued = true
        if (state.loseQueueReply) {
          state.loseQueueReply = false
          return route.abort('failed')
        }
        return fulfill(run(), 202)
      }
      if (suffix === `/${id}/runs/${runId}`) return fulfill(run())
      if (suffix === `/${id}/runs/${runId}/resources`) {
        if (!state.showLiveResources) return fulfill({ state: 'Unavailable' })
        if (++state.liveResourceRequests === 1) return fulfill({ state: 'Pending' })
        return fulfill({
          state: 'Live',
          timeline: {
            limited: false,
            points: [
              { elapsedMs: 0, cpuUsageUsec: 0, memoryCurrentBytes: 65000000 },
              { elapsedMs: 2450, cpuUsageUsec: 700000, memoryCurrentBytes: 92000000 },
            ],
          },
          output: {
            limited: true,
            items: [
              { sequence: 2, elapsedMs: 2150, stream: 'stdout', kind: 'TestsCollected', count: 4 },
              {
                sequence: 3,
                elapsedMs: 2450,
                stream: 'stderr',
                kind: 'CompilerWarning',
                code: 'CS0103',
              },
            ],
          },
        })
      }
      if (suffix === `/${id}/runs/${runId}/cancel`) {
        state.canceled = true
        return fulfill(run(), 202)
      }
      return fulfill({ code: 'FIXTURE_PATH_UNKNOWN' }, 404)
    },
  )
  return state
}

// Synthetic metadata exercises the production Vue bundle only. It does not
// establish real Agent, identity, HDD copying or archive verification.
function archiveView(): WorkspaceArchive {
  return {
    archiveId,
    workspaceId: id,
    state: 'Running',
    phase: 'AwaitingConfirmation',
    code: null,
    awaitingConfirmation: true,
    authorizationRequired: false,
    cancelRequested: false,
    planJson: JSON.stringify({ planSha256: planDigest, entryCount: 2, totalBytes: 17 }),
    captureJson: null,
    verifyJson: null,
    completedAtUtc: null,
    retainsSource: true,
    reservesBudget: true,
  }
}
function archiveReceipt() {
  return JSON.stringify({
    operationId: archiveId,
    receiptSha256: 'c'.repeat(64),
    archiveSha256: 'd'.repeat(64),
    archiveIndexSha256: 'e'.repeat(64),
    archiveBytes: 128,
  })
}
for (const width of [320, 1440])
  for (const colorScheme of ['light', 'dark'] as const) {
    test(`workspace HDD archive ${width} ${colorScheme}: explicit confirmation, reload, verify receipt and resume fence`, async ({
      page,
    }) => {
      const state = await fixture(page)
      state.registered = state.allocated = true
      state.lifecycleState = 'Stopped'
      state.lifecycleVersion = 2
      await page.setViewportSize({ width, height: 900 })
      await page.emulateMedia({ colorScheme })
      await page.goto(`${workspacePath}/${id}/environment`)
      const card = page.getByRole('region', { name: '开发空间 HDD 归档' })
      await card.getByRole('button', { name: '核对 HDD 归档计划', exact: true }).click()
      await expect(card.getByText('等待确认归档', { exact: true })).toBeVisible()
      const confirm = card.getByRole('button', { name: '确认 HDD 归档', exact: true })
      await expect(confirm).toBeDisabled()
      await expect(page.getByRole('button', { name: '核对恢复计划', exact: true })).toBeDisabled()
      await card.locator('label.el-checkbox').click()
      await confirm.click()
      await expect(card.getByText('正在复制到 HDD', { exact: true })).toBeVisible()
      await page.reload()
      await expect(card.getByText('正在复制到 HDD', { exact: true })).toBeVisible()
      state.archive!.captureJson = archiveReceipt()
      state.archive!.phase = 'Verify'
      await card.getByRole('button', { name: '刷新归档状态' }).click()
      await expect(card.getByText('正在独立校验归档', { exact: true })).toBeVisible()
      await expect(page.getByRole('button', { name: '核对恢复计划', exact: true })).toBeDisabled()
      state.archive!.verifyJson = archiveReceipt()
      state.archive!.state = 'Succeeded'
      state.archive!.phase = 'Archived'
      state.archive!.completedAtUtc = '2026-11-10T16:00:00Z'
      await card.getByRole('button', { name: '刷新归档状态' }).click()
      await expect(card.getByText('HDD 副本已独立校验；原源码与资源预算继续保留。')).toBeVisible()
      await expect(card.getByText('c'.repeat(64), { exact: true })).toBeVisible()
      await expect(page.getByRole('button', { name: '核对恢复计划', exact: true })).toBeEnabled()
      expect(state.archiveKeys).toHaveLength(1)
      expect(state.archiveConfirmations).toHaveLength(1)
      expect(
        await page.evaluate(
          () => document.documentElement.scrollWidth <= document.documentElement.clientWidth,
        ),
      ).toBe(true)
      await page.screenshot({
        path: `test-results/workspace-archive-${width}-${colorScheme}.png`,
        fullPage: true,
      })
    })
  }
test('Web IDE opens the registered origin with an opaque POST handoff', async ({ page }) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  const detail = `${workspacePath}/${id}/environment`
  const open = page.getByRole('button', { name: '打开 Web IDE' })
  await page.goto(detail)
  await expect(page.getByRole('heading', { name: 'browser-space' })).toBeVisible()
  await expect(open).toHaveCount(0)

  state.ideOrigin = 'https://ide.example.test'
  const action = state.ideOrigin + '/.well-known/whaledeck/workspace-session'
  await page.route(action, async (route) => {
    expect(route.request().method()).toBe('POST')
    expect(route.request().postData()).toBe('handoff=fixture-opaque-ide-handoff')
    await route.fulfill({ contentType: 'text/html', body: '<h1>Workspace IDE fixture</h1>' })
  })
  await page.reload()
  await expect(open).toBeVisible()
  await open.click()
  await expect(page).toHaveURL(action)
  await expect(page.getByRole('heading', { name: 'Workspace IDE fixture' })).toBeVisible()
})

test('Web IDE keeps the handoff on the workspace page when the destination changes', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.ideOrigin = 'https://ide.example.test'
  state.ideAction = 'https://other.example.test/.well-known/whaledeck/workspace-session'
  const detail = `${workspacePath}/${id}/environment`
  let submissions = 0
  await page.route('https://other.example.test/**', async (route) => {
    submissions++
    await route.abort()
  })
  await page.goto(detail)
  await page.getByRole('button', { name: '打开 Web IDE' }).click()
  await expect(page.getByText('IDE 启动地址已变更或票据已过期，请刷新后重新打开。')).toBeVisible()
  await expect(page).toHaveURL(new RegExp(detail + '$'))
  expect(submissions).toBe(0)
})

test('polls live resource samples for the selected run and removes them after cancellation', async ({
  page,
}, info) => {
  const state = await fixture(page)
  state.registered = state.allocated = state.queued = state.showLiveResources = true
  await page.goto(`${workspacePath}/${id}/runs/${runId}`)
  await expect(page.getByText('等待任务资源采样。')).toBeVisible()
  const trend = page.getByRole('region', { name: '运行资源趋势' })
  const cpu = trend.getByRole('img', { name: /2\.45 秒.*毫核/ })
  await expect(cpu).toBeVisible({ timeout: 10_000 })
  await expect(cpu.locator('circle.telemetry-chart__point')).toBeVisible()
  await trend.screenshot({ path: info.outputPath('workspace-live-resources.png') })
  expect(state.liveResourceRequests).toBeGreaterThan(1)
  const output = page.getByRole('region', { name: '实时输出' })
  await expect(output.getByText('收集到的测试数 4')).toBeVisible()
  await expect(output.getByText('编译警告 CS0103')).toBeVisible()
  await expect(output.getByText('stderr', { exact: true })).toBeVisible()
  await expect(output.getByText('输出较多或有超长行，部分记录已省略。')).toBeVisible()
  await output.screenshot({ path: info.outputPath('workspace-live-output.png') })
  await page.getByRole('button', { name: '取消运行' }).click()
  await expect(trend).toHaveCount(0)
  await expect(page.getByText('已取消', { exact: true })).toBeVisible()
  await expect(page.getByRole('region', { name: '最后收到的输出' })).toBeVisible()
  await page.reload()
  await expect(page.getByText('已取消', { exact: true })).toBeVisible()
  await expect(page.getByRole('region', { name: /收到的输出|实时输出/ })).toHaveCount(0)
})

test('keeps workspace task activity through report cleanup and page reload', async ({
  page,
}, info) => {
  const state = await fixture(page)
  state.registered = state.allocated = state.queued = true
  state.activityStep = 'Dispatch'
  await page.setViewportSize({ width: 390, height: 960 })
  await page.goto(`${workspacePath}/${id}/runs/${runId}`)
  const progress = page.getByRole('region', { name: '任务进度' })
  await expect(progress.getByText('已记录宿主派发')).toBeVisible()
  state.activityStep = 'ReportStored'
  await expect(progress.getByText('报告已生成')).toBeVisible({ timeout: 10_000 })
  await expect(
    page.getByText('退出码', { exact: true }).locator('xpath=following-sibling::dd[1]'),
  ).toHaveText('1')
  state.activityStep = 'Retired'
  await expect(progress.getByText('报告原件已完成清理')).toBeVisible({ timeout: 10_000 })
  await page.reload()
  await expect(progress.getByText('报告原件已完成清理')).toBeVisible()
  await expect(progress.getByText('已进入队列')).toHaveCount(1)
  await expect(progress.locator('time[datetime]')).toHaveCount(5)
  await progress.screenshot({ path: info.outputPath('workspace-run-activity.png') })
})

test('submits and resumes a workspace pipeline and cancels its pending steps', async ({
  page,
}, info) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.templateVersion = digest
  state.losePipelineReply = true
  await page.setViewportSize({ width: 390, height: 960 })
  await page.goto(`${workspacePath}/${id}/runs`)
  const editor = page.getByRole('region', { name: '开发流水线' })
  await editor.getByRole('button', { name: '添加步骤' }).click()
  await editor.getByRole('button', { name: '添加步骤' }).click()
  const second = editor.getByRole('listitem').filter({ hasText: '步骤 2' })
  await second.getByText('.NET 构建', { exact: true }).click({ timeout: 10_000 })
  await page.getByRole('option', { name: 'Node 测试' }).click({ timeout: 10_000 })
  await editor.getByRole('button', { name: '提交流水线' }).click()
  await editor.getByRole('button', { name: '使用原请求重试' }).click()
  await expect(editor.getByText('排队中', { exact: true })).toBeVisible()
  expect(state.pipelineKeys).toHaveLength(2)
  expect(state.pipelineKeys[0]).toBeTruthy()
  expect(state.pipelineKeys[1]).toEqual(state.pipelineKeys[0])
  expect(state.pipelineRequests).toEqual([
    {
      steps: [
        { key: 'step-1', runtime: 'dotnet', task: 'build', dependsOn: [] },
        { key: 'step-2', runtime: 'node', task: 'test', dependsOn: ['step-1'] },
      ],
    },
    state.pipelineRequests[0],
  ])
  await page.reload()
  await expect(editor.getByText('step-2 依赖 step-1')).toBeVisible()
  await editor.getByRole('button', { name: '取消流水线' }).click()
  await expect(editor.getByText('已取消', { exact: true })).toBeVisible()
  await expect(editor.getByText('已跳过', { exact: true })).toHaveCount(2)
  await editor.screenshot({ path: info.outputPath('workspace-pipeline.png') })
})

test('submits independent workspace steps and shows them running together', async ({ page }) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.templateVersion = digest
  await page.setViewportSize({ width: 390, height: 960 })
  await page.goto(`${workspacePath}/${id}/runs`)
  const editor = page.getByRole('region', { name: '开发流水线' })
  await editor.getByText('并行运行独立步骤', { exact: true }).click()
  await expect(editor.getByRole('checkbox', { name: '并行运行独立步骤' })).toBeChecked()
  await expect(editor.getByText(/每个步骤使用启动时的源码副本/)).toBeVisible()
  await editor.getByRole('button', { name: '添加步骤' }).click()
  await editor.getByRole('button', { name: '添加步骤' }).click()
  const second = editor.getByRole('listitem').filter({ hasText: '步骤 2' })
  await second.getByText('.NET 构建', { exact: true }).click()
  await page.getByRole('option', { name: 'Node 测试' }).click()
  await editor.getByRole('button', { name: '提交流水线' }).click()
  await expect(editor.getByText('隔离并行', { exact: true })).toBeVisible()
  expect(state.pipelineRequests).toEqual([
    {
      isolatedParallel: true,
      steps: [
        { key: 'step-1', runtime: 'dotnet', task: 'build', dependsOn: [] },
        { key: 'step-2', runtime: 'node', task: 'test', dependsOn: [] },
      ],
    },
  ])
  state.pipeline = {
    ...state.pipeline!,
    state: 'Running',
    steps: state.pipeline!.steps.map((step, index) => ({
      ...step,
      state: 'Running',
      runId: index ? '6737635a-79c0-46aa-96b5-72d109f6fd3e' : runId,
    })),
  }
  await editor.getByRole('button', { name: '刷新流水线' }).click()
  await expect(editor.locator('.pipeline-steps').getByText('运行中', { exact: true })).toHaveCount(
    2,
  )
  await expect(editor.getByRole('link', { name: 'node · test' })).toBeVisible()
})

test('Web IDE task waits for the registered origin on the run page', async ({ page }) => {
  const state = await fixture(page)
  state.registered = state.allocated = state.ideRuntime = true
  state.loseQueueReply = false
  await page.goto(`${workspacePath}/${id}/runs`)
  const open = page.getByRole('button', { name: '打开 Web IDE' })
  await expect(page.getByRole('main').getByText('启动 Web IDE', { exact: true })).toBeVisible()
  await expect(open).toHaveCount(0)
  await page.getByRole('button', { name: '提交运行' }).click()
  await expect(page.getByText('code-server · ide', { exact: true })).toBeVisible()
  await expect(open).toHaveCount(0)
  state.ideOrigin = 'https://ide.example.test'
  await expect(open).toBeVisible({ timeout: 10_000 })
  state.ideOrigin = null
  await expect(open).toHaveCount(0, { timeout: 10_000 })
  expect(state.queueKeys).toHaveLength(1)
})

test('private preview waits for its service and submits the handoff to its dedicated host', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = state.ideRuntime = true
  state.previewOrigin = 'https://frontend-preview.example.test'
  const destination = state.previewOrigin + '/.well-known/whaledeck/workspace-session'
  await page.route(destination, async (route) => {
    expect(route.request().method()).toBe('POST')
    expect(route.request().postData()).toBe('handoff=fixture-opaque-preview-handoff')
    await route.fulfill({ contentType: 'text/html', body: '<h1>Frontend preview</h1>' })
  })

  await page.goto(`${workspacePath}/${id}/runs`)
  const open = page.getByRole('button', { name: '打开 frontend 预览' })
  await expect(open).toBeDisabled()
  state.previewReady = true
  await page.reload()
  await expect(open).toBeEnabled()
  await open.click()
  await expect(page.getByRole('heading', { name: 'Frontend preview' })).toBeVisible()
  await expect(page).toHaveURL(destination)
})

test('workspace stop confirms IDE cancellation and waits for the host', async ({ page }) => {
  const state = await fixture(page)
  state.registered = state.allocated = state.lifecycleIdeDraining = true
  state.ideOrigin = 'https://ide.example.test'
  await page.goto(`${workspacePath}/${id}/environment`)
  const open = page.getByRole('button', { name: '打开 Web IDE' })
  await expect(open).toBeVisible()
  await page.getByRole('button', { name: '核对停用计划' }).click()
  await expect(
    page.getByText('确认后会撤销 Web IDE 会话，等待宿主确认任务结束，再停用空间。'),
  ).toBeVisible()
  await page.locator('.workspace-lifecycle label.el-checkbox').click()
  await page.getByRole('button', { name: '确认停用空间' }).click()
  await expect(page.getByText('Web IDE 会话已撤销，正在等待宿主确认 IDE 已关闭。')).toBeVisible()
  await expect(page.getByText('停用确认中', { exact: true })).toBeVisible()
  await expect(open).toHaveCount(0)
  state.lifecycleIdeDraining = false
  await expect(page.getByText('已停用', { exact: true })).toBeVisible({ timeout: 10_000 })
  expect(state.lifecycleKeys).toHaveLength(1)
})

test('workspace HDD archive: lost replies recover the original operation and cancellation retains the fence until settled', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.lifecycleState = 'Stopped'
  state.lifecycleVersion = 2
  state.loseArchiveReply = state.loseArchiveConfirmation = state.loseArchiveCancel = true
  await page.goto(`${workspacePath}/${id}/environment`)
  const card = page.getByRole('region', { name: '开发空间 HDD 归档' })
  await card.getByRole('button', { name: '核对 HDD 归档计划', exact: true }).click()
  await expect(card.getByText('等待确认归档', { exact: true })).toBeVisible({ timeout: 10_000 })
  await card.locator('label.el-checkbox').click()
  await card.getByRole('button', { name: '确认 HDD 归档', exact: true }).click()
  await card.getByRole('button', { name: '刷新归档状态' }).click()
  await expect(card.getByText('正在复制到 HDD', { exact: true })).toBeVisible()
  state.archive!.authorizationRequired = true
  state.archive!.code = 'WORKSPACE_ARCHIVE_AUTHORIZATION_REQUIRED'
  await card.getByRole('button', { name: '刷新归档状态' }).click()
  await card.getByRole('button', { name: '重新授权归档', exact: true }).click()
  await expect(card.getByRole('button', { name: '重新授权归档', exact: true })).toHaveCount(0)
  await card.getByRole('button', { name: '取消归档', exact: true }).click()
  await card.getByRole('button', { name: '刷新归档状态' }).click()
  await expect(card.getByRole('button', { name: '等待原任务停止确认', exact: true })).toBeDisabled()
  await expect(page.getByRole('button', { name: '核对恢复计划', exact: true })).toBeDisabled()
  state.archive!.state = state.archive!.phase = 'Canceled'
  state.archive!.completedAtUtc = '2026-11-10T16:00:00Z'
  await card.getByRole('button', { name: '刷新归档状态' }).click()
  await expect(
    card.getByText('原执行已结束。HDD 可能保留部分副本与日志，请勿把取消当作数据已清理。'),
  ).toBeVisible()
  await expect(page.getByRole('button', { name: '核对恢复计划', exact: true })).toBeEnabled()
  expect(state.archiveKeys).toHaveLength(1)
  expect(state.archiveConfirmations).toHaveLength(1)
})
test('workspace HDD archive: denied reads stop polling and hide retained metadata until manual recovery', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.lifecycleState = 'Stopped'
  state.lifecycleVersion = 2
  state.archive = archiveView()
  await page.goto(`${workspacePath}/${id}/environment`)
  const card = page.getByRole('region', { name: '开发空间 HDD 归档' })
  await expect(card.getByText('等待确认归档', { exact: true })).toBeVisible()
  state.archiveStatus = 403
  await card.getByRole('button', { name: '刷新归档状态' }).click()
  await expect(page.getByText(/权限已撤销/)).toBeVisible()
  await expect(card).toHaveCount(0)
  await expect(page.getByText(archiveId, { exact: true })).toHaveCount(0)
  await expect(page.getByRole('button', { name: '核对恢复计划', exact: true })).toHaveCount(0)
  const reads = state.archiveReads
  await page.waitForTimeout(3500)
  expect(state.archiveReads).toBe(reads)
  state.archiveStatus = 200
  await page.getByRole('button', { name: '重新加载', exact: true }).click()
  await expect(card.getByText('等待确认归档', { exact: true })).toBeVisible()
  state.archiveStatus = 401
  await card.getByRole('button', { name: '刷新归档状态' }).click()
  await expect(page).toHaveURL((url) => url.pathname === '/login')
  await expect(card).toHaveCount(0)
  await expect(page.getByText(archiveId, { exact: true })).toHaveCount(0)
})

test('idle stop and resume preserve the plan and original key after a lost reply at 320px', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.loseLifecycleReply = true
  await page.setViewportSize({ width: 320, height: 800 })
  await page.emulateMedia({ colorScheme: 'dark' })
  await page.goto(`${workspacePath}/${id}/environment`)
  const card = page.locator('.workspace-lifecycle')
  await card.getByRole('button', { name: '核对停用计划', exact: true }).click()
  const confirm = card.getByRole('button', { name: '确认停用空间', exact: true })
  await expect(confirm).toBeDisabled()
  await card.locator('label.el-checkbox').click()
  await confirm.click()
  await expect(
    card.getByText('未能确认服务器结果。请检查连接后刷新，或用原提交重试。'),
  ).toBeVisible()
  await confirm.click()
  await expect(card.getByText('已停用', { exact: true })).toBeVisible()
  expect(state.lifecycleKeys).toHaveLength(1)
  await page.getByRole('link', { name: '运行记录', exact: true }).click()
  await expect(page.getByText('空间已停用或正在切换状态，恢复后可提交新任务。')).toBeVisible()
  await expect(page.getByRole('button', { name: '提交运行', exact: true })).toHaveCount(0)
  await page.getByRole('link', { name: '环境与存储', exact: true }).click()
  await card.getByRole('button', { name: '核对恢复计划', exact: true }).click()
  await card.locator('label.el-checkbox').click()
  await card.getByRole('button', { name: '确认恢复空间', exact: true }).click()
  await expect(card.getByText('可用', { exact: true })).toBeVisible()
  expect(state.lifecycleVersion).toBe(3)
  expect(state.lifecycleKeys).toHaveLength(2)
  expect(
    await page.evaluate(
      () => document.documentElement.scrollWidth <= document.documentElement.clientWidth,
    ),
  ).toBe(true)
})

test('a pending stop survives reload and requires fresh authorization before confirmation', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.lifecycleAuthorization = true
  await page.goto(`${workspacePath}/${id}/environment`)
  const card = page.locator('.workspace-lifecycle')
  await card.getByRole('button', { name: '核对停用计划', exact: true }).click()
  await card.locator('label.el-checkbox').click()
  await card.getByRole('button', { name: '确认停用空间', exact: true }).click()
  await expect.poll(() => state.lifecycleKeys.length).toBe(1)
  await expect(card.getByText('停用确认中', { exact: true })).toBeVisible()
  await page.reload()
  await expect(card.getByText('停用确认中', { exact: true })).toBeVisible()
  await card.getByRole('button', { name: '重新授权继续', exact: true }).click()
  await expect(card.getByText('已停用', { exact: true })).toBeVisible()
  expect(state.lifecycleKeys).toHaveLength(1)
})

test('requires reviewing the current environment template after its version changes', async ({
  page,
}, info) => {
  const state = await fixture(page)
  state.templateVersion = 'c'.repeat(64)
  state.withPostgres = true
  state.refreshedTemplateVersion = 'd'.repeat(64)
  await page.goto(workspacePath + '/new')
  const slug = page.getByRole('textbox', { name: '空间标识' })
  const select = page.getByRole('combobox', { name: '环境模板' })
  const submit = page.getByRole('button', { name: '登记空间', exact: true })
  await slug.fill('browser-space')
  await select.press('ArrowDown')
  await page.getByRole('option', { name: 'C# + Vue', exact: true }).click()
  await expect(page.getByRole('checkbox', { name: 'node 22' })).toBeChecked()
  await expect(page.getByRole('checkbox', { name: 'dotnet 10.0.402' })).toBeChecked()
  await expect(page.getByText('PostgreSQL 18.6 测试服务')).toBeVisible()
  await expect(page.getByRole('spinbutton', { name: '内存（MiB）' })).toBeDisabled()
  await expect(page.getByText('c'.repeat(64), { exact: true })).toBeVisible()
  await submit.click()
  await expect(
    page.getByText('模板、固定镜像或预算已变化，请重新选择模板并核对版本。'),
  ).toBeVisible()
  await expect(slug).toHaveValue('browser-space')
  await expect(submit).toBeDisabled()
  await select.press('ArrowDown')
  await page.getByRole('option', { name: 'C# + Vue', exact: true }).click()
  await expect(page.getByText('d'.repeat(64), { exact: true })).toBeVisible()
  await expect(
    page.getByText('模板、固定镜像或预算已变化，请重新选择模板并核对版本。'),
  ).toHaveCount(0)
  await page.screenshot({ path: info.outputPath('workspace-template-review.png') })
  await submit.click()
  await expect(page.getByText('登记模板', { exact: true })).toBeVisible()
  await expect(page.getByText('d'.repeat(64), { exact: true })).toBeVisible()
  await expect(page.getByText('测试服务', { exact: true })).toBeVisible()
  await expect(page.getByText('postgres@sha256:' + planDigest, { exact: true })).toBeVisible()
  expect(new Set(state.registrationKeys).size).toBe(2)
})

test('registers a space, confirms storage, recovers a lost submission and downloads a report', async ({
  page,
}, info) => {
  const state = await fixture(page)
  const reproduction = 'node --test --test-reporter=spec --test-reporter-destination=stderr'
  const imageDigest = 'sha256:' + 'd'.repeat(64)
  const lockDigest = 'e'.repeat(64)
  state.reportJson = JSON.stringify({
    ...report,
    source: {
      ...report.source,
      dependencyLocks: {
        files: [{ file: '前端/pnpm-lock.yaml', sha256: lockDigest }],
        limited: true,
      },
    },
    environment: { ...report.environment, tools: [{ name: 'node', version: '22', imageDigest }] },
    reproduction: {
      runtime: 'node',
      task: 'test',
      script: reproduction,
      cpuMillis: 1000,
      memoryMiB: 2048,
      deadlineSeconds: 180,
    },
  })
  await page.goto(workspacePath)
  await expect(page.getByText('暂无可见的开发空间')).toBeVisible()
  await page.getByRole('link', { name: '登记开发空间', exact: true }).click()
  await page.getByRole('textbox', { name: '空间标识' }).fill('browser-space')
  await page.getByText('node 22', { exact: true }).click()
  await expect(page.getByRole('checkbox', { name: 'node 22' })).toBeChecked()
  await page.getByRole('button', { name: '登记空间', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'browser-space' })).toBeVisible()
  await page.getByRole('button', { name: '核对存储计划' }).click()
  await expect(page.getByText(planDigest, { exact: true })).toBeVisible()
  await page.getByRole('button', { name: '确认分配存储' }).click()
  await expect(page.getByRole('button', { name: '核验 Runner 存储' })).toBeVisible()
  expect(state.allocationBody).toEqual({ planSha256: planDigest })
  await page.getByRole('button', { name: '核验 Runner 存储' }).click()
  await expect(page.getByText('Runner 存储和配额核验通过。')).toBeVisible()
  await page.getByRole('link', { name: '运行记录', exact: true }).click()
  await page.getByRole('button', { name: '提交运行' }).click()
  await page.getByRole('button', { name: '使用原任务重试' }).click()
  await expect(page).toHaveURL(new RegExp('/runs/' + runId + '$'))
  expect(state.queueKeys).toHaveLength(2)
  expect(state.queueKeys[0]).toMatch(/^[0-9a-f-]{36}$/)
  expect(state.queueKeys[0]).toBe(state.queueKeys[1])
  await expect(page.getByText('运行中', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: '取消运行' }).click()
  await expect(page.getByText('已取消', { exact: true })).toBeVisible()
  await page.getByRole('link', { name: '返回运行记录' }).click()
  await page.reload()
  await expect(page.getByRole('link', { name: 'node · test' })).toBeVisible()
  await page.getByRole('link', { name: '运行报告', exact: true }).click()
  await expect(page.getByRole('heading', { name: '运行报告' })).toBeVisible()
  await expect(page.getByText('已取消', { exact: true })).toBeVisible()
  await expect(page.getByText('node 锁定镜像', { exact: true })).toBeVisible()
  await expect(page.getByText(imageDigest, { exact: true })).toBeVisible()
  await expect(page.getByText('前端/pnpm-lock.yaml', { exact: true })).toBeVisible()
  await expect(page.getByText(lockDigest, { exact: true })).toBeVisible()
  await expect(page.getByText('部分候选未纳入报告。', { exact: true })).toBeVisible()
  await expect(page.locator('.reproduction-command')).toHaveText(reproduction)
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write'])
  await page.getByRole('button', { name: '复制复现命令', exact: true }).click()
  await expect(page.getByText('复现命令已复制', { exact: true })).toBeVisible()
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(reproduction)
  for (const [label, extension, expected] of [
    ['JSON', 'json', state.reportJson],
    ['Markdown', 'md', markdown],
  ]) {
    const download = page.waitForEvent('download')
    await page.getByRole('button', { name: '下载 ' + label }).click()
    const saved = await download
    expect(saved.suggestedFilename()).toBe(`workspace-run-${runId}.${extension}`)
    expect(await readFile((await saved.path())!, 'utf8')).toBe(expected)
  }
  const bundleDownload = page.waitForEvent('download')
  await page.getByRole('button', { name: '下载诊断包', exact: true }).click()
  const bundle = await bundleDownload
  expect(bundle.suggestedFilename()).toBe(`workspace-run-${runId}-diagnostics.zip`)
  expect(await readFile((await bundle.path())!)).toEqual(sampleZip(0x44))
  await page.screenshot({ path: info.outputPath('workspace-report-desktop.png') })

  state.pythonRuntime = true
  state.queued = state.canceled = false
  await page.goto(`${workspacePath}/${id}/runs`)
  await expect(page.getByRole('main').getByText('Python 测试', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: '提交运行' }).click()
  await expect(page.getByText('python · test', { exact: true })).toBeVisible()
  expect(state.queueKeys).toHaveLength(3)
})

test('guards the workspace and verifies delegated report downloads on a narrow viewport', async ({
  page,
}, info) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const state = await fixture(page, false)
  await page.goto(workspacePath)
  await expect(page.getByText(/当前账号没有这项开发空间权限/)).toBeVisible()
  await expect(page.getByRole('link', { name: '登记开发空间' })).toHaveCount(0)
  state.badDigest = true
  await page.goto(reportUrl)
  await expect(page.getByText('报告完整性核验失败。')).toBeVisible()
  await expect(page.getByRole('button', { name: '下载 JSON' })).toHaveCount(0)
  state.badDigest = false
  await page.getByRole('button', { name: '重新读取' }).click()
  await expect(page.getByText('运行结论')).toBeVisible()
  await expect(page.getByText('node 版本', { exact: true })).toBeVisible()
  await expect(page.getByText('node 锁定镜像', { exact: true })).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '启动时的依赖锁文件' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: '复制复现命令', exact: true })).toHaveCount(0)
  const viewport = await page.evaluate(() => ({
    width: window.innerWidth,
    content: document.documentElement.scrollWidth,
  }))
  expect(viewport.content).toBeLessThanOrEqual(viewport.width)
  await page.screenshot({ path: info.outputPath('workspace-report-mobile.png') })
  await page.locator('.theme-switch .el-switch__core').click({ timeout: 5000 })
  await expect(page.locator('html')).toHaveClass(/\bdark\b/)
  await expect(page.getByText('运行结论')).toBeVisible()
  await page.screenshot({ path: info.outputPath('workspace-report-mobile-dark.png') })
  state.reportAllowed = false
  await page.getByRole('button', { name: '下载诊断包', exact: true }).click()
  await expect(page.getByText(/当前账号没有这项开发空间权限/)).toBeVisible()
  await expect(page.getByText('运行结论')).toHaveCount(0)
})

test('shows coverage and resource trends for a failed run and distinguishes an absent collector', async ({
  page,
}, info) => {
  const state = await fixture(page)
  state.reportJson = JSON.stringify({
    ...report,
    source: {
      fingerprint: digest,
      gitCommit: 'c'.repeat(40),
      dirty: false,
      changedDuringRun: true,
    },
    diagnostics: {
      observations: {
        outputBytes: 2000000,
        scannedBytes: 1048576,
        scanLimitBytes: 1048576,
        scanLimited: true,
        untrustedErrorCodes: ['CS0103'],
        errorCodesLimited: false,
        untrustedCategories: ['PermissionDenied'],
        resourceSamples: 1,
        resourceMaxima: { 'memory.peak:bytes': 123456 },
      },
    },
    outcome: 'Failed',
    exitCode: 1,
    steps: [
      {
        ...report.steps[0],
        outcome: 'Failed',
        exitCode: 1,
        tests: [
          {
            artifactId: id,
            format: 'Lcov',
            integrity: 'Matched',
            collection: 'Present',
            result: {
              state: 'Parsed',
              counts: null,
              coverage: { lines: { covered: 2, total: 3 }, branches: null },
            },
          },
        ],
      },
    ],
  })
  await page.goto(reportUrl)
  await expect(page.getByText('c'.repeat(40), { exact: true })).toBeVisible()
  await expect(
    page.getByText('运行期间工作树变化').locator('xpath=following-sibling::dd[1]'),
  ).toHaveText('是')
  await expect(page.getByText('行覆盖 2/3 · 分支覆盖 无可测量项')).toBeVisible()
  await expect(page.getByText('CS0103', { exact: true })).toBeVisible()
  await expect(page.getByText('达到扫描上限（1048576 字节）。')).toBeVisible()
  await expect(page.getByText('123456', { exact: true })).toBeVisible()
  await expect(page.getByRole('region', { name: '运行资源趋势' })).toHaveCount(0)
  const present = JSON.parse(state.reportJson)
  present.diagnostics.observations.resourceSamples = 4
  present.diagnostics.observations.resourceTimeline = {
    points: [
      { elapsedMs: 0, cpuUsageUsec: 10000, memoryCurrentBytes: 150000000 },
      { elapsedMs: 225, cpuUsageUsec: 100000, memoryCurrentBytes: 275000000 },
      { elapsedMs: 1100, cpuUsageUsec: 600000, memoryCurrentBytes: 210000000 },
    ],
    limited: true,
  }
  present.diagnostics.observations.locations = {
    items: [{ file: 'src/源码.cs', line: 21, column: 4, code: 'CS0103' }],
    limited: true,
  }
  present.diagnostics.observations.stackFrames = {
    items: [
      { file: 'tests/Case.cs', line: 10 },
      { file: 'tests/Caller.mjs', line: 2, column: 9 },
    ],
    limited: true,
  }
  present.steps[0].key = 'dotnet-test'
  present.steps[0].tests = [
    {
      artifactId: id,
      format: 'Cobertura',
      integrity: 'Missing',
      collection: 'Missing',
      result: null,
    },
  ]
  state.reportJson = JSON.stringify(present)
  await page.reload()
  await expect(page.getByText('src/源码.cs:21:4', { exact: true })).toBeVisible()
  await expect(page.getByText('诊断位置候选已截断。')).toBeVisible()
  await expect(page.locator('ol.diagnostic-locations li')).toHaveText([
    'tests/Case.cs:10',
    'tests/Caller.mjs:2:9',
  ])
  await expect(page.getByText('异常栈位置候选已截断。')).toBeVisible()
  const timeline = page.getByRole('region', { name: '运行资源趋势' })
  await expect(timeline.getByRole('img', { name: /1\.1 秒.*毫核/ })).toBeVisible()
  await expect(timeline.getByRole('img', { name: /1\.1 秒.*MiB/ })).toBeVisible()
  await expect(timeline.getByText(/长任务保留了间隔较大的采样点/)).toBeVisible()
  await timeline.getByText('采样明细（3 个）').click()
  await expect(timeline.getByRole('cell', { name: '600000', exact: true })).toBeVisible()
  await timeline.screenshot({ path: info.outputPath('workspace-resource-timeline.png') })
  present.diagnostics.observations = null
  state.reportJson = JSON.stringify(present)
  await page.reload()
  await expect(page.getByText('没有可用的诊断观测。')).toBeVisible()
  const missing = page.locator('.report-test').filter({ hasText: 'Cobertura' })
  await expect(missing.getByText('缺失', { exact: true }).first()).toBeVisible()
  await expect(missing.getByText(/行覆盖/)).toHaveCount(0)
})

const sourcePath = `${workspacePath}/${id}/source`
const chunkSize = 1024 * 1024
const sourcePlan = {
  planSha256: 'c'.repeat(64),
  contentSha256: 'd'.repeat(64),
  fileCount: 1,
  totalBytes: chunkSize + 64,
}

function sampleZip(fill: number) {
  const name = Buffer.from('src/sample.bin')
  const bytes = Buffer.alloc(sourcePlan.totalBytes, fill)
  const crc = crc32(bytes)
  const local = Buffer.alloc(30)
  local.writeUInt32LE(0x04034b50, 0)
  local.writeUInt16LE(20, 4)
  local.writeUInt32LE(crc, 14)
  local.writeUInt32LE(bytes.length, 18)
  local.writeUInt32LE(bytes.length, 22)
  local.writeUInt16LE(name.length, 26)
  const central = Buffer.alloc(46)
  central.writeUInt32LE(0x02014b50, 0)
  central.writeUInt16LE(20, 4)
  central.writeUInt16LE(20, 6)
  central.writeUInt32LE(crc, 16)
  central.writeUInt32LE(bytes.length, 20)
  central.writeUInt32LE(bytes.length, 24)
  central.writeUInt16LE(name.length, 28)
  const end = Buffer.alloc(22)
  end.writeUInt32LE(0x06054b50, 0)
  end.writeUInt16LE(1, 8)
  end.writeUInt16LE(1, 10)
  end.writeUInt32LE(central.length + name.length, 12)
  end.writeUInt32LE(local.length + name.length + bytes.length, 16)
  return Buffer.concat([local, name, bytes, central, name, end])
}

async function sourceFixture(page: Page) {
  const base = await fixture(page)
  base.allocated = true
  const file = sampleZip(65)
  const archive = {
    format: 'zip',
    archiveBytes: file.length,
    archiveSha256: createHash('sha256').update(file).digest('hex'),
  }
  const state = {
    allowed: true,
    wrongWorkspace: false,
    loseChunkReply: true,
    losePublishReply: true,
    id: '',
    receivedBytes: 0,
    phase: 'Uploading',
    beginCalls: 0,
    publishCalls: 0,
    cancelCalls: 0,
    offsets: [] as number[],
  }
  const prefix = `${api}/${id}/source-imports`
  await page.route(
    (url) => url.pathname === prefix || url.pathname.startsWith(prefix + '/'),
    async (route) => {
      const request = route.request()
      if (!state.allowed) return route.fulfill({ status: 403, json: {} })
      const suffix = new URL(request.url()).pathname.slice(prefix.length)
      if (request.method() === 'GET' && suffix === '/git-repositories')
        return route.fulfill({ json: [] })
      const receipt = () => ({
        workspaceId: state.wrongWorkspace ? runId : id,
        importId: state.id,
        state: state.phase,
        archive,
        receivedBytes: state.receivedBytes,
        plan: ['Uploading', 'Ready'].includes(state.phase) ? null : sourcePlan,
        code: state.phase === 'Canceled' ? 'WORKSPACE_SOURCE_CANCELED' : null,
        expiresAtUtc: new Date(Date.now() + 3600_000).toISOString(),
      })
      if (request.method() === 'GET' && suffix === '/published')
        return state.phase === 'Published'
          ? route.fulfill({ json: receipt() })
          : route.fulfill({ status: 204 })
      if (request.method() === 'GET' && suffix === '') {
        if (!state.id) return route.fulfill({ status: 204 })
        if (state.phase === 'Ready') state.phase = 'Staged'
        else if (state.phase === 'Publishing') state.phase = 'Published'
        else if (state.phase === 'Canceling') state.phase = 'Canceled'
        return route.fulfill({ json: receipt() })
      }
      expect(request.headers()['x-xsrf-token']).toBe('ui-fixture-only')
      if (request.method() === 'PUT' && /^\/[0-9a-f-]{36}$/.test(suffix)) {
        expect(request.postDataJSON()).toEqual(archive)
        state.beginCalls++
        state.id = suffix.slice(1)
        return route.fulfill({ status: 202, json: receipt() })
      }
      const item = `/${state.id}`
      if (request.method() === 'PUT' && suffix.startsWith(item + '/chunks/')) {
        expect(request.headers()['content-type']).toBe('application/octet-stream')
        const offset = Number(suffix.slice((item + '/chunks/').length))
        expect(offset).toBe(state.receivedBytes)
        const body = request.postDataBuffer()
        expect(body).toEqual(file.subarray(offset, offset + chunkSize))
        state.offsets.push(offset)
        state.receivedBytes += body!.length
        if (state.receivedBytes === file.length) state.phase = 'Ready'
        if (state.loseChunkReply) {
          state.loseChunkReply = false
          return route.abort('failed')
        }
        return route.fulfill({ json: receipt() })
      }
      if (request.method() === 'POST' && suffix === item + '/publish') {
        expect(state.phase).toBe('Staged')
        expect(request.postDataJSON()).toEqual({ planSha256: sourcePlan.planSha256 })
        state.publishCalls++
        state.phase = 'Publishing'
        if (state.losePublishReply) {
          state.losePublishReply = false
          return route.abort('failed')
        }
        return route.fulfill({ status: 202, json: receipt() })
      }
      if (request.method() === 'POST' && suffix === item + '/cancel') {
        expect(state.phase).toBe('Staged')
        state.cancelCalls++
        state.phase = 'Canceling'
        return route.fulfill({ status: 202, json: receipt() })
      }
      return route.fulfill({ status: 404, json: {} })
    },
  )
  const input = { name: 'project.zip', mimeType: 'application/zip', buffer: file }
  return { state, input }
}

test('resumes a committed archive chunk after reload and confirms the exact source plan once', async ({
  page,
}, info) => {
  const { state, input } = await sourceFixture(page)
  await page.addInitScript(() => {
    Object.defineProperty(window.crypto, 'randomUUID', { value: undefined })
    Object.defineProperty(window.crypto, 'subtle', { value: undefined })
  })
  await page.goto(`${workspacePath}/${id}/environment`)
  await page.getByRole('link', { name: '源码导入' }).click()
  await expect(page.getByRole('heading', { name: '导入源码', exact: true })).toBeVisible()
  await page.getByLabel('选择归档文件').setInputFiles(input)
  await page.getByRole('button', { name: '开始上传' }).click()
  await expect(page.getByText(/未能确认服务器结果/)).toBeVisible()
  expect(state.offsets).toEqual([0])
  const originalId = state.id
  await page.reload()
  await expect(page.getByText(originalId, { exact: true })).toBeVisible()
  await expect(page.getByText(/已接收 1,048,576 字节/)).toBeVisible()
  const file = page.getByLabel('重新选择原归档')
  await file.setInputFiles({ ...input, buffer: sampleZip(66) })
  await page.getByRole('button', { name: '继续上传' }).click()
  await expect(page.getByText(/所选文件与待续传归档/)).toBeVisible()
  expect(state.offsets).toEqual([0])
  await file.setInputFiles(input)
  await page.getByRole('button', { name: '继续上传' }).click()
  await expect(page.getByText(sourcePlan.planSha256, { exact: true })).toBeVisible()
  expect(state.id).toBe(originalId)
  expect(state.beginCalls).toBe(1)
  expect(state.offsets).toEqual([0, chunkSize])
  const publish = page.getByRole('button', { name: '确认发布源码' })
  await expect(publish).toBeDisabled()
  await page.screenshot({ path: info.outputPath('source-plan-desktop.png') })
  await page.getByText('我已核对暂存计划，确认发布到该空间', { exact: true }).click()
  await expect(page.getByRole('checkbox', { name: /我已核对暂存计划/ })).toBeChecked()
  await publish.click()
  await expect(page.getByText(/服务器状态待确认/)).toBeVisible()
  await expect(publish).toBeDisabled()
  await page.getByRole('button', { name: '刷新导入状态' }).click()
  await expect(page.getByText('已发布', { exact: true })).toBeVisible()
  expect(state.publishCalls).toBe(1)
  await expect(page.getByLabel('选择归档文件')).toHaveCount(0)
})

test('rejects a wrong-scope receipt, clears revoked state and cancels from narrow dark layout', async ({
  page,
}, info) => {
  await page.setViewportSize({ width: 375, height: 820 })
  const { state, input } = await sourceFixture(page)
  state.loseChunkReply = false
  await page.goto(sourcePath)
  await page.getByLabel('选择归档文件').setInputFiles({ ...input, name: 'project.txt' })
  await expect(page.getByText('请选择 ZIP、tar 或 tar.gz 归档。')).toBeVisible()
  expect(state.beginCalls).toBe(0)
  await page.getByLabel('选择归档文件').setInputFiles(input)
  await page.getByRole('button', { name: '开始上传' }).click()
  const refresh = page.getByRole('button', { name: '刷新导入状态' })
  await expect(page.getByText('待确认发布', { exact: true })).toBeVisible()
  await page.locator('.theme-switch .el-switch__core').click({ timeout: 5000 })
  await expect(page.locator('html')).toHaveClass(/\bdark\b/)
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
  await page.screenshot({ path: info.outputPath('source-plan-narrow-dark.png') })
  state.wrongWorkspace = true
  await refresh.click()
  await expect(page.getByText(/导入回执未通过核验/)).toBeVisible()
  await expect(page.getByRole('button', { name: '确认发布源码' })).toBeDisabled()
  state.wrongWorkspace = false
  state.allowed = false
  await refresh.click()
  await expect(page.getByText(/当前账号没有这项开发空间权限/)).toBeVisible()
  await expect(page.getByText(sourcePlan.planSha256, { exact: true })).toHaveCount(0)
  await expect(page.getByRole('button', { name: '确认发布源码' })).toHaveCount(0)
  state.allowed = true
  await refresh.click()
  await page.getByRole('button', { name: '取消导入' }).click()
  await expect(page.getByText('已取消', { exact: true })).toBeVisible()
  expect(state.cancelCalls).toBe(1)
  expect(state.publishCalls).toBe(0)
})

test('rejects duplicate and protected direct files before creating an import', async ({
  page,
}, info) => {
  await page.setViewportSize({ width: 375, height: 820 })
  const { state } = await sourceFixture(page)
  await page.goto(sourcePath)
  const input = page.getByLabel('选择源码文件')
  const entry = (name: string, content: string) => ({
    name,
    mimeType: 'text/plain',
    buffer: Buffer.from(content),
  })
  await input.setInputFiles([entry('main.cjs', 'one'), entry('main.cjs', 'two')])
  const upload = page.getByRole('button', { name: '开始上传' })
  await upload.click()
  await expect(page.getByText(/所选内容含同名文件/)).toBeVisible()
  await input.setInputFiles(entry('.env', 'SYNTHETIC=fixture'))
  await upload.click()
  await expect(page.getByText(/所选内容含受保护的路径/)).toBeVisible()
  await expect(page.getByLabel('选择源码目录')).toBeVisible()
  await page.locator('.theme-switch .el-switch__core').click()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
  await page.screenshot({ path: info.outputPath('source-files-narrow-dark.png') })
  expect(state.beginCalls).toBe(0)
  expect(state.offsets).toEqual([])
})

function retirementView(epoch: number): WorkspaceRetirement {
  return {
    retirementId,
    workspaceId: id,
    archiveId,
    state: 'Running',
    phase: 'AwaitingConfirmation',
    code: null,
    awaitingConfirmation: true,
    authorizationRequired: false,
    cancelRequested: false,
    attentionRequired: false,
    planJson: JSON.stringify({
      archiveId,
      retirementPlanSha256: planDigest,
      expectedEpoch: epoch,
      entryCount: 2,
      totalBytes: 17,
      retainsSource: true,
      reservesBudget: true,
      deletionAuthorized: false,
    }),
    planExpiresAtUtc: '2026-11-11T12:10:00Z',
    confirmedAtUtc: null,
    executionJson: null,
    completedAtUtc: null,
    sourceRetired: false,
    budgetReleased: false,
    retainsHdd: true,
  }
}
for (const width of [320, 1440])
  for (const colorScheme of ['light', 'dark'] as const) {
    test(`workspace retirement recovery ${width} ${colorScheme}: new consent, lost reply and original history`, async ({
      page,
    }, testInfo) => {
      const state = await fixture(page)
      state.registered = state.allocated = true
      state.lifecycleState = 'Retiring'
      state.lifecycleVersion = 2
      state.retirement = {
        ...retirementView(2),
        phase: 'AttentionRequired',
        awaitingConfirmation: false,
        attentionRequired: true,
        executeTaskId: failedRetirementTaskId,
        executionAttempt: 0,
      }
      state.loseRetirementRecoveryReply = true
      await page.setViewportSize({ width, height: 900 })
      await page.emulateMedia({ colorScheme })
      await page.goto(`${workspacePath}/${id}/environment`)
      const card = page.getByRole('region', { name: '开发空间退役', exact: true })
      await expect(card.getByRole('button', { name: '确认接续退役', exact: true })).toBeDisabled()
      await expect(card.getByText(/空间继续隔离并占用预算/)).toBeVisible()
      expect(state.retirementRecoveryRequests).toHaveLength(0)
      await card.locator('label.el-checkbox').click()
      await card.getByRole('button', { name: '确认接续退役', exact: true }).click()
      await card.getByRole('button', { name: '重连原恢复请求', exact: true }).click()
      await expect(card.getByText('正在退役源码和释放配额', { exact: true })).toBeVisible()
      expect(state.retirementRecoveryKeys).toHaveLength(1)
      expect(state.retirementRecoveryRequests).toHaveLength(2)
      await page.reload()
      await expect(card.getByText('正在退役源码和释放配额', { exact: true })).toBeVisible()
      expect(state.retirementRecoveryKeys).toHaveLength(1)
      await card.getByRole('button', { name: '查看执行尝试', exact: true }).click()
      await expect(card.getByLabel('退役执行尝试')).toContainText(failedRetirementTaskId)
      await expect(card.getByLabel('退役执行尝试')).toContainText(recoveredRetirementTaskId)
      await expect(card.getByText(/应用资源预算已释放/)).toHaveCount(0)
      expect(
        await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
      ).toBe(true)
      await page.screenshot({
        path: testInfo.outputPath(`retirement-recovery-${width}-${colorScheme}.png`),
        fullPage: true,
      })
    })
    test(`workspace retirement ${width} ${colorScheme}: independent delete consent, reload and retained history`, async ({
      page,
    }, testInfo) => {
      const state = await fixture(page)
      state.registered = state.allocated = true
      state.lifecycleState = 'Stopped'
      state.lifecycleVersion = 2
      state.archive = {
        ...archiveView(),
        state: 'Succeeded',
        phase: 'Archived',
        awaitingConfirmation: false,
        planJson: JSON.stringify({
          planSha256: planDigest,
          expectedEpoch: 2,
          entryCount: 2,
          totalBytes: 17,
        }),
        captureJson: archiveReceipt(),
        verifyJson: archiveReceipt(),
        completedAtUtc: '2026-11-11T11:00:00Z',
      }
      await page.setViewportSize({ width, height: 900 })
      await page.emulateMedia({ colorScheme })
      await page.goto(`${workspacePath}/${id}/environment`)
      const card = page.getByRole('region', { name: '开发空间退役', exact: true })
      await card.getByRole('button', { name: '核对空间退役计划', exact: true }).click()
      const confirm = card.getByRole('button', { name: '确认删除源码并退役空间', exact: true })
      await expect(confirm).toBeDisabled()
      expect(state.retirementConfirmations).toHaveLength(0)
      await card.locator('label.el-checkbox').click()
      await expect(card.getByRole('checkbox')).toBeChecked()
      await confirm.click()
      await expect(card.getByText('正在退役源码和释放配额', { exact: true })).toBeVisible()
      expect(state.retirementKeys).toHaveLength(1)
      expect(state.retirementConfirmations).toHaveLength(1)
      await page.reload()
      await expect(card.getByText('正在退役源码和释放配额', { exact: true })).toBeVisible()
      expect(state.retirementKeys).toHaveLength(1)
      state.lifecycleState = 'Retired'
      Object.assign(state.retirement!, {
        state: 'Succeeded',
        phase: 'Retired',
        completedAtUtc: '2026-11-11T12:00:00Z',
        budgetReleased: true,
        sourceRetired: true,
        executionJson: JSON.stringify({
          workspaceId: id,
          retirementId,
          retirementPlanSha256: planDigest,
          sourceRemoved: true,
          quotaReleased: true,
          claimReleased: true,
          retainsHdd: true,
        }),
      })
      await card.getByRole('button', { name: '刷新退役状态', exact: true }).click()
      await expect(
        card.getByText(
          '源码和磁盘配额已退役，应用资源预算已释放。HDD 留存、历史记录和报告仍可读取。',
        ),
      ).toBeVisible()
      await expect(page.getByRole('link', { name: '运行记录', exact: true })).toBeVisible()
      await expect(page.getByRole('button', { name: '核对恢复计划', exact: true })).toHaveCount(0)
      await expect(page.getByRole('button', { name: '核验 Runner 存储', exact: true })).toHaveCount(
        0,
      )
      await expect(page.getByText('已释放，原登记：')).toBeVisible()
      expect(
        await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
      ).toBe(true)
      await page.screenshot({
        path: testInfo.outputPath(`retirement-${width}-${colorScheme}.png`),
        fullPage: true,
      })
    })
  }

test('a refreshed workspace version invalidates the checked stop plan', async ({ page }) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  await page.goto(`${workspacePath}/${id}/environment`)
  const card = page.locator('.workspace-lifecycle')
  const prepare = card.getByRole('button', { name: '核对停用计划' })
  const submit = card.getByRole('button', { name: '确认停用空间' })
  await prepare.click()
  await card.locator('label.el-checkbox').click()
  await expect(submit).toBeEnabled()
  state.lifecycleVersion += 2
  await card.getByRole('button', { name: '刷新启停状态' }).click()
  await expect(submit).toHaveCount(0)
  await prepare.click()
  await expect(submit).toBeDisabled()
  expect(state.lifecycleKeys).toHaveLength(0)
})

test('HDD confirmation follows the exact plan and expires across reauthorization', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.lifecycleState = 'Stopped'
  state.lifecycleVersion = 2
  state.archive = archiveView()
  await page.goto(`${workspacePath}/${id}/environment`)
  const card = page.getByRole('region', { name: '开发空间 HDD 归档' })
  const refresh = card.getByRole('button', { name: '刷新归档状态' })
  const confirm = card.getByRole('button', { name: '确认 HDD 归档' })
  const check = card.locator('label.el-checkbox')
  await check.click()
  await expect(confirm).toBeEnabled()
  state.archive.planJson = JSON.stringify({
    planSha256: 'e'.repeat(64),
    entryCount: 3,
    totalBytes: 22,
  })
  await refresh.click()
  await expect(card.getByText('e'.repeat(64), { exact: true })).toBeVisible()
  await expect(confirm).toBeDisabled()
  await check.click()
  state.archive.authorizationRequired = true
  state.archive.code = 'WORKSPACE_ARCHIVE_AUTHORIZATION_REQUIRED'
  await refresh.click()
  await expect(confirm).toHaveCount(0)
  await card.getByRole('button', { name: '重新授权归档' }).click()
  await expect(confirm).toBeDisabled()
  expect(state.archiveConfirmations).toHaveLength(0)
})

test('archive history separates receipts from cancellations and clears denied pages', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.lifecycleState = 'Stopped'
  state.lifecycleVersion = 2
  const archived = {
    ...archiveView(),
    state: 'Succeeded',
    phase: 'Archived',
    awaitingConfirmation: false,
    completedAtUtc: '2026-11-10T16:00:00Z',
    captureJson: archiveReceipt(),
    verifyJson: archiveReceipt(),
  }
  const canceled = {
    ...archived,
    archiveId: runId,
    state: 'Canceled',
    phase: 'Canceled',
    captureJson: null,
    verifyJson: null,
  }
  let denied = false
  await page.route('**/archives/history*', async (route) => {
    if (denied) return route.fulfill({ status: 403, json: { code: 'AUTH_FORBIDDEN' } })
    const cursor = new URL(route.request().url()).searchParams.get('before')
    if (cursor) {
      expect(cursor).toBe(runId)
      return route.fulfill({ json: { items: [archived], nextBefore: null } })
    }
    return route.fulfill({
      json: { items: [{ ...archived, archiveId: id }, canceled], nextBefore: runId },
    })
  })
  await page.setViewportSize({ width: 320, height: 800 })
  await page.goto(`${workspacePath}/${id}/environment`)
  const panel = page.getByRole('region', { name: '归档历史' })
  await panel.getByText('查看归档历史').click()
  await expect(panel.getByText('已取消')).toBeVisible()
  await expect(panel.getByText('回执不一致或缺失')).toBeVisible()
  await expect(panel.locator('details')).toHaveCount(0)
  await panel.getByText('下一页').click()
  await expect(panel.getByText('归档时已校验，128 字节')).toBeVisible()
  const savedRow = panel.getByRole('listitem').filter({ hasText: archived.archiveId })
  await savedRow.getByText('查看归档校验值', { exact: true }).click()
  await expect(savedRow.locator('dd code')).toHaveText([
    'd'.repeat(64),
    'e'.repeat(64),
    'c'.repeat(64),
  ])
  for (const width of [320, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    expect(await panel.evaluate((el) => el.scrollWidth <= el.clientWidth + 1)).toBeTruthy()
  }
  await panel.getByText('上一页').click()
  await expect(panel.getByText('已取消')).toBeVisible()
  denied = true
  await panel.getByText('刷新历史').click()
  await expect(page.getByText(/权限已撤销/)).toBeVisible()
  await expect(panel).toHaveCount(0)
  await expect(page.locator('.workspace-lifecycle')).toHaveCount(0)
  expect(state.archiveConfirmations).toHaveLength(0)
})

for (const phase of ['Active', 'Retired']) {
  test(`read-only archive receipts remain available when workspace is ${phase}`, async ({
    page,
  }) => {
    const state = await fixture(page)
    state.registered = state.allocated = true
    state.lifecycleState = phase
    let reads = 0
    await page.route('**/archives/history*', async (route) => {
      reads++
      expect(route.request().method()).toBe('GET')
      return route.fulfill({
        json: {
          items: [
            {
              ...archiveView(),
              state: 'Succeeded',
              phase: 'Archived',
              awaitingConfirmation: false,
              completedAtUtc: '2026-11-10T16:00:00Z',
              captureJson: archiveReceipt(),
              verifyJson: archiveReceipt(),
            },
          ],
          nextBefore: null,
        },
      })
    })
    await page.setViewportSize({ width: 320, height: 820 })
    await page.goto(`${workspacePath}/${id}/environment`)
    const panel = page.getByRole('region', { name: '归档历史' })
    await expect(page.locator('.workspace-lifecycle')).toBeVisible()
    expect(reads).toBe(0)
    await panel.getByText('查看归档历史').click()
    await panel.getByText('查看归档校验值').click()
    await expect(panel.getByText('查询试恢复进度')).toHaveCount(0)
    for (const letter of ['c', 'd', 'e'])
      await expect(panel.getByText(letter.repeat(64), { exact: true })).toBeVisible()
    await expect(page.getByRole('button', { name: '核对 HDD 归档计划' })).toHaveCount(0)
    expect(await panel.evaluate((el) => el.scrollWidth <= el.clientWidth + 1)).toBeTruthy()
    await panel.getByText('收起归档历史').click()
    await expect(panel.locator('code')).toHaveCount(0)
    expect(reads).toBe(1)
    await page.route('**/archives/history*', (route) => route.fulfill({ status: 404, json: {} }))
    await panel.getByText('查看归档历史').click()
    await expect(page.getByText(/当前账号不可见/)).toBeVisible()
    await expect(panel).toHaveCount(0)
    await expect(page.locator('.workspace-lifecycle')).toHaveCount(0)
    expect(state.archiveKeys).toHaveLength(0)
  })
}

function historicalPipeline(): WorkspacePipeline {
  return {
    pipelineId,
    workspaceId: id,
    state: 'Succeeded',
    cancellationRequested: false,
    createdAtUtc: '2026-11-09T12:59:00Z',
    completedAtUtc: '2026-11-09T13:00:00Z',
    steps: [
      {
        key: 'step-1',
        task: 'test',
        runtime: 'node',
        dependsOn: [],
        state: 'Succeeded',
        skipReason: null,
        runId,
        startedAtUtc: '2026-11-09T12:59:01Z',
        completedAtUtc: '2026-11-09T13:00:00Z',
        exitCode: 0,
      },
    ],
  }
}

for (const [kind, jobId, suffix] of [
  ['run', runId, '/runs/' + runId],
  ['pipeline', pipelineId, '/pipelines/' + pipelineId],
  ['lifecycle', id, '/environment'],
  ['archive', archiveId, '/environment'],
] as const)
  test(`task center opens the original workspace for ${kind}`, async ({ page }) => {
    const state = await fixture(page, true, true)
    state.registered = state.allocated = state.queued = true
    let listReads = 0
    if (kind === 'pipeline') {
      state.pipeline = historicalPipeline()
      await page.route(api + '/' + id + '/pipelines', async (route) => {
        listReads++
        await route.fulfill({ json: [] })
      })
    }
    if (kind === 'archive') state.lifecycleState = 'Stopped'
    const job = {
      id: jobId,
      workspaceId: id,
      jobType: 'development.workspace.' + kind,
      state: 'Running',
      phase: 'Running',
      progressPercent: 40,
      createdAtUtc: '2026-11-09T12:59:00Z',
    }
    await page.route('**/api/v1/jobs**', (route) => {
      const path = new URL(route.request().url()).pathname
      if (path.endsWith('/events')) return route.fulfill({ status: 204 })
      return route.fulfill({ json: path.endsWith('/jobs') ? [job] : job })
    })
    await page.goto('/jobs')
    await page.locator('.el-table__body tr').filter({ hasText: job.jobType }).first().click()
    const panel = page.getByRole('dialog', { name: '任务详情' })
    await panel.locator('a[href^="/development/workspaces/"]').click()
    await expect(page).toHaveURL(new RegExp(workspacePath + '/' + id + suffix + '$'))
    if (kind === 'run')
      await expect(page.locator('code').filter({ hasText: runId }).first()).toBeVisible()
    if (kind === 'pipeline') {
      const editor = page.getByRole('region', { name: '流水线详情' })
      await expect(editor.getByText('退出码 0')).toBeVisible()
      await expect(editor.getByText(pipelineId, { exact: true })).toBeVisible()
      await expect(editor.getByText('step-1', { exact: true })).toBeVisible()
      await expect(editor.locator('time').last()).toHaveAttribute(
        'datetime',
        '2026-11-09T13:00:00Z',
      )
      await expect(editor.getByRole('link', { name: 'node · test' })).toHaveAttribute(
        'href',
        workspacePath + '/' + id + '/runs/' + runId,
      )
      await expect(editor.getByRole('button', { name: '取消流水线' })).toHaveCount(0)
      await expect(page.getByText('执行开发任务')).toHaveCount(0)
      expect(listReads).toBe(0)
      await expect(page.locator('.el-card__body').filter({ has: editor })).toHaveCount(1)
      await editor.getByRole('link', { name: 'node · test' }).click()
      await expect(page.locator('code').filter({ hasText: runId }).first()).toBeVisible()
      await expect(editor).toHaveCount(0)
    }
    if (kind === 'lifecycle') await expect(page.locator('.workspace-lifecycle')).toBeVisible()
    if (kind === 'archive')
      await expect(page.getByRole('region', { name: '归档历史' })).toBeVisible()
    expect(state.queueKeys).toHaveLength(0)
    expect(state.pipelineKeys).toHaveLength(0)
  })

test('pipeline detail opens from the list, cancels only that pipeline and survives reload', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.pipeline = { ...historicalPipeline(), state: 'Running', completedAtUtc: null }
  await page.goto(workspacePath + '/' + id + '/runs')
  await page
    .getByRole('region', { name: '开发流水线' })
    .getByRole('link', { name: '查看详情' })
    .click()
  const detail = page.getByRole('region', { name: '流水线详情' })
  await detail.getByRole('button', { name: '取消流水线' }).click()
  await expect(detail.getByText('已取消', { exact: true })).toBeVisible()
  await page.reload()
  await expect(detail.getByText('已取消', { exact: true })).toBeVisible()
  await expect(detail.getByRole('button', { name: '取消流水线' })).toHaveCount(0)
  expect(state.pipelineKeys).toHaveLength(0)
})

test('pipeline detail rejects mismatched history and removes missing records', async ({ page }) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.pipeline = historicalPipeline()
  await page.goto(workspacePath + '/' + id + '/pipelines/' + pipelineId)
  const detail = page.getByRole('region', { name: '流水线详情' })
  await expect(detail.getByText('退出码 0')).toBeVisible()
  for (const change of [{ workspaceId: runId }, { pipelineId: runId }, null]) {
    state.pipeline = change ? { ...historicalPipeline(), ...change } : null
    await detail.getByRole('button', { name: '刷新流水线' }).click()
    await expect(detail).toContainText(change ? '流水线与当前页面不匹配' : '找不到这条流水线')
    await expect(detail.getByText('退出码 0')).toHaveCount(0)
    await expect(detail.getByRole('button', { name: '取消流水线' })).toHaveCount(0)
  }
})

test('pipeline detail clears steps after access is revoked', async ({ page }) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.pipeline = historicalPipeline()
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto(workspacePath + '/' + id + '/pipelines/' + pipelineId)
  const detail = page.getByRole('region', { name: '流水线详情' })
  await expect(detail.getByText('退出码 0')).toBeVisible()
  expect(await detail.evaluate((node) => node.scrollWidth <= node.clientWidth + 1)).toBe(true)
  await page.route(api + '/' + id + '/pipelines/' + pipelineId, (route) =>
    route.fulfill({ status: 403, json: {} }),
  )
  await detail.getByRole('button', { name: '刷新流水线' }).click()
  await expect(page.getByText('当前账号没有这项开发空间权限，或权限已撤销。')).toBeVisible()
  await expect(detail).toHaveCount(0)
  await expect(page.getByText('退出码 0')).toHaveCount(0)
})

test('lifecycle history pages by last operation and clears mismatched or revoked records', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  await page.setViewportSize({ width: 320, height: 840 })
  const rows = Array.from({ length: 11 }, (_, index) => ({
    operationId: runId.slice(0, -2) + String(index + 10),
    action: index % 2 ? 'stop' : 'resume',
    state: 'Succeeded',
    createdAtUtc: '2026-12-22T08:00:00Z',
    completedAtUtc: '2026-12-22T08:00:01Z',
  }))
  let mode = 'ok'
  const queries: string[] = []
  await page.route('**/lifecycle/history*', (route) => {
    const url = new URL(route.request().url())
    queries.push(url.search)
    if (mode === 'revoked') return route.fulfill({ status: 403, json: {} })
    if (mode === 'hidden') return route.fulfill({ status: 404, json: {} })
    const first = !url.searchParams.has('before')
    return route.fulfill({
      json: {
        workspaceId: mode === 'wrong' ? runId : id,
        items: first ? rows.slice(0, 10) : rows.slice(10),
        nextBefore: first ? rows[9]!.operationId : null,
      },
    })
  })
  await page.goto(`${workspacePath}/${id}/environment`)
  const card = page.getByRole('region', { name: '启停记录' })
  await card.getByText('查看启停记录').click()
  await expect(card.getByRole('listitem')).toHaveCount(10)
  await expect(card.getByRole('listitem').first()).toContainText('恢复 · 已完成')
  await card.getByText('下一页').click()
  await expect(card.getByRole('listitem')).toHaveCount(1)
  await expect(card.getByText(rows[10]!.operationId)).toBeVisible()
  expect(queries).toEqual(['?take=10', '?take=10&before=' + rows[9]!.operationId])
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  await card.getByText('上一页').click()
  await expect(card.getByRole('listitem')).toHaveCount(10)
  mode = 'wrong'
  await card.getByText('刷新记录').click()
  await expect(card.getByRole('alert')).toBeVisible()
  await expect(card.getByRole('listitem')).toHaveCount(0)
  await card.getByText('收起启停记录').click()
  for (const failure of ['revoked', 'hidden']) {
    mode = 'ok'
    await card.getByText('查看启停记录').click()
    await expect(card.getByRole('listitem')).toHaveCount(10)
    let release!: () => void
    const held = new Promise<void>((resolve) => (release = resolve))
    const detailPath = api + '/' + id
    await page.route(
      detailPath,
      async (route) => {
        await held
        await route.fallback()
      },
      { times: 1 },
    )
    const refreshing = page.waitForRequest(detailPath)
    await page.getByRole('button', { name: '刷新状态', exact: true }).click()
    const pending = await refreshing
    const canceled = page.waitForEvent('requestfailed', (request) => request === pending)
    try {
      mode = failure
      await card.getByText('下一页').click()
      await expect(
        page.getByText(failure === 'revoked' ? /权限已撤销/ : /当前账号不可见/),
      ).toBeVisible()
    } finally {
      release()
    }
    await canceled
    await expect(card).toHaveCount(0)
    await expect(page.getByRole('navigation', { name: '开发空间详情' })).toHaveCount(0)
    await page.getByRole('button', { name: '重新加载', exact: true }).click()
  }
  await page.route(api + '/' + id, (route) => route.fulfill({ status: 404, json: {} }))
  await page.getByRole('button', { name: '刷新状态', exact: true }).click()
  await expect(page.getByText(/当前账号不可见/)).toBeVisible()
  await expect(card).toHaveCount(0)
  await page.unroute(api + '/' + id)
  await page.getByRole('button', { name: '重新加载', exact: true }).click()
  await page.route('**/lifecycle/plan*', (route) => route.fulfill({ status: 403, json: {} }))
  await page.getByRole('button', { name: '核对停用计划', exact: true }).click()
  await expect(page.getByText(/权限已撤销/)).toBeVisible()
  await expect(card).toHaveCount(0)
  expect(state.lifecycleKeys).toEqual([])
})

test('restore lookup binds replies to verified archives and clears progress on denial', async ({
  page,
}) => {
  const state = await fixture(page)
  state.registered = state.allocated = true
  state.lifecycleState = 'Stopped'
  state.lifecycleVersion = 2
  const archived = {
    ...archiveView(),
    state: 'Succeeded',
    phase: 'Archived',
    awaitingConfirmation: false,
    completedAtUtc: '2026-11-10T16:00:00Z',
    captureJson: archiveReceipt(),
    verifyJson: archiveReceipt(),
  }
  await page.route('**/archives/history*', (route) =>
    route.fulfill({ json: { items: [archived], nextBefore: null } }),
  )
  let reads = 0
  let release!: () => void
  const pending = new Promise<void>((resolve) => {
    release = resolve
  })
  await page.route('**/restores/observe*', async (route) => {
    const request = route.request()
    expect(request.method()).toBe('POST')
    expect(new URL(request.url()).pathname).toBe(
      api + '/' + id + '/archives/' + archiveId + '/restores/observe',
    )
    expect(new URL(request.url()).search).toBe('')
    expect(request.headers()['x-xsrf-token']).toBe('ui-fixture-only')
    expect(request.postDataJSON()).toEqual({ taskId: runId, requestSha256: digest })
    reads++
    if (reads === 5) await pending
    if (reads === 6) return route.fulfill({ status: 403, json: { code: 'AUTH_FORBIDDEN' } })
    return route.fulfill({
      json: {
        taskId: reads === 1 ? pipelineId : runId,
        archiveId: reads === 2 ? id : archiveId,
        status: reads === 3 ? 'Unknown' : 'Interrupted',
      },
    })
  })
  await page.setViewportSize({ width: 320, height: 800 })
  await page.goto(workspacePath + '/' + id + '/environment')
  const panel = page.getByRole('region', { name: '归档历史' })
  await panel.getByText('查看归档历史').click()
  await panel.getByText('查询试恢复进度').click()
  const form = panel.getByRole('form', { name: '试恢复进度' })
  const task = form.getByLabel('试恢复任务编号')
  const hash = form.getByLabel('试恢复请求摘要')
  const submit = form.getByRole('button', { name: '查询进度' })
  await task.fill(archiveId)
  await hash.fill(digest)
  await expect(submit).toBeDisabled()
  await task.fill(runId)
  await hash.fill('z'.repeat(64))
  await expect(submit).toBeDisabled()
  expect(reads).toBe(0)
  await hash.fill(digest)
  for (let i = 1; i <= 3; i++) {
    await submit.click()
    await expect.poll(() => reads).toBe(i)
    await expect(form.getByRole('alert')).toContainText('无法确认')
    await expect(form.getByRole('status')).toHaveCount(0)
  }
  await submit.click()
  await expect(form.getByRole('status')).toHaveText('恢复中断')
  expect(await panel.evaluate((el) => el.scrollWidth <= el.clientWidth + 1)).toBe(true)
  await hash.fill('')
  await expect(form.getByRole('status')).toHaveCount(0)
  await panel.getByText('收起试恢复查询').click()
  await panel.getByText('查询试恢复进度').click()
  await expect(task).toHaveValue('')
  await task.fill(runId)
  await hash.fill(digest)
  await submit.click()
  await expect.poll(() => reads).toBe(5)
  const canceled = page.waitForEvent('requestfailed', (request) =>
    request.url().endsWith('/restores/observe'),
  )
  try {
    await panel.getByText('收起试恢复查询').click()
  } finally {
    release()
  }
  await canceled
  await panel.getByText('查询试恢复进度').click()
  await expect(form.getByRole('status')).toHaveCount(0)
  await expect(hash).toHaveValue('')
  await task.fill(runId)
  await hash.fill(digest)
  await submit.click()
  await expect(page.getByText(/权限已撤销/)).toBeVisible()
  await expect(panel).toHaveCount(0)
  expect(reads).toBe(6)
})

for (const width of [320, 1440])
  test(
    'restore task controls ' +
      width +
      ' require consent and bind actions to the verified receipt and version',
    async ({ page }) => {
      const state = await fixture(page)
      state.registered = state.allocated = true
      state.lifecycleState = 'Stopped'
      state.lifecycleVersion = 2
      const archived = {
        ...archiveView(),
        state: 'Succeeded',
        phase: 'Archived',
        awaitingConfirmation: false,
        completedAtUtc: '2026-11-10T16:00:00Z',
        captureJson: archiveReceipt(),
        verifyJson: archiveReceipt(),
      }
      await page.route('**/archives/history*', (route) =>
        route.fulfill({ json: { items: [archived], nextBefore: null } }),
      )
      let record: Record<string, unknown> | null = null
      const keys: string[] = [],
        changes: string[] = []
      const base = api + '/' + id + '/archives/' + archiveId + '/restores'
      const view = (phase: string, version: number, authorizationRequired = false) => ({
        archiveId,
        taskId: runId,
        phase,
        version,
        authorizationRequired,
        requestSha256: phase === 'Submit' ? null : digest,
        finishedAtUtc: phase === 'Released' ? '2026-12-02T12:00:00Z' : null,
        errorCode: null,
      })
      let denied = false
      await page.route('**/restores**', async (route) => {
        const req = route.request()
        const url = new URL(req.url())
        expect(url.search).toBe('')
        if (req.method() === 'GET') {
          expect(url.pathname).toBe(base)
          if (denied) return route.fulfill({ status: 403, json: { code: 'AUTH_FORBIDDEN' } })
          return record ? route.fulfill({ json: record }) : route.fulfill({ status: 204 })
        }
        expect(req.method()).toBe('POST')
        expect(req.headers()['x-xsrf-token']).toBe('ui-fixture-only')
        if (url.pathname === base) {
          expect(req.postDataJSON()).toEqual({
            expectedEpoch: 2,
            receiptSha256: 'c'.repeat(64),
            confirmed: true,
          })
          keys.push(req.headers()['idempotency-key'] ?? '')
          if (keys.length === 1) return route.abort('failed')
          record = view('Submit', 0)
        } else {
          expect(url.pathname).toBe(base + '/' + runId + '/control')
          const action = req.postDataJSON().action
          expect(req.postDataJSON()).toEqual({
            action,
            expectedVersion: record?.version,
            requestSha256: record?.requestSha256,
            confirmed: true,
          })
          changes.push(action)
          if (changes.length === 1)
            return route.fulfill({ status: 409, json: { code: 'WORKSPACE_RESTORE_STATE_CHANGED' } })
          record = view(
            action === 'recover'
              ? 'Recover'
              : action === 'authorize'
                ? 'Run'
                : action === 'cancel'
                  ? 'Cancel'
                  : 'Cleanup',
            Number(record?.version) + 1,
          )
        }
        return route.fulfill({ status: 202, json: record })
      })
      await page.setViewportSize({ width, height: 800 })
      await page.goto(workspacePath + '/' + id + '/environment')
      const history = page.getByRole('region', { name: '归档历史' })
      await history.getByText('查看归档历史').click()
      const panel = history.getByRole('region', { name: '试恢复任务' })
      const click = (name: string) => panel.getByRole('button', { name, exact: true }).click()
      const confirm = async (name: string) => {
        await click(name)
        await click('确认' + name)
      }
      await click('管理试恢复')
      await click('开始试恢复')
      expect(keys).toHaveLength(0)
      await click('返回')
      await confirm('开始试恢复')
      await expect(panel.getByRole('alert')).toBeVisible()
      await click('刷新任务')
      await confirm('开始试恢复')
      await expect(panel.getByText('等待提交')).toBeVisible()
      expect(keys[0]).toMatch(/^[a-f0-9-]{36}$/)
      expect(keys[1]).toBe(keys[0])
      record = view('Run', 3, true)
      await click('刷新任务')
      await confirm('重新授权')
      await expect(panel.getByText(/状态已变化/)).toBeVisible()
      await expect(panel.getByText('确认重新授权')).toHaveCount(0)
      record = view('Run', 4, true)
      await click('刷新任务')
      await confirm('重新授权')
      await expect(panel.getByText('正在试恢复')).toBeVisible()
      record = view('Interrupted', 6)
      await click('刷新任务')
      await confirm(width === 320 ? '继续试恢复' : '取消试恢复')
      await expect(panel.getByText(width === 320 ? '正在继续恢复' : '正在取消')).toBeVisible()
      if (width === 320) {
        record = view('Succeeded', 9)
        await click('刷新任务')
        await confirm('清理试恢复副本')
        await expect(panel.getByText('正在清理副本')).toBeVisible()
      }
      expect(changes).toEqual([
        'authorize',
        'authorize',
        ...(width === 320 ? ['recover', 'cleanup'] : ['cancel']),
      ])
      record = view('Released', 11)
      await click('刷新任务')
      await expect(panel.getByText('已释放配额')).toBeVisible()
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
        width,
      )
      record = { ...view('Interrupted', 12), archiveId: id }
      await click('刷新任务')
      await expect(panel.getByRole('alert')).toBeVisible()
      await expect(panel.getByText('取消试恢复')).toHaveCount(0)
      denied = true
      await click('刷新任务')
      await expect(panel).toHaveCount(0)
    },
  )
