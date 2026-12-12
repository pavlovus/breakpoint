import type { LoadStage } from '../api/types'

export interface ProfilePoint {
  /** Seconds since the run started. */
  t: number
  vus: number
}

/**
 * Corner points of the load profile: each stage ramps linearly from the previous level (0 at the start)
 * to its target (FR-04 AC1), so a line through these points is exactly what the agent will run.
 */
export function loadProfilePoints(stages: readonly LoadStage[]): ProfilePoint[] {
  const points: ProfilePoint[] = [{ t: 0, vus: 0 }]
  let t = 0
  for (const stage of stages) {
    const duration = Number.isFinite(stage.durationSeconds) ? Math.max(0, stage.durationSeconds) : 0
    const vus = Number.isFinite(stage.targetVirtualUsers) ? Math.max(0, stage.targetVirtualUsers) : 0
    t += duration
    points.push({ t, vus })
  }
  return points
}

export function totalDurationSeconds(stages: readonly LoadStage[]): number {
  return stages.reduce((sum, s) => sum + (Number.isFinite(s.durationSeconds) ? Math.max(0, s.durationSeconds) : 0), 0)
}

export function peakVirtualUsers(stages: readonly LoadStage[]): number {
  return stages.reduce((peak, s) => Math.max(peak, Number.isFinite(s.targetVirtualUsers) ? s.targetVirtualUsers : 0), 0)
}

/** "3 min 30 s" */
export function formatDuration(seconds: number): string {
  const minutes = Math.floor(seconds / 60)
  const rest = seconds % 60
  if (minutes === 0) return `${rest} s`
  return rest === 0 ? `${minutes} min` : `${minutes} min ${rest} s`
}
