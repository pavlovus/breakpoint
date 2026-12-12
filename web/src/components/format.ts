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

/** "4.2 ms", "480 ms", "1.94 s" — latencies arrive in ms with 1 decimal. */
export function formatMs(ms: number): string {
  if (ms >= 999.5) return `${(ms / 1000).toFixed(2)} s`
  return ms < 10 ? `${ms.toFixed(1)} ms` : `${Math.round(ms)} ms`
}

/** "12 345" style grouping in the reader's locale. */
export const formatCount = (value: number) => value.toLocaleString(undefined, { maximumFractionDigits: 1 })

export const formatPercent = (value: number) => `${value.toLocaleString(undefined, { maximumFractionDigits: value < 10 ? 2 : 1 })} %`
