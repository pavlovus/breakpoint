import type { Run, RunStatus } from '../api/types'

const TERMINAL: ReadonlySet<RunStatus> = new Set(['Completed', 'Failed', 'Cancelled', 'TimedOut'])

export const isTerminal = (status: RunStatus) => TERMINAL.has(status)

export const isActive = (status: RunStatus) => !TERMINAL.has(status)

/**
 * Seconds the run has been (or was) sending load: from start to end, or to `now` while it runs. Null before
 * an agent started it. Never negative (clock skew between browser and server).
 */
export function elapsedSeconds(run: Pick<Run, 'startedAt' | 'endedAt'>, now: number): number | null {
  if (run.startedAt === null) return null
  const end = run.endedAt === null ? now : Date.parse(run.endedAt)
  return Math.max(0, Math.floor((end - Date.parse(run.startedAt)) / 1000))
}

/** The one line under the status badge that says why a run ended the way it did. */
export function endReason(run: Pick<Run, 'status' | 'failureReason' | 'error'>): string | null {
  switch (run.status) {
    case 'Failed':
      if (run.failureReason === 'AgentLost') return 'The load agent stopped reporting during the run.'
      if (run.failureReason === 'AgentDidNotStart') return 'No load agent started the run.'
      return run.error ?? 'The load agent reported a failure.'
    case 'TimedOut':
      return run.error ?? 'The run took too long.'
    case 'Cancelled':
      return 'The run was stopped before its planned end.'
    default:
      return null
  }
}
