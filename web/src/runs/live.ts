import type { RunPoint } from '../api/types'

/**
 * Merges points into a series by second (ADR-036): sorted, one point per second, a newer copy of a second
 * replaces the older one. The live stream and the REST history overlap around the moment a page joins, and
 * a reconnect may resend; merging makes both harmless and the order of arrival irrelevant.
 */
export function mergePoints(existing: readonly RunPoint[], incoming: readonly RunPoint[]): RunPoint[] {
  if (incoming.length === 0) return [...existing]
  const last = existing.at(-1)
  const next = incoming[0]
  // The common live case: exactly one later second. Avoid rebuilding a 600-point map every second.
  if (incoming.length === 1 && next !== undefined && (last === undefined || next.second > last.second)) {
    return [...existing, next]
  }
  const bySecond = new Map<number, RunPoint>()
  for (const point of existing) bySecond.set(point.second, point)
  for (const point of incoming) bySecond.set(point.second, point)
  return [...bySecond.values()].sort((a, b) => a.second - b.second)
}
