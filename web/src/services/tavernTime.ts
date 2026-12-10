export interface TavernMacroTime {
  now: string
  timeZoneId: string
  locale: string
}

// Send presentation preferences only. The operation clock comes from the server.
export function browserTavernTime() {
  let timeZoneId = 'UTC'
  try {
    timeZoneId = Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
  } catch {
    // A browser without timezone discovery can still use the server's UTC mode.
  }
  return {
    timeZoneId,
    locale: typeof navigator === 'undefined' ? 'en' : navigator.language || 'en',
  }
}
