import type { ApplicationConfiguration } from '@/services/contracts'

export interface SiteExampleForm {
  hostPort: number
  capacity: number | null
  cpus: number
  memoryMb: number
}

export function invalidExampleSettings(form: SiteExampleForm, editing = false) {
  return (
    !Number.isInteger(form.hostPort) ||
    form.hostPort < 1024 ||
    form.hostPort > 65535 ||
    [8080, 8081, 18080, 18081].includes(form.hostPort) ||
    (form.capacity == null
      ? !editing
      : !Number.isInteger(form.capacity) || form.capacity < 1 || form.capacity > 999999) ||
    !Number.isInteger(form.cpus * 4) ||
    form.cpus < 0.25 ||
    form.cpus > 4 ||
    !Number.isInteger(form.memoryMb) ||
    form.memoryMb < 128 ||
    form.memoryMb > 4096
  )
}

export function examplePatch(
  source: ApplicationConfiguration,
  form: SiteExampleForm,
  apply: boolean,
) {
  const app = source.services[0]
  if (!app || app.name !== 'app' || source.services.length !== 1 || !source.siteExample)
    throw new Error('示例配置已变化，请重新读取。')
  if (invalidExampleSettings(form, true)) throw new Error('请检查本机端口、每箱件数和资源上限。')
  const patch: Record<string, unknown> = {}
  if (form.hostPort !== source.siteExample.hostPort)
    patch.ports = [`127.0.0.1:${form.hostPort}:8080/tcp`]
  if (form.cpus !== app.cpus) patch.cpus = form.cpus
  if (form.memoryMb !== app.memoryMb) patch.memoryMb = form.memoryMb
  const services = Object.keys(patch).length ? { app: patch } : {}
  const environment =
    form.capacity == null ? undefined : { set: { BOX_CAPACITY: String(form.capacity) } }
  return { services, environment, apply }
}
