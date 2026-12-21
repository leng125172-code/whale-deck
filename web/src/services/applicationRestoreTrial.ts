import type { BackupRecord, Job } from './contracts'
import { formatBytes } from './displayUnits'

export const trialType = 'applications.rehearse-restore'
const invalid = '无法核对试恢复结果，请重新校验备份。'
const uuid = /^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/
function bounded(value: unknown, low: number, high: number) {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= low && value <= high
}

export function trialReport(job: Job, source?: { resourceId: string; record?: BackupRecord }) {
  if (job.jobType !== trialType) return ''
  switch (job.state) {
    case 'Waiting':
    case 'Queued':
      return '试恢复排队中'
    case 'Running':
      return '试恢复执行中'
    case 'CancelRequested':
      return '正在取消试恢复'
    case 'Canceled':
      return '试恢复已取消'
    case 'Failed':
      if (job.errorCode === 'RESTORE_TRIAL_HOST_RECORD_MISSING')
        return '主机上找不到这次试恢复的记录，无法确认结果。请检查临时文件后再试。'
      if (job.errorCode === 'AGENT_OPERATION_INTERRUPTED')
        return '主机管理服务重启，试恢复已中断。请检查临时文件后再试。'
      if (job.errorCode === 'RESTORE_TRIAL_SOURCE_UNAVAILABLE')
        return '备份已过期或记录有变动，请刷新备份列表。'
      return '试恢复失败，请查看任务错误码。'
    case 'Succeeded':
      break
    default:
      return '试恢复状态待确认'
  }
  if (!job.resultJson || job.resultJson.length > 1024) return invalid
  try {
    const data = JSON.parse(job.resultJson)
    if (
      !data ||
      Object.keys(data).length !== 10 ||
      typeof data.recordId !== 'string' ||
      !uuid.test(data.recordId) ||
      typeof data.backupId !== 'string' ||
      !/^[a-f0-9]{32}$/.test(data.backupId) ||
      typeof data.checksum !== 'string' ||
      !/^[a-f0-9]{64}$/.test(data.checksum) ||
      !bounded(data.archiveBytes, 1, 107374182400) ||
      !bounded(data.files, 3, 200000) ||
      !bounded(data.bytes, 1, 107374182400) ||
      !bounded(data.namedVolumes, 0, 1024) ||
      data.temporaryFilesRemoved !== true ||
      data.applicationStarted !== false ||
      data.liveDataReplaced !== false
    )
      return invalid
    const record = source?.record
    if (
      source &&
      (!record ||
        record.instanceResourceId !== source.resourceId ||
        data.recordId !== record.id ||
        data.backupId !== record.jobId.replace(/-/g, '') ||
        data.checksum !== record.checksum ||
        data.archiveBytes !== record.sizeBytes)
    )
      return invalid
    return `试恢复完成，共 ${data.files} 个文件，${formatBytes(data.bytes)}，含 ${data.namedVolumes} 个数据卷。临时文件已删除。`
  } catch {
    return invalid
  }
}
