const states: Record<string, { label: string; type: 'success' | 'info' | 'warning' | 'danger' }> = {
  running: { label: '已启动', type: 'success' },
  stopped: { label: '已停止', type: 'info' },
  exited: { label: '已停止', type: 'info' },
  missing: { label: '尚未创建', type: 'info' },
  partial: { label: '部分运行', type: 'warning' },
  restarting: { label: '自动重启，未就绪', type: 'warning' },
  degraded: { label: '异常', type: 'danger' },
}

export function applicationState(state: string) {
  const key = state.toLowerCase()
  return Object.prototype.hasOwnProperty.call(states, key)
    ? states[key]!
    : { label: '状态待确认', type: 'warning' as const }
}
