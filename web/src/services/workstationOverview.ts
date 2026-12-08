import { ApiError, apiRequest } from '@/services/apiClient'
import {
  formatBytes,
  formatByteRate,
  formatDuration as formatSeconds,
  formatQuantity,
} from '@/services/displayUnits'
import type {
  MetricSeriesSnapshot,
  MetricValue,
  OverviewResponse,
  PortalItem,
} from '@/services/contracts'
import {
  RollingTelemetryHistory,
  TELEMETRY_INTERVAL_MS,
  sumAlignedTelemetry,
  weightedAlignedLatency,
} from '@/services/rollingTelemetry'

export type ResourceKey = 'agents' | 'websites' | 'databases' | 'containers'
export type ContainerState = 'available' | 'running' | 'stopped' | 'restarting'
export type TelemetryWindow = 'live' | '1h' | '24h' | '7d'
export type DiskMeasure = 'throughput' | 'iops' | 'latency'
export const telemetryWindowLabels: Record<TelemetryWindow, string> = {
  live: '实时 · 6 分钟',
  '1h': '1 小时',
  '24h': '24 小时',
  '7d': '7 天',
}

export interface ResourceSummary {
  key: ResourceKey
  label: string
  value: number
  unit: string
  detail: string
}

export interface UsageMetric {
  key: 'cpu' | 'memory' | 'disk'
  label: string
  percentage: number | null
  value: string
  detail: string
  status: 'live' | 'stale' | 'offline' | 'missing' | 'stopped' | 'warmup' | 'unavailable'
  trend: Array<number | null>
  average: number | null
  peak: number | null
}

const usageKinds = {
  cpu: 'cpu.utilization',
  memory: 'memory.utilization',
  disk: 'disk.utilization',
} as const
const usageKindSet = new Set<string>(Object.values(usageKinds))

export function createOverviewUsageHistory() {
  return new RollingTelemetryHistory(usageKindSet)
}

export interface TelemetryStat {
  label: string
  value: string
  tone: 'primary' | 'success' | 'warning' | 'info'
  sampleBucketUtc?: string
}

export interface TelemetrySeries {
  name: string
  color: string
  values: Array<number | null>
}

export interface TelemetryFilter {
  value: string
  label: string
  stats: TelemetryStat[]
  series: TelemetrySeries[]
  weights?: Array<Array<number | null>>
}

type TelemetryPoint = MetricSeriesSnapshot['points'][number]
interface CardSample {
  index: number
  point: TelemetryPoint | null
}
interface DeviceTelemetryFilter extends TelemetryFilter {
  cardSamples: [CardSample, CardSample]
}

function metricValue(point: TelemetryPoint | null | undefined): number | null {
  return point?.quality.toLowerCase() === 'good' &&
    point.value !== null &&
    Number.isFinite(point.value) &&
    point.value >= 0
    ? point.value
    : null
}

/** Only synthetic trailing gaps may be skipped, never a newer explicit unavailable sample. */
function selectCardSample(points: TelemetryPoint[], window: TelemetryWindow): CardSample {
  let index = points.length - 1
  if (window === 'live') {
    while (index >= 0 && points[index]!.quality.toLowerCase() === 'missing') index--
    if (index >= 0) {
      const age =
        Date.parse(points[points.length - 1]!.sampledAtUtc) -
        Date.parse(points[index]!.sampledAtUtc)
      if (!Number.isFinite(age) || age < 0 || age > 2 * TELEMETRY_INTERVAL_MS) index = -1
    }
  }
  return { index, point: points[index] ?? null }
}

export interface TelemetryDataset {
  unit: string
  labels: string[]
  filters: TelemetryFilter[]
}

export interface SystemInformation {
  label: string
  value: string
  hint?: string
}

export interface RecommendedApplication {
  id: string
  name: string
  version: string
  description: string
  category: string
  icon: 'gateway' | 'database' | 'cache' | 'ai' | 'runtime' | 'developer'
  state: ContainerState
  installedVersion?: string
}

export interface WorkstationOverviewSnapshot {
  scope: 'Public' | 'Administrator'
  sampledAtUtc: string
  platformStatus: string
  catalogIsStale: boolean
  portals: PortalItem[]
  resources: ResourceSummary[]
  healthMessage: string
  healthDetail: string
  agentAvailable: boolean
  usage: UsageMetric[]
  network: TelemetryDataset
  diskIo: TelemetryDataset
  telemetryWindow: TelemetryWindow
  telemetryResolutionSeconds: number
  telemetryError: string
  system: SystemInformation[]
  applications: RecommendedApplication[]
}

const emptyTelemetry = (unit = 'MiB/s'): TelemetryDataset => ({
  unit,
  labels: [],
  filters: [{ value: 'none', label: '暂无设备采样', stats: [], series: [] }],
})

export function createEmptyWorkstationOverview(): WorkstationOverviewSnapshot {
  return {
    scope: 'Public',
    sampledAtUtc: '',
    platformStatus: 'Connecting',
    catalogIsStale: false,
    portals: [],
    resources: [],
    healthMessage: '等待工作站数据',
    healthDetail: '正在连接 Agent 与指标服务',
    agentAvailable: false,
    usage: [],
    network: emptyTelemetry(),
    diskIo: emptyTelemetry(),
    telemetryWindow: 'live',
    telemetryResolutionSeconds: 6,
    telemetryError: '',
    system: [],
    applications: [],
  }
}

export async function fetchWorkstationOverview(
  rollingHistory = new RollingTelemetryHistory(),
  signal?: AbortSignal,
  options: {
    window?: TelemetryWindow
    diskMeasure?: DiskMeasure
    usageHistory?: RollingTelemetryHistory
  } = {},
): Promise<WorkstationOverviewSnapshot> {
  const response = await apiRequest<OverviewResponse>('overview', { signal })
  const usageHistory = options.usageHistory ?? createOverviewUsageHistory()
  if (response.scope === 'Public') {
    rollingHistory.clear()
    usageHistory.clear()
    return {
      ...createEmptyWorkstationOverview(),
      scope: 'Public',
      sampledAtUtc: response.sampledAtUtc,
      platformStatus: response.platformStatus,
      portals: response.portals,
      healthMessage: '平台在线',
      healthDetail: '当前账号可访问个人门户与已发布入口',
    }
  }

  const window = options.window ?? 'live'
  let history: MetricSeriesSnapshot[] = []
  let telemetryError = ''
  try {
    const liveUsageKinds =
      window === 'live' ? Array.from(usageKindSet, (kind) => `&kinds=${kind}`).join('') : ''
    history = await apiRequest<MetricSeriesSnapshot[]>(
      'metrics?kinds=network.receive&kinds=network.send&kinds=disk.read&kinds=disk.write&kinds=disk.read.iops&kinds=disk.write.iops&kinds=disk.read.latency&kinds=disk.write.latency&take=60&window=' +
        window +
        liveUsageKinds,
      { signal },
    )
  } catch (reason) {
    if (signal?.aborted || (reason instanceof ApiError && [401, 403].includes(reason.status))) {
      rollingHistory.clear()
      usageHistory.clear()
      throw reason
    }
    telemetryError =
      window === 'live'
        ? '历史采样暂不可用，保留当前实时采样。'
        : '历史查询失败，请稍后重试；主机当前状态仍可查看。'
  }
  signal?.throwIfAborted()
  const usageSeries = usageHistory.update(
    window === 'live' ? history : [],
    response.metrics ?? [],
    response.sampledAtUtc,
  )
  if (window === 'live')
    history = rollingHistory.update(history, response.metrics ?? [], response.sampledAtUtc)

  const resources = response.resources ?? []
  const containers = resources.filter((item) => item.type === 'Container')
  const running = containers.filter((item) => item.state.toLowerCase() === 'running').length
  const metricValues = response.metrics ?? []
  const applications = (response.applications ?? []).slice(0, 6).map((app, index) => ({
    id: app.id,
    name: app.name,
    version: app.version,
    description: app.description,
    category: '容器应用',
    icon: (['gateway', 'database', 'cache', 'ai', 'runtime', 'developer'] as const)[index % 6]!,
    state: applicationState(app.installed, app.state),
    installedVersion: app.installed ? app.version : undefined,
  }))

  return {
    scope: 'Administrator',
    sampledAtUtc: response.sampledAtUtc,
    platformStatus: response.platformStatus,
    catalogIsStale: response.catalogIsStale,
    portals: response.portals,
    resources: [
      {
        key: 'agents',
        label: '智能体',
        value: response.agent?.available ? 1 : 0,
        unit: '个',
        detail: response.agent?.status || '不可用',
      },
      {
        key: 'websites',
        label: '网站',
        value: response.portals.length,
        unit: '个',
        detail: '个人与公共门户入口',
      },
      {
        key: 'databases',
        label: '数据库',
        value: containers.filter((item) => item.name.startsWith('database-platform-')).length,
        unit: '个',
        detail: '仅容器网络可访问',
      },
      {
        key: 'containers',
        label: '容器',
        value: containers.length,
        unit: '个',
        detail: `${running} 运行 · ${containers.length - running} 未运行`,
      },
    ],
    healthMessage:
      response.agent?.available && response.agent.dockerAvailable ? '主机资源正常' : '管理服务降级',
    healthDetail: `Agent ${response.agent?.status || '不可用'} · 采样 ${formatSampleTime(response.sampledAtUtc)}`,
    agentAvailable: response.agent?.available ?? false,
    usage: makeUsageMetrics(response, usageSeries),
    network: makeTelemetry('network', history, metricValues, 'throughput', window),
    diskIo: makeTelemetry(
      'disk',
      history,
      metricValues,
      options.diskMeasure ?? 'throughput',
      window,
    ),
    telemetryWindow: window,
    telemetryResolutionSeconds:
      history[0]?.resolutionSeconds ??
      ({ live: 6, '1h': 30, '24h': 300, '7d': 3600 } as const)[window],
    telemetryError,
    system: response.host
      ? [
          { label: '主机名称', value: response.host.hostName },
          { label: '发行版本', value: response.host.distribution },
          { label: '内核版本', value: response.host.kernelVersion },
          { label: '系统类型', value: `Linux · ${response.host.architecture}` },
          ...response.host.addresses.map((item) => ({
            label: `主机地址 · ${item.interfaceName}`,
            value: item.address,
            hint: '当前活动网卡',
          })),
          { label: '启动时间', value: new Date(response.host.bootTimeUtc).toLocaleString() },
          { label: '运行时间', value: formatDuration(response.host.uptime) },
        ]
      : [],
    applications,
  }
}

function applicationState(installed: boolean, state: string | null): ContainerState {
  if (!installed) return 'available'
  const normalized = state?.toLowerCase()
  if (normalized === 'stopped' || normalized === 'exited') return 'stopped'
  if (normalized === 'restarting') return 'restarting'
  return 'running'
}

function makeUsageMetrics(
  response: OverviewResponse,
  history: MetricSeriesSnapshot[],
): UsageMetric[] {
  const definitions = [
    { key: 'cpu', label: 'CPU 使用率', detail: '每 6 秒采样' },
    {
      key: 'memory',
      label: '内存使用率',
      detail: response.host
        ? `${formatBytes(response.host.totalMemoryBytes)} 总内存`
        : '无主机数据',
    },
    { key: 'disk', label: '硬盘使用率', detail: '最高占用文件系统' },
  ] as const
  const observedAt = Date.parse(response.sampledAtUtc)
  const offline = !response.agent?.available
  return definitions.map(({ key, label, detail }) => {
    const kind = usageKinds[key]
    const current = (response.metrics ?? []).filter((item) => item.kind === kind)
    const usable = current.filter(
      (item) =>
        item.unit === 'percent' &&
        Number.isFinite(Date.parse(item.sampledAtUtc)) &&
        Number.isFinite(item.value) &&
        item.value >= 0 &&
        item.value <= 100 &&
        ['Good', 'Idle'].includes(item.quality),
    )
    const choose = (samples: MetricValue[]) =>
      key === 'disk'
        ? samples.reduce<MetricValue | undefined>(
            (highest, item) => (!highest || item.value > highest.value ? item : highest),
            undefined,
          )
        : samples[0]
    const live = choose(
      usable.filter((item) => {
        const age = observedAt - Date.parse(item.sampledAtUtc)
        return age >= -TELEMETRY_INTERVAL_MS && age <= 2 * TELEMETRY_INTERVAL_MS
      }),
    )
    const sample = live ?? choose(usable)
    const deviceId = sample?.deviceId ?? (key === 'disk' ? null : 'host')
    const trend =
      history
        .find(
          (series) =>
            series.kind === kind && series.deviceId === deviceId && series.unit === 'percent',
        )
        ?.points.map((point) => {
          const value = metricValue(point)
          return value !== null && value <= 100 ? value : null
        }) ?? []
    const values = trend.filter((value): value is number => value !== null)
    const percentage = offline ? null : (live?.value ?? null)
    return {
      key,
      label,
      percentage,
      value: formatQuantity(percentage, '%', 1, '暂无采样'),
      detail: key === 'disk' && deviceId ? `${detail} · ${deviceId}` : detail,
      status: offline
        ? 'offline'
        : live
          ? 'live'
          : sample || (current.length === 0 && values.length)
            ? 'stale'
            : 'missing',
      trend,
      average: values.length
        ? values.reduce((total, value) => total + value, 0) / values.length
        : null,
      peak: values.length ? Math.max(...values) : null,
    }
  })
}

export function makeTelemetry(
  mode: 'network' | 'disk',
  history: MetricSeriesSnapshot[],
  current: OverviewResponse['metrics'],
  measure: DiskMeasure = 'throughput',
  window: TelemetryWindow = 'live',
): TelemetryDataset {
  const suffix = measure === 'throughput' ? '' : '.' + measure
  const firstKind = mode === 'network' ? 'network.receive' : 'disk.read' + suffix
  const secondKind = mode === 'network' ? 'network.send' : 'disk.write' + suffix
  const devices = [
    ...new Set(
      history
        .filter((series) => series.kind === firstKind || series.kind === secondKind)
        .map((series) => series.deviceId),
    ),
  ]
    .filter((device) => mode === 'disk' || isHostNetworkDevice(device))
    .sort()
  if (devices.length === 0)
    return emptyTelemetry(measure === 'throughput' ? 'MiB/s' : measure === 'iops' ? 'IOPS' : 'ms')

  const source = history.find((series) => series.kind === firstKind) ?? history[0]
  const labels =
    source?.points.map((point) =>
      new Date(point.sampledAtUtc).toLocaleTimeString([], {
        hour: '2-digit',
        minute: '2-digit',
        second: '2-digit',
      }),
    ) ?? []
  const deviceFilters = devices.map((device) =>
    telemetryFilter(mode, device, history, current ?? [], firstKind, secondKind, measure, window),
  )
  return {
    unit: measure === 'throughput' ? 'MiB/s' : measure === 'iops' ? 'IOPS' : 'ms',
    labels,
    filters: [aggregateTelemetry(mode, deviceFilters, measure, window), ...deviceFilters],
  }
}

function telemetryFilter(
  mode: 'network' | 'disk',
  device: string,
  history: MetricSeriesSnapshot[],
  current: NonNullable<OverviewResponse['metrics']>,
  firstKind: string,
  secondKind: string,
  measure: DiskMeasure,
  window: TelemetryWindow,
): DeviceTelemetryFilter {
  const first =
    history.find((item) => item.kind === firstKind && item.deviceId === device)?.points ?? []
  const second =
    history.find((item) => item.kind === secondKind && item.deviceId === device)?.points ?? []
  const firstSample = selectCardSample(first, window)
  const secondSample = selectCardSample(second, window)
  const firstValue = metricValue(firstSample.point)
  const secondValue = metricValue(secondSample.point)
  const total = (kind: string) =>
    current.find((item) => item.kind === kind && item.deviceId === device)?.value ?? null
  const stats: TelemetryStat[] =
    mode === 'network'
      ? [
          {
            label: window === 'live' ? '当前下行' : '末端下行均值',
            value: formatRate(firstValue),
            tone: 'success',
            sampleBucketUtc: firstSample.point?.sampledAtUtc,
          },
          {
            label: window === 'live' ? '当前上行' : '末端上行均值',
            value: formatRate(secondValue),
            tone: 'primary',
            sampleBucketUtc: secondSample.point?.sampledAtUtc,
          },
          { label: '累计接收', value: formatBytes(total('network.receive.total')), tone: 'info' },
          { label: '累计发送', value: formatBytes(total('network.send.total')), tone: 'warning' },
        ]
      : [
          {
            label: window === 'live' ? '读取' : '末端读取均值',
            value: formatTelemetryValue(firstValue, measure, firstSample.point?.quality === 'Idle'),
            tone: 'success',
            sampleBucketUtc: firstSample.point?.sampledAtUtc,
          },
          {
            label: window === 'live' ? '写入' : '末端写入均值',
            value: formatTelemetryValue(
              secondValue,
              measure,
              secondSample.point?.quality === 'Idle',
            ),
            tone: 'warning',
            sampleBucketUtc: secondSample.point?.sampledAtUtc,
          },
          { label: '时间窗口', value: telemetryWindowLabels[window], tone: 'info' },
        ]
  return {
    value: device,
    label: device,
    stats,
    cardSamples: [firstSample, secondSample],
    weights:
      measure === 'latency'
        ? [first, second].map((points, direction) => {
            const rates = history.find(
              (item) =>
                item.kind === (direction === 0 ? 'disk.read.iops' : 'disk.write.iops') &&
                item.deviceId === device,
            )?.points
            const ratesByTime = new Map(rates?.map((point) => [point.sampledAtUtc, point]))
            return points.map((point) =>
              window !== 'live' && Object.prototype.hasOwnProperty.call(point, 'aggregationWeight')
                ? (point.aggregationWeight ?? null)
                : metricValue(ratesByTime.get(point.sampledAtUtc)),
            )
          })
        : undefined,
    series: [
      {
        name: mode === 'network' ? '下行' : '读取',
        color: '#409eff',
        values: first.map((point) =>
          metricValue(point) === null
            ? null
            : measure === 'throughput'
              ? metricValue(point)! / 1024 / 1024
              : metricValue(point),
        ),
      },
      {
        name: mode === 'network' ? '上行' : '写入',
        color: mode === 'network' ? '#67c23a' : '#e6a23c',
        values: second.map((point) =>
          metricValue(point) === null
            ? null
            : measure === 'throughput'
              ? metricValue(point)! / 1024 / 1024
              : metricValue(point),
        ),
      },
    ],
  }
}

function aggregateTelemetry(
  mode: 'network' | 'disk',
  filters: DeviceTelemetryFilter[],
  measure: DiskMeasure,
  window: TelemetryWindow,
): TelemetryFilter {
  const sumSeries = (seriesIndex: number) =>
    measure === 'latency'
      ? weightedAlignedLatency(
          filters.map((item) => item.series[seriesIndex]?.values ?? []),
          filters.map((item) => item.weights?.[seriesIndex] ?? []),
        )
      : sumAlignedTelemetry(filters.map((item) => item.series[seriesIndex]?.values ?? []))
  const first = sumSeries(0)
  const second = sumSeries(1)
  function aggregateCard(direction: 0 | 1, values: Array<number | null>) {
    const samples = filters.map((item) => item.cardSamples[direction])
    const index = samples[0]?.index ?? -1
    const sameSlot =
      index >= 0 &&
      samples.every(
        (item) =>
          item.index === index && item.point?.sampledAtUtc === samples[0]?.point?.sampledAtUtc,
      )
    return {
      value: sameSlot ? (values[index] ?? null) : null,
      idle: sameSlot && samples.every((item) => item.point?.quality === 'Idle'),
      time: sameSlot ? samples[0]?.point?.sampledAtUtc : undefined,
    }
  }
  const firstCard = aggregateCard(0, first)
  const secondCard = aggregateCard(1, second)
  return {
    value: 'all',
    label: mode === 'network' ? '全部网卡' : '全部磁盘',
    stats: [
      {
        label:
          window !== 'live'
            ? mode === 'network'
              ? '末端下行均值'
              : '末端读取均值'
            : mode === 'network'
              ? '当前下行'
              : '读取',
        value: formatTelemetryValue(
          firstCard.value === null
            ? null
            : firstCard.value * (measure === 'throughput' ? 1024 * 1024 : 1),
          measure,
          measure === 'latency' && firstCard.idle,
        ),
        tone: 'success',
        sampleBucketUtc: firstCard.time,
      },
      {
        label:
          window !== 'live'
            ? mode === 'network'
              ? '末端上行均值'
              : '末端写入均值'
            : mode === 'network'
              ? '当前上行'
              : '写入',
        value: formatTelemetryValue(
          secondCard.value === null
            ? null
            : secondCard.value * (measure === 'throughput' ? 1024 * 1024 : 1),
          measure,
          measure === 'latency' && secondCard.idle,
        ),
        tone: mode === 'network' ? 'primary' : 'warning',
        sampleBucketUtc: secondCard.time,
      },
      {
        label: '设备 / 窗口',
        value: `${filters.length} · ${telemetryWindowLabels[window]}`,
        tone: 'info',
      },
    ],
    series: [
      { name: mode === 'network' ? '下行' : '读取', color: '#409eff', values: first },
      {
        name: mode === 'network' ? '上行' : '写入',
        color: mode === 'network' ? '#67c23a' : '#e6a23c',
        values: second,
      },
    ],
  }
}

function formatSampleTime(value: string) {
  return value ? new Date(value).toLocaleTimeString() : '未知'
}

function formatRate(bytesPerSecond: number | null) {
  return formatByteRate(bytesPerSecond, '暂无采样')
}

export function formatTelemetryValue(value: number | null, measure: DiskMeasure, idle = false) {
  if (measure === 'throughput') return formatRate(value)
  if (value === null) return idle ? '无 I/O' : '暂无有效采样'
  return formatQuantity(
    value,
    measure === 'iops' ? '次/s' : 'ms',
    measure === 'iops' ? 1 : 2,
    '暂无有效采样',
  )
}

function formatDuration(value: string) {
  const match = /^(?:(\d+)\.)?(\d{2}):(\d{2}):(\d{2})(?:\.\d+)?$/.exec(value)
  if (!match) return '未知'
  const days = Number(match[1] ?? 0)
  const hours = Number(match[2])
  const minutes = Number(match[3])
  return formatSeconds(days * 86400 + hours * 3600 + minutes * 60 + Number(match[4]))
}

function isHostNetworkDevice(name: string) {
  return !/^(lo|veth|docker|br-|virbr|cni|flannel|tun|tap)/.test(name)
}
