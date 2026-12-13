import { useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router'
import { useBaseline, useCancelRun, useMarkBaseline, useRun, useRunReport, useRunScenario, useRunSeries, useTelemetryLink } from '../api/hooks'
import type { Run, RunReport, ScenarioDefinition, StepPoint } from '../api/types'
import { errorMessage, formatCount, formatDateTime, formatMs, formatPercent } from '../components/format'
import { Alert, Button, Card, QueryState, RunStatusBadge, VerdictBadge } from '../components/ui'
import { RunCharts } from '../runs/RunCharts'
import { elapsedSeconds, endReason, isActive } from '../runs/status'
import { useLiveRun } from '../runs/useLiveRun'
import { formatDuration } from '../scenarios/loadProfile'

/** /runs/:id — the live view while the run is active (FR-07), the report once it ended (FR-08). */
export function RunPage() {
  const { id = '' } = useParams()
  const run = useRun(id)

  return (
    <div className="space-y-6">
      <QueryState isPending={run.isPending} error={run.error} />
      {run.data ? <RunView run={run.data} /> : null}
    </div>
  )
}

function RunView({ run }: { run: Run }) {
  const active = isActive(run.status)
  const scenario = useRunScenario(run.id)
  const live = useLiveRun(run.id, active)
  const series = useRunSeries(run.id, { poll: active && !live.connected })
  const report = useRunReport(run.id, !active)
  useFinalSeries(active, series.refetch)
  const thresholds = scenario.data?.thresholds ?? null

  return (
    <>
      <RunHeader run={run} />
      {!active ? <BaselineBar run={run} /> : null}
      {!active && run.startedAt ? <TelemetryLink run={run} /> : null}
      {run.status === 'Queued' ? <Alert tone="info">Waiting for a load agent to pick up the run…</Alert> : null}
      {run.status === 'Assigned' ? <Alert tone="info">The load agent is starting the run…</Alert> : null}

      {!active ? <ReportSection run={run} report={report.data} error={report.error} isPending={report.isPending} /> : null}

      {series.data && series.data.length > 0 ? (
        <section className="space-y-3" aria-label={active ? 'Live charts' : 'Charts'}>
          {active ? (
            <p className="text-xs text-slate-500">
              {live.connected ? 'Live — updates every second.' : 'Reconnecting… numbers refresh every few seconds meanwhile.'}
            </p>
          ) : null}
          <RunCharts
            points={series.data}
            thresholds={thresholds}
            plannedSeconds={run.plannedDurationSeconds}
            markers={report.data ? { capacityPoint: report.data.summary.capacityPoint, firstBreach: report.data.summary.firstBreach } : undefined}
          />
        </section>
      ) : run.status === 'Running' ? (
        <p className="text-sm text-slate-500">The first numbers arrive within a couple of seconds.</p>
      ) : null}

      {active && live.steps.length > 0 && scenario.data ? <LiveSteps steps={live.steps} scenario={scenario.data} /> : null}
    </>
  )
}

/**
 * Reads the whole series once more when the run ends. Live pushes are best effort and polling only samples, so the
 * last seconds before the end may be missing from the cache; the report counts them, the chart must too.
 */
function useFinalSeries(active: boolean, refetch: () => Promise<unknown>) {
  const wasActive = useRef(active)
  useEffect(() => {
    if (wasActive.current && !active) void refetch()
    wasActive.current = active
  }, [active, refetch])
}

/** Re-renders every second while `ticking`, so elapsed time moves without waiting for data. */
function useNow(ticking: boolean) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (!ticking) return
    const timer = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [ticking])
  return now
}

function RunHeader({ run }: { run: Run }) {
  const active = isActive(run.status)
  const now = useNow(run.status === 'Running')
  const elapsed = elapsedSeconds(run, now)
  const reason = endReason(run)

  return (
    <div className="flex flex-wrap items-start justify-between gap-4">
      <div>
        <Link to={`/projects/${run.projectId}?tab=runs`} className="text-sm text-slate-500 hover:text-slate-800">← Runs</Link>
        <h1 className="mt-1 text-2xl font-semibold">{run.scenarioName}</h1>
        <p className="font-mono text-xs text-slate-500">{run.targetOrigin}</p>
        <div className="mt-2 flex flex-wrap items-center gap-2 text-sm text-slate-600">
          <RunStatusBadge status={run.status} />
          <VerdictBadge verdict={run.verdict} />
          <span>
            {elapsed === null ? `${formatDuration(run.plannedDurationSeconds)} planned` : `${formatDuration(elapsed)} of ${formatDuration(run.plannedDurationSeconds)}`}
          </span>
          <span aria-hidden>·</span>
          <span>up to {run.peakVirtualUsers} virtual users</span>
          {run.label ? <><span aria-hidden>·</span><span className="font-mono text-xs">{run.label}</span></> : null}
          {run.trigger === 'CI' ? <><span aria-hidden>·</span><span>started by CI</span></> : null}
        </div>
        {reason ? <p className="mt-1 text-sm text-slate-600">{reason}</p> : null}
      </div>
      {active ? <StopButton run={run} /> : null}
    </div>
  )
}

/** FR-09: mark a completed run as its scenario's baseline, or open the comparison with the current one. */
function BaselineBar({ run }: { run: Run }) {
  const hasScenario = run.scenarioId !== null
  const baseline = useBaseline(run.id, hasScenario)
  const mark = useMarkBaseline(run.id)
  if (!hasScenario) return null
  const other = baseline.data && baseline.data.id !== run.id ? baseline.data : null

  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-center gap-3 text-sm">
        {run.isBaseline ? (
          <span className="rounded-full bg-indigo-100 px-2 py-0.5 text-xs font-medium text-indigo-800">Baseline of this scenario</span>
        ) : run.status === 'Completed' ? (
          <Button variant="secondary" disabled={mark.isPending} onClick={() => mark.mutate()}>Mark as baseline</Button>
        ) : null}
        {other ? (
          <Link to={`/runs/${other.id}/compare/${run.id}`} className="font-medium text-orange-700 underline-offset-2 hover:underline">
            Compare with the baseline ({formatDateTime(other.queuedAt)}{other.label ? `, ${other.label}` : ''})
          </Link>
        ) : null}
      </div>
      {mark.isError ? <Alert>{errorMessage(mark.error)}</Alert> : null}
    </div>
  )
}

/** FR-08 AC6 (F-14): the target's own server-side view of the same minutes, if its owner set App Insights on it. */
function TelemetryLink({ run }: { run: Run }) {
  const link = useTelemetryLink(run.id, true)
  const url = link.data?.url
  if (!url) return null
  return (
    <a href={url} target="_blank" rel="noopener noreferrer" className="inline-block text-sm font-medium text-orange-700 underline-offset-2 hover:underline">
      Open target telemetry (App Insights) ↗
    </a>
  )
}

/** FR-07 AC4: stopping sends no more load, so it asks once before doing it. */
function StopButton({ run }: { run: Run }) {
  const cancel = useCancelRun(run.id)
  const [confirming, setConfirming] = useState(false)

  if (run.cancelRequested || cancel.isSuccess) {
    return <p className="text-sm text-slate-600" role="status">Stopping… the agent stops within a couple of seconds.</p>
  }

  return (
    <div className="flex flex-col items-end gap-2">
      {confirming ? (
        <div className="flex items-center gap-2" role="group" aria-label="Confirm stopping the run">
          <span className="text-sm text-slate-700">Stop sending load now?</span>
          <Button variant="danger" disabled={cancel.isPending} onClick={() => cancel.mutate()}>Stop now</Button>
          <Button variant="secondary" onClick={() => setConfirming(false)}>Keep running</Button>
        </div>
      ) : (
        <Button variant="danger" onClick={() => setConfirming(true)}>Stop run</Button>
      )}
      {cancel.isError ? <Alert>{errorMessage(cancel.error)}</Alert> : null}
    </div>
  )
}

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

function ReportSection({ run, report, error, isPending }: { run: Run; report: RunReport | undefined; error: unknown; isPending: boolean }) {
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
              : run.status === 'Completed'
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

/** FR-07 AC2: every step's rps and p95 in the last second (percentiles of one second; never averaged). */
function LiveSteps({ steps, scenario }: { steps: StepPoint[]; scenario: ScenarioDefinition }) {
  return (
    <Card className="overflow-x-auto p-0">
      <table className="w-full text-sm">
        <caption className="px-5 pt-4 text-left font-semibold">Steps in the last second</caption>
        <thead className="text-xs text-slate-500">
          <tr className="border-b border-slate-200">
            <th scope="col" className="px-5 py-2 text-left font-medium">Step</th>
            <th scope="col" className="px-3 py-2 text-right font-medium">Requests/s</th>
            <th scope="col" className="px-5 py-2 text-right font-medium">p95</th>
          </tr>
        </thead>
        <tbody className="tabular-nums">
          {steps.map((s) => (
            <tr key={s.stepIndex} className="border-b border-slate-100 last:border-0">
              <th scope="row" className="px-5 py-2 text-left font-normal">{scenario.steps[s.stepIndex]?.name ?? `Step ${s.stepIndex + 1}`}</th>
              <td className="px-3 py-2 text-right">{s.requests}</td>
              <td className="px-5 py-2 text-right">{formatMs(s.p95Ms)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </Card>
  )
}
