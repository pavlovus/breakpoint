import type { LoadModel, LoadStage } from '../api/types'

export interface ProfilePoint {
  /** Seconds since the run started. */
  t: number
  /** Virtual users, or new users per second in the open model. */
  load: number
}

/**
 * Corner points of the load profile: each stage ramps linearly from the previous level (0 at the start)
 * to its target (FR-04 AC1), so a line through these points is exactly what the agent will run.
 */
export function loadProfilePoints(stages: readonly LoadStage[], model: LoadModel): ProfilePoint[] {
  const points: ProfilePoint[] = [{ t: 0, load: 0 }]
  let t = 0
  for (const stage of stages) {
    const duration = Number.isFinite(stage.durationSeconds) ? Math.max(0, stage.durationSeconds) : 0
    t += duration
    points.push({ t, load: target(stage, model) })
  }
  return points
}

export function totalDurationSeconds(stages: readonly LoadStage[]): number {
  return stages.reduce((sum, s) => sum + (Number.isFinite(s.durationSeconds) ? Math.max(0, s.durationSeconds) : 0), 0)
}

export function peakTarget(stages: readonly LoadStage[], model: LoadModel): number {
  return stages.reduce((peak, s) => Math.max(peak, target(s, model)), 0)
}

function target(stage: LoadStage, model: LoadModel): number {
  const value = model === 'Open' ? stage.targetArrivalsPerSecond : stage.targetVirtualUsers
  return Number.isFinite(value) ? Math.max(0, value) : 0
}

/** "up to 60 virtual users", "up to 40 new users/s": how a run's planned load is written everywhere. */
export function peakLoad(run: { peakVirtualUsers: number; peakArrivalsPerSecond: number | null }): string {
  return run.peakArrivalsPerSecond === null ? `up to ${run.peakVirtualUsers} virtual users` : `up to ${run.peakArrivalsPerSecond} new users/s`
}

/** "3 min 30 s" */
export function formatDuration(seconds: number): string {
  const minutes = Math.floor(seconds / 60)
  const rest = seconds % 60
  if (minutes === 0) return `${rest} s`
  return rest === 0 ? `${minutes} min` : `${minutes} min ${rest} s`
}
