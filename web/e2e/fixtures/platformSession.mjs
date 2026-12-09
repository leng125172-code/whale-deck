// Explicit synthetic BFF responses for legacy UI fixtures. Never imported by the application.
// Authorization/session-expiry tests keep their own identities and rejection responses.
export function platformSessionResponse(path) {
  const key = path.split('/api/v1/')[1]?.split('?')[0] ?? path.replace(/^\//, '').split('?')[0]
  if (key === 'auth/me')
    return {
      subject: 'preview-user',
      name: 'Preview User',
      groups: ['preview-administrators'],
      isAdministrator: true,
      permissionExpiresAtUtc: new Date(Date.now() + 7_200_000).toISOString(),
    }
  if (key === 'auth/csrf') return { headerName: 'X-CSRF-TOKEN', token: 'synthetic-platform-csrf' }
  return undefined
}
