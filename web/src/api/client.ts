/** RFC 9457 problem details as the API sends them (validation errors keyed by field path). */
export interface ProblemDetails {
  title?: string
  status?: number
  detail?: string
  errors?: Record<string, string[]>
}

/** Error for any non-2xx answer from the API; `status` lets callers react to 401/404/409. */
export class ApiError extends Error {
  readonly status: number
  readonly problem: ProblemDetails

  constructor(status: number, problem: ProblemDetails, fallback: string) {
    super(problem.title ?? fallback)
    this.name = 'ApiError'
    this.status = status
    this.problem = problem
  }
}

const SAFE_METHODS = new Set(['GET', 'HEAD', 'OPTIONS'])
const ANTIFORGERY_COOKIE = 'XSRF-TOKEN'

function readCookie(name: string): string | undefined {
  const prefix = `${name}=`
  const entry = document.cookie.split('; ').find((c) => c.startsWith(prefix))
  return entry === undefined ? undefined : decodeURIComponent(entry.slice(prefix.length))
}

/** The API issues the token as a readable cookie; it is re-issued after login and logout. */
async function antiforgeryToken(refresh: boolean): Promise<string | undefined> {
  if (refresh || readCookie(ANTIFORGERY_COOKIE) === undefined) {
    await fetch('/api/auth/antiforgery', { credentials: 'same-origin' })
  }
  return readCookie(ANTIFORGERY_COOKIE)
}

async function toApiError(response: Response, label: string): Promise<ApiError> {
  let problem: ProblemDetails = {}
  if (response.headers.get('Content-Type')?.includes('json')) {
    try {
      problem = (await response.json()) as ProblemDetails
    } catch {
      // Not JSON after all: keep the generic message.
    }
  }
  return new ApiError(response.status, problem, `${label} failed with ${response.status}`)
}

/**
 * Same-origin JSON fetch. The auth cookie travels automatically (same origin, SameSite=Strict); unsafe
 * methods also carry the antiforgery header (double-submit, FR-01 AC3). A rejected token (e.g. after
 * the session changed in another tab) is refreshed once and the request retried.
 */
export async function apiFetch<T>(path: string, init: RequestInit = {}, retried = false): Promise<T> {
  const method = (init.method ?? 'GET').toUpperCase()
  const headers = new Headers(init.headers)
  headers.set('Accept', 'application/json')
  if (init.body !== undefined && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json')
  }
  if (!SAFE_METHODS.has(method)) {
    const token = await antiforgeryToken(retried)
    if (token !== undefined) {
      headers.set('X-XSRF-TOKEN', token)
    }
  }

  const response = await fetch(path, { ...init, method, headers, credentials: 'same-origin' })
  if (!response.ok) {
    const error = await toApiError(response, `${method} ${path}`)
    if (!retried && response.status === 400 && /antiforgery/i.test(error.problem.title ?? '')) {
      return apiFetch<T>(path, init, true)
    }
    throw error
  }
  // An answer without a body (204, or 202 "accepted"); a proxy may drop the Content-Length: 0 that would announce it.
  const text = await response.text()
  return (text === '' ? undefined : JSON.parse(text)) as T
}

export const postJson = <T>(path: string, body?: unknown) =>
  apiFetch<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) })

export const putJson = <T>(path: string, body: unknown) => apiFetch<T>(path, { method: 'PUT', body: JSON.stringify(body) })

export const deleteJson = (path: string) => apiFetch<void>(path, { method: 'DELETE' })
