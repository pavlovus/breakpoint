import type { RunReport, RunStatus } from '../api/types'
import { formatCount, formatMs, formatPercent } from '../components/format'
import { Card, QueryState } from '../components/ui'

const verdictTone = {
  Passed: 'border-emerald-200 bg-emerald-50 text-emerald-900',
  Failed: 'border-red-200 bg-red-50 text-red-900',
  Inconclusive: 'border-amber-200 bg-amber-50 text-amber-900',
} as const

const verdictTitle = {
  Passed: 'Passed: the thresholds held',
  Failed: 'Failed: thresholds were breached',
  Inconclusive: 'Inconclusive',
} as const

const metricLabel = { P95LatencyMs: 'p95 latency', P99LatencyMs: 'p99 latency', ErrorRatePercent: 'Error rate' } as const

/** FR-08: the report of an ended run, shared by the owner's run page and the public shared view (F-15). */
export function ReportSection({ status, report, error, isPending }: { status: RunStatus; report: RunReport | undefined; error: unknown; isPending: boolean }) {
  if (isPending || error) return <QueryState isPending={isPending} error={error} />
  if (!report) return null
  const { summary } = report
  const verdict = report.verdict ?? 'Inconclusive'

  return (
    <section className="space-y-6" aria-label="Report">
      {/* §12.2: the first thing on the page is one sentence a manager understands. */}
      <div className={`rounded-lg border px-5 py-4 ${verdictTone[verdict]}`}>
        <h2 className="text-lg font-semibold">{verdictTitle[verdict]}</h2>
        <p className="mt-1">{summary.sentence}</p>
        {verdict === 'Inconclusive' ? (
          <p className="mt-2 text-sm">
            {report.agentSaturated
              ? 'The load agent ran out of CPU during the run, so these numbers are unreliable.'
              : status === 'Completed'
                ? 'No requests completed, so there is nothing to judge.'
                : 'Only a run that completes as planned gets a pass or fail; the numbers below cover what did run.'}
          </p>
        ) : null}
      </div>

      {summary.checks.length > 0 ? (
        <ul className="grid gap-2 sm:grid-cols-3" aria-label="Thresholds">
          {summary.checks.map((c) => (
            <li key={c.metric} className="rounded-md border border-slate-200 bg-white px-4 py-3">
              <span className="block text-xs text-slate-500">{metricLabel[c.metric]}</span>
              <span className={`text-lg font-semibold ${c.passed ? 'text-emerald-700' : 'text-red-700'}`}>
                {c.metric === 'ErrorRatePercent' ? formatPercent(c.measured) : formatMs(c.measured)}
              </span>
              <span className="ml-2 text-xs text-slate-500">
                {c.passed ? '✓ within' : '✗ over'} {c.metric === 'ErrorRatePercent' ? formatPercent(c.limit) : formatMs(c.limit)}
              </span>
            </li>
          ))}
        </ul>
      ) : null}

      <Card>
        <dl className="grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
          <Stat label="Requests" value={formatCount(summary.overall.requests)} />
          <Stat label="Requests/s (avg / max)" value={`${formatCount(summary.overall.averageRequestsPerSecond)} / ${formatCount(summary.overall.maxRequestsPerSecond)}`} />
          <Stat label="Peak virtual users" value={formatCount(summary.overall.peakVirtualUsers)} />
          <Stat label="Errors" value={`${formatCount(summary.overall.errors)} (${formatPercent(summary.overall.errorRatePercent)})`} />
          <Stat label="p50" value={formatMs(summary.overall.p50Ms)} />
          <Stat label="p95" value={formatMs(summary.overall.p95Ms)} />
          <Stat label="p99" value={formatMs(summary.overall.p99Ms)} />
          <Stat label="Slowest" value={formatMs(summary.overall.maxMs)} />
        </dl>
      </Card>

      <StepsTable report={report} />
      <ErrorsTable report={report} />

      <p className="text-xs text-slate-500">
        The capacity point is an estimate based on 10-second windows (two missed windows in a row count as a breach).
        Load model: a fixed number of virtual users, each waiting for its answer before the next request (closed model);
        when the target slows down, they send less, so latency under a fixed arrival rate would be higher (coordinated omission).
        {summary.overall.bodyTooLarge > 0 ? ` ${formatCount(summary.overall.bodyTooLarge)} responses were larger than 1 MB and were timed up to that size.` : ''}
      </p>
    </section>
  )
}

function Stat({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <dt className="text-xs text-slate-500">{label}</dt>
      <dd className="text-base font-semibold tabular-nums">{value}</dd>
    </div>
  )
}

/** FR-08 AC4: per step, slowest (by p95) first — the server already sorts them. */
function StepsTable({ report }: { report: RunReport }) {
  return (
    <Card className="overflow-x-auto p-0">
      <table className="w-full text-sm">
        <caption className="px-5 pt-4 text-left font-semibold">Steps, slowest first</caption>
        <thead className="text-xs text-slate-500">
          <tr className="border-b border-slate-200">
            <th scope="col" className="px-5 py-2 text-left font-medium">Step</th>
            <th scope="col" className="px-3 py-2 text-right font-medium">Requests</th>
            <th scope="col" className="px-3 py-2 text-right font-medium">Errors</th>
            <th scope="col" className="px-3 py-2 text-right font-medium">p50</th>
            <th scope="col" className="px-3 py-2 text-right font-medium">p95</th>
            <th scope="col" className="px-5 py-2 text-right font-medium">p99</th>
          </tr>
        </thead>
        <tbody className="tabular-nums">
          {report.summary.steps.map((s) => (
            <tr key={s.stepIndex} className="border-b border-slate-100 last:border-0">
              <th scope="row" className="px-5 py-2 text-left font-normal">
                <span className="font-medium">{s.name}</span>
                <span className="ml-2 font-mono text-xs text-slate-500">{s.method} {s.path}</span>
              </th>
              <td className="px-3 py-2 text-right">{formatCount(s.stats.requests)}</td>
              <td className="px-3 py-2 text-right">{formatPercent(s.stats.errorRatePercent)}</td>
              <td className="px-3 py-2 text-right">{formatMs(s.stats.p50Ms)}</td>
              <td className="px-3 py-2 text-right font-semibold">{formatMs(s.stats.p95Ms)}</td>
              <td className="px-5 py-2 text-right">{formatMs(s.stats.p99Ms)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </Card>
  )
}

function ErrorsTable({ report }: { report: RunReport }) {
  const errors = report.summary.errors
  if (errors.length === 0) return <p className="text-sm text-slate-600">No errors.</p>
  return (
    <Card className="overflow-x-auto p-0">
      <table className="w-full text-sm">
        <caption className="px-5 pt-4 text-left font-semibold">Errors</caption>
        <thead className="text-xs text-slate-500">
          <tr className="border-b border-slate-200">
            <th scope="col" className="px-5 py-2 text-left font-medium">What</th>
            <th scope="col" className="px-3 py-2 text-left font-medium">Step</th>
            <th scope="col" className="px-3 py-2 text-right font-medium">Count</th>
            <th scope="col" className="px-5 py-2 text-right font-medium">First seen</th>
          </tr>
        </thead>
        <tbody className="tabular-nums">
          {errors.map((e) => (
            <tr key={`${e.stepIndex}-${e.kind}-${e.statusCode ?? ''}`} className="border-b border-slate-100 last:border-0">
              <th scope="row" className="px-5 py-2 text-left font-medium">{e.description}</th>
              <td className="px-3 py-2">{e.stepName}</td>
              <td className="px-3 py-2 text-right">{formatCount(e.count)}</td>
              <td className="px-5 py-2 text-right">{e.firstSecond} s</td>
            </tr>
          ))}
        </tbody>
      </table>
    </Card>
  )
}
