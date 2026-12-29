import type { RunPoint, ScenarioThresholds } from '../api/types'
import { formatMs, formatPercent } from '../components/format'

/** The last second at a glance while load runs: the same four numbers the charts plot, large. */
export function LiveNumbers({ point, thresholds }: { point: RunPoint; thresholds: ScenarioThresholds | null }) {
  // Red only when the scenario's own limit is crossed, so the colour means "over the threshold", not "big number".
  const p95Limit = thresholds?.p95LatencyMs ?? null
  const errorLimit = thresholds?.maxErrorRatePercent ?? null
  const items = [
    { label: 'Virtual users', value: String(point.activeVirtualUsers) },
    { label: 'Requests/s', value: String(point.requests) },
    { label: 'p95 this second', value: formatMs(point.p95Ms), bad: p95Limit !== null && point.p95Ms > p95Limit },
    { label: 'Errors this second', value: formatPercent(point.errorRatePercent), bad: errorLimit !== null && point.errorRatePercent > errorLimit },
  ]
  return (
    <dl className="grid grid-cols-2 gap-px overflow-hidden rounded-xl border border-rule bg-rule-soft md:grid-cols-4">
      {items.map((i) => (
        <div key={i.label} className="bg-surface px-5 py-4">
          <dt className="text-xs text-muted">{i.label}</dt>
          <dd className={`mt-1 text-[1.75rem] leading-none font-semibold tracking-tight tabular-nums transition-colors duration-300 font-stretch-semi-expanded ${i.bad ? 'text-fail' : 'text-ink'}`}>{i.value}</dd>
        </div>
      ))}
    </dl>
  )
}
