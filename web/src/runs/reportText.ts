import type { RunReport, RunStatus } from '../api/types'
import { formatCount, formatMs, formatPercent } from '../components/format'

/** The words of a report, shared by the page and its Markdown export so that both always say the same. */

type Check = RunReport['summary']['checks'][number]
type Metric = Check['metric']

export const verdictTitle = {
  Passed: 'Passed: the thresholds held',
  Failed: 'Failed: thresholds were breached',
  Inconclusive: 'Inconclusive',
} as const

export const metricLabel = { P95LatencyMs: 'p95 latency', P99LatencyMs: 'p99 latency', ErrorRatePercent: 'Error rate' } as const

export const formatMetric = (metric: Metric, value: number) => (metric === 'ErrorRatePercent' ? formatPercent(value) : formatMs(value))

export const measured = (check: Check) => (check.noData ? 'no requests' : formatMetric(check.metric, check.measured))

/** Stands before the limit: "within 500 ms", "over 500 ms", "limit 500 ms". */
export const checkResult = (check: Check) => (check.passed ? 'within' : check.noData ? 'limit' : 'over')

export function inconclusiveReason(status: RunStatus, agentSaturated: boolean): string {
  if (agentSaturated) return 'The load agent ran out of CPU during the run, so these numbers are unreliable.'
  return status === 'Completed'
    ? 'No requests completed, so there is nothing to judge.'
    : 'Only a run that completes as planned gets a pass or fail; the numbers below cover what did run.'
}

export function methodNote(summary: RunReport['summary']): string {
  const notes = [
    'The capacity point is an estimate based on 10-second windows (two missed windows in a row count as a breach).',
    summary.loadModel === 'Open'
      ? 'Load model: new users arrive at a planned rate, whatever the target does (open model); when all virtual users were busy, latency includes the wait for a free one.'
      : 'Load model: a fixed number of virtual users, each waiting for its answer before the next request (closed model); when the target slows down, they send less, so latency under a fixed arrival rate would be higher (coordinated omission).',
  ]
  if (summary.overall.bodyTooLarge > 0) {
    notes.push(`${formatCount(summary.overall.bodyTooLarge)} responses were larger than 1 MB and were timed up to that size.`)
  }
  return notes.join(' ')
}
