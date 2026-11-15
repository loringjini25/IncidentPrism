export type Session = {
  signedIn: boolean
  canSignIn: boolean
  displayName: string | null
  canReadRegistry: boolean
  isAdmin: boolean
  csrfToken: string | null
  apiDocumentationAvailable: boolean
}

export type Application = { applicationId: number; slug: string; displayName: string; archivedUtc: string | null }
export type Environment = { environmentId: number; code: string; displayName: string }
export type Scope = Environment & { applicationEnvironmentId: number }
export type ApplicationDetails = { application: Application; scopes: Scope[] }
export type User = { userId: number; displayName: string }
export type Grant = User & { roleId: number }

export class ApiError extends Error {
  constructor(readonly status: number, message: string) {
    super(message)
  }
}

export async function request<T>(path: string, options: RequestInit = {}): Promise<T> {
  const headers = new Headers(options.headers)
  headers.set('Accept', 'application/json')
  if (options.body) headers.set('Content-Type', 'application/json')
  const response = await fetch(path, { ...options, headers, credentials: 'same-origin', cache: 'no-store' })
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    const messages: Record<number, string> = {
      400: 'Check the form values and try again.',
      401: 'Your session ended. Sign in again.',
      403: 'You do not have access to this operation.',
      404: 'This resource is unavailable or you no longer have access.',
      409: 'This change conflicts with the current registry state.',
    }
    throw new ApiError(response.status, problem?.detail ?? messages[response.status] ?? 'The API could not complete the request.')
  }
  return (response.status === 204 ? undefined : await response.json()) as T
}

export function change<T>(session: Session, path: string, method: string, body?: object) {
  if (!session.csrfToken) throw new ApiError(401, 'Your session ended. Sign in again.')
  return request<T>(path, {
    method, body: body ? JSON.stringify(body) : undefined,
    headers: { 'X-CSRF-TOKEN': session.csrfToken },
  })
}

export function errorMessage(error: unknown) {
  return error instanceof ApiError ? error.message : 'The API is unavailable. Try again.'
}
