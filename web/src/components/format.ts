import { ApiError } from '../api/client'

/** The sentence to show for a failed request: the API's problem title, or a generic fallback. */
export function errorMessage(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 404) return 'Not found. It may have been deleted, or it belongs to someone else.'
    if (error.status >= 500) return 'Something went wrong on our side. Try again in a minute.'
    return error.problem.title ?? error.message
  }
  return 'Breakpoint is not reachable right now. Check your connection and try again.'
}

export const formatDateTime = (iso: string | null) =>
  iso === null ? '—' : new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })
