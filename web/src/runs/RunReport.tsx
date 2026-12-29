import type { CSSProperties, ReactNode } from 'react'
import type { RunReport, RunStatus } from '../api/types'
import { formatCount, formatMs, formatPercent } from '../components/format'
import { CheckIcon, CrossIcon, DashIcon } from '../components/icons'
import { table } from '../components/table'
import { QueryState } from '../components/ui'

const verdictTone = {
  Passed: { text: 'text-pass', disc: 'bg-pass text-white', bar: 'bg-pass', icon: <CheckIcon width={20} height={20} strokeWidth={2.2} /> },
  Failed: { text: 'text-fail', disc: 'bg-fail text-white', bar: 'bg-fail', icon: <CrossIcon width={20} height={20} strokeWidth={2.2} /> },
  Inconclusive: { text: 'text-warn', disc: 'bg-warn text-white', bar: 'bg-warn', icon: <DashIcon width={20} height={20} strokeWidth={2.4} /> },
} as const

const verdictTitle = {
  Passed: 'Passed: the thresholds held',
  Failed: 'Failed: thresholds were breached',
  Inconclusive: 'Inconclusive',
} as const

type ThresholdCheck = RunReport['summary']['checks'][number]

// Literal class names, so Tailwind sees them: as many columns as there are thresholds.
const checkColumns: Record<number, string> = { 1: 'sm:grid-cols-1', 2: 'sm:grid-cols-2', 3: 'sm:grid-cols-3' }

const metricLabel = { P95LatencyMs: 'p95 latency', P99LatencyMs: 'p99 latency', ErrorRatePercent: 'Error rate' } as const

/**
 * FR-08: the report of an ended run, shared by the owner's run page and the public shared view (F-15).
 * `charts` sit right under the headline numbers: the picture of the run comes before the tables that detail it.
 */
export function ReportSection({ status, report, error, isPending, charts }: { status: RunStatus; report: RunReport | undefined; error: unknown; isPending: boolean; charts?: ReactNode }) {
  if (isPending || error) return <QueryState isPending={isPending} error={error} />
  if (!report) return null
  const { summary } = report
  const verdict = report.verdict ?? 'Inconclusive'
  const tone = verdictTone[verdict]

  return (
    <section className="space-y-5" aria-label="Report">
      {/* §12.2: the first thing on the page is one sentence a manager understands. The one orchestrated reveal of the
          app: the verdict rises in, then each threshold's bar fills to where the run landed against its limit. */}
      <div className="relative animate-rise overflow-hidden rounded-2xl border border-rule bg-surface">
        <span aria-hidden className={`absolute inset-x-0 top-0 h-1 origin-left animate-fill ${tone.bar}`} />
        <div className="flex gap-4 px-6 pt-7 pb-6 sm:gap-5 sm:px-7">
          <span aria-hidden className={`grid h-10 w-10 shrink-0 animate-pop place-items-center rounded-full [animation-delay:200ms] ${tone.disc}`}>{tone.icon}</span>
          <div className="min-w-0">
            <h2 className={`text-[15px] font-semibold ${tone.text}`}>{verdictTitle[verdict]}</h2>
            <p className="mt-1.5 max-w-[60ch] text-[1.3rem] leading-snug font-medium tracking-[-0.01em] text-pretty text-ink sm:text-[1.45rem]">{summary.sentence}</p>
            {verdict === 'Inconclusive' ? (
              <p className="mt-3 max-w-[70ch] text-sm text-ink-soft">
                {report.agentSaturated
                  ? 'The load agent ran out of CPU during the run, so these numbers are unreliable.'
                  : status === 'Completed'
                    ? 'No requests completed, so there is nothing to judge.'
                    : 'Only a run that completes as planned gets a pass or fail; the numbers below cover what did run.'}
              </p>
            ) : null}
          </div>
        </div>

        {summary.checks.length > 0 ? (
          <ul className={`grid border-t border-rule-soft ${checkColumns[summary.checks.length] ?? 'sm:grid-cols-3'}`} aria-label="Thresholds">
            {summary.checks.map((c, i) => <CheckItem key={c.metric} check={c} index={i} />)}
          </ul>
        ) : null}
      </div>

      <dl className="grid grid-cols-2 gap-px overflow-hidden rounded-xl border border-rule bg-rule-soft sm:grid-cols-4">
        <Stat label="Requests" value={formatCount(summary.overall.requests)} />
        <Stat label="Requests/s (avg / max)" value={`${formatCount(summary.overall.averageRequestsPerSecond)} / ${formatCount(summary.overall.maxRequestsPerSecond)}`} />
        <Stat label={summary.loadModel === 'Open' ? 'Peak users in progress' : 'Peak virtual users'} value={formatCount(summary.overall.peakVirtualUsers)} />
        <Stat label="Errors" value={`${formatCount(summary.overall.errors)} (${formatPercent(summary.overall.errorRatePercent)})`} />
        <Stat label="p50" value={formatMs(summary.overall.p50Ms)} />
        <Stat label="p95" value={formatMs(summary.overall.p95Ms)} emphasis />
        <Stat label="p99" value={formatMs(summary.overall.p99Ms)} />
        <Stat label="Slowest" value={formatMs(summary.overall.maxMs)} />
      </dl>

      {charts}

      <StepsTable report={report} />
      <ErrorsTable report={report} />

      <p className="max-w-[95ch] text-xs leading-relaxed text-muted">
        The capacity point is an estimate based on 10-second windows (two missed windows in a row count as a breach).
        {summary.loadModel === 'Open'
          ? 'Load model: new users arrive at a planned rate, whatever the target does (open model); when all virtual users were busy, latency includes the wait for a free one.'
          : 'Load model: a fixed number of virtual users, each waiting for its answer before the next request (closed model); when the target slows down, they send less, so latency under a fixed arrival rate would be higher (coordinated omission).'}
        {summary.overall.bodyTooLarge > 0 ? ` ${formatCount(summary.overall.bodyTooLarge)} responses were larger than 1 MB and were timed up to that size.` : ''}
      </p>
    </section>
  )
}

/**
 * One threshold: the measured value, its limit, and a bar on a scale of 1.5 × the limit with a tick at the limit,
 * so "how close" is visible, not only "pass or fail".
 */
function CheckItem({ check: c, index }: { check: ThresholdCheck; index: number }) {
  const format = c.metric === 'ErrorRatePercent' ? formatPercent : formatMs
  const scale = c.limit > 0 ? c.limit * 1.5 : 1
  const fill = Math.min(Math.max(c.measured / scale, 0), 1)
  const delay: CSSProperties = { animationDelay: `${350 + index * 120}ms` }

  return (
    <li className="border-rule-soft px-6 py-4 not-first:border-t sm:px-7 sm:not-first:border-t-0 sm:not-first:border-l">
      <span className="block text-xs text-muted">{metricLabel[c.metric]}</span>
      <span className="mt-1 flex items-baseline gap-2">
        <span className={`text-2xl font-semibold tracking-tight tabular-nums font-stretch-semi-expanded ${c.passed ? 'text-pass' : 'text-fail'}`}>{format(c.measured)}</span>
        <span className="inline-flex items-center gap-1 text-xs text-muted">
          {c.passed ? <CheckIcon width={12} height={12} className="text-pass" /> : <CrossIcon width={12} height={12} className="text-fail" />}
          {c.passed ? 'within' : 'over'} {format(c.limit)}
        </span>
      </span>
      <span aria-hidden className="relative mt-3 block h-1.5 rounded-full bg-rule-soft">
        <span className={`absolute inset-y-0 left-0 origin-left animate-fill rounded-full ${c.passed ? 'bg-pass' : 'bg-fail'}`} style={{ width: `${fill * 100}%`, ...delay }} />
        <span className="absolute -top-1 bottom-[-4px] w-0.5 rounded-full bg-ink/45" style={{ left: `${(1 / 1.5) * 100}%` }} />
      </span>
    </li>
  )
}

function Stat({ label, value, emphasis = false }: { label: string; value: string; emphasis?: boolean }) {
  return (
    <div className="bg-surface px-5 py-4">
      <dt className="text-xs text-muted">{label}</dt>
      <dd className={`mt-1 text-lg font-semibold tracking-tight tabular-nums font-stretch-semi-expanded ${emphasis ? 'text-ink' : 'text-ink-soft'}`}>{value}</dd>
    </div>
  )
}

/** FR-08 AC4: per step, slowest (by p95) first — the server already sorts them. */
function StepsTable({ report }: { report: RunReport }) {
  const slowest = Math.max(...report.summary.steps.map((s) => s.stats.p95Ms), 0)
  return (
    <div className={table.wrap}>
      <table className="w-full text-sm">
        <caption className={table.caption}>Steps, slowest first</caption>
        <thead className={table.head}>
          <tr>
            <th scope="col" className={`${table.th} text-left`}>Step</th>
            <th scope="col" className={`${table.th} text-right`}>Requests</th>
            <th scope="col" className={`${table.th} text-right`}>Errors</th>
            <th scope="col" className={`${table.th} text-right`}>p50</th>
            <th scope="col" className={`${table.th} w-48 text-right`}>p95</th>
            <th scope="col" className={`${table.th} text-right`}>p99</th>
          </tr>
        </thead>
        <tbody className="tabular-nums">
          {report.summary.steps.map((s) => (
            <tr key={s.stepIndex} className={table.row}>
              <th scope="row" className={`${table.td} text-left font-normal`}>
                <span className="block font-medium text-ink">{s.name}</span>
                <span className="mt-0.5 block font-mono text-xs text-muted">{s.method} {s.path}</span>
              </th>
              <td className={`${table.td} text-right text-ink-soft`}>{formatCount(s.stats.requests)}</td>
              <td className={`${table.td} text-right ${s.stats.errorRatePercent > 0 ? 'text-fail' : 'text-ink-soft'}`}>{formatPercent(s.stats.errorRatePercent)}</td>
              <td className={`${table.td} text-right text-ink-soft`}>{formatMs(s.stats.p50Ms)}</td>
              <td className={`${table.td} text-right`}>
                <span className="flex items-center justify-end gap-3">
                  {/* How this step's p95 compares with the slowest step's, at a glance. */}
                  <span aria-hidden className="hidden h-1.5 w-20 overflow-hidden rounded-full bg-rule-soft md:block">
                    <span className="block h-full origin-left animate-fill rounded-full bg-[var(--chart-p95)]" style={{ width: `${slowest > 0 ? (s.stats.p95Ms / slowest) * 100 : 0}%` }} />
                  </span>
                  <span className="font-semibold text-ink">{formatMs(s.stats.p95Ms)}</span>
                </span>
              </td>
              <td className={`${table.td} text-right text-ink-soft`}>{formatMs(s.stats.p99Ms)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function ErrorsTable({ report }: { report: RunReport }) {
  const errors = report.summary.errors
  if (errors.length === 0) {
    return (
      <p className="flex items-center gap-2 text-sm text-ink-soft">
        <CheckIcon className="text-pass" />
        No errors.
      </p>
    )
  }
  return (
    <div className={table.wrap}>
      <table className="w-full text-sm">
        <caption className={table.caption}>Errors</caption>
        <thead className={table.head}>
          <tr>
            <th scope="col" className={`${table.th} text-left`}>What</th>
            <th scope="col" className={`${table.th} text-left`}>Step</th>
            <th scope="col" className={`${table.th} text-right`}>Count</th>
            <th scope="col" className={`${table.th} text-right`}>First seen</th>
          </tr>
        </thead>
        <tbody className="tabular-nums">
          {errors.map((e) => (
            <tr key={`${e.stepIndex}-${e.kind}-${e.statusCode ?? ''}`} className={table.row}>
              <th scope="row" className={`${table.td} text-left font-medium text-fail`}>{e.description}</th>
              <td className={`${table.td} text-ink-soft`}>{e.stepName}</td>
              <td className={`${table.td} text-right font-medium text-ink`}>{formatCount(e.count)}</td>
              <td className={`${table.td} text-right text-muted`}>{e.firstSecond} s</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

