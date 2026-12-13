import type { ComparedMetric, MetricChange } from '../api/types'
import { formatCount, formatMs, formatPercent } from '../components/format'

export const comparedMetricLabel: Record<ComparedMetric, string> = {
  P50Ms: 'p50 latency',
  P95Ms: 'p95 latency',
  P99Ms: 'p99 latency',
  RequestsPerSecond: 'Requests/s (avg)',
  ErrorRatePercent: 'Error rate',
}

export function formatMetricValue(metric: ComparedMetric, value: number): string {
  if (metric === 'RequestsPerSecond') return formatCount(value)
  if (metric === 'ErrorRatePercent') return formatPercent(value)
  return formatMs(value)
}

/** "+15 %", "−20 %", "±0 %"; "new" when the baseline was 0 and now it isn't, "—" when both are 0. */
export function formatChange(change: MetricChange): string {
  if (change.changePercent === null) return change.current === 0 ? '—' : 'new'
  if (change.changePercent === 0) return '±0 %'
  const sign = change.changePercent > 0 ? '+' : '−'
  return `${sign}${formatCount(Math.abs(change.changePercent))} %`
}

/** How a change reads: worse/better beyond the 10 % rule (ADR-039), or within noise. */
export function changeTone(change: MetricChange): 'worse' | 'better' | 'same' {
  if (change.regression) return 'worse'
  if (change.improvement) return 'better'
  return 'same'
}
