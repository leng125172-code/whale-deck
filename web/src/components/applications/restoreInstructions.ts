import type { BackupRecord } from '@/services/contracts'

export function restoreInstructions(record: BackupRecord, resourceId: string, now: number) {
  if (
    record.instanceResourceId !== resourceId ||
    !/^application:[a-z0-9][a-z0-9-]{0,62}$/.test(resourceId) ||
    record.status !== 'Succeeded' ||
    record.errorCode ||
    !record.verifiedAtUtc ||
    !Number.isFinite(Date.parse(record.verifiedAtUtc)) ||
    (record.expiresAtUtc != null && !(Date.parse(record.expiresAtUtc) > now)) ||
    record.checksumAlgorithm !== 'SHA256' ||
    typeof record.checksum !== 'string' ||
    !/^[a-f0-9]{64}$/.test(record.checksum) ||
    typeof record.jobId !== 'string' ||
    !/^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(record.jobId)
  )
    return null

  const slug = resourceId.slice('application:'.length)
  const id = record.jobId.replace(/-/g, '')
  if (record.relativePath !== `${slug}/${id}.tar.gz`) return null
  const tool = 'python3 -IB /usr/local/libexec/whaledeck-restore-isolated.py'
  const identity = `${slug} ${id} ${record.checksum}`
  const bundle = '"${bundle:?请先指定导出包路径}"'
  return {
    archive: `${id}.tar.gz`,
    metadata: `${id}.json`,
    importCommand: `${tool} --import-bundle ${bundle} ${identity}`,
    directCommand: `${tool} --from-bundle ${bundle} ${identity}`,
    command: `${tool} "\${folder:?请先指定备份副本目录}" ${identity}`,
  }
}
