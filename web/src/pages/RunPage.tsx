import { useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router'
import { useBaseline, useCancelRun, useCreateShareLink, useMarkBaseline, useRevokeShareLink, useRun, useRunReport, useRunScenario, useRunSeries, useShareLink, useTelemetryLink } from '../api/hooks'
import type { Run, RunPoint, ScenarioDefinition, ScenarioThresholds, ShareLinkCreated, StepPoint } from '../api/types'
import { errorMessage, formatDateTime, formatMs, formatPercent } from '../components/format'
import { AlertIcon, CompareIcon, ExternalIcon, FlagIcon, InfoIcon, LinkIcon, StopIcon } from '../components/icons'
import { table } from '../components/table'
import { Alert, BackLink, Button, CopyButton, Fact, pageTitleClass, QueryState, RunStatusBadge, Skeleton, VerdictBadge } from '../components/ui'
import { ExportButtons } from '../runs/ExportButtons'
import { RunCharts } from '../runs/RunCharts'
import { ReportSection } from '../runs/RunReport'
import { elapsedSeconds, endReason, isActive } from '../runs/status'
import { useLiveRun } from '../runs/useLiveRun'
import { formatDuration, peakLoad } from '../scenarios/loadProfile'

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
  const last = series.data?.at(-1)
  const chartsBody =
    series.data && series.data.length > 0 ? (
      <RunCharts
        points={series.data}
        thresholds={thresholds}
        plannedSeconds={run.plannedDurationSeconds}
        markers={report.data ? { capacityPoint: report.data.summary.capacityPoint, firstBreach: report.data.summary.firstBreach } : undefined}
      />
    ) : null
  const charts = chartsBody ? (
    <section className="space-y-3 pt-1" aria-label="Charts">
      <h2 className="text-[15px] font-semibold text-ink">Second by second</h2>
      {chartsBody}
    </section>
  ) : null

  return (
    <>
      <RunHeader run={run} />
      {!active ? (
        <div className="flex flex-wrap items-center gap-2 border-y border-rule-soft py-3 print:hidden">
          <BaselineBar run={run} />
          {run.startedAt ? <TelemetryLink run={run} /> : null}
          {report.data ? <ExportButtons run={run} report={report.data} /> : null}
          <ShareBar runId={run.id} />
        </div>
      ) : null}
      {run.status === 'Queued' ? <Alert tone="info">Waiting for a load agent to pick up the run…</Alert> : null}
      {run.status === 'Assigned' ? <Alert tone="info">The load agent is starting the run…</Alert> : null}

      {!active ? (
        <ReportSection
          status={run.status}
          report={report.data}
          error={report.error}
          isPending={report.isPending}
          charts={charts}
        />
      ) : null}

      {active && series.data && series.data.length > 0 ? (
        <section className="space-y-4" aria-label="Live charts">
          <p className="flex items-center gap-2 text-xs font-medium text-muted">
            <span aria-hidden className={`h-2 w-2 rounded-full ${live.connected ? 'animate-live bg-live' : 'bg-warn'}`} />
            <span>{live.connected ? 'Live — updates every second.' : 'Reconnecting… numbers refresh every few seconds meanwhile.'}</span>
          </p>
          {last ? <LiveNumbers point={last} thresholds={thresholds} /> : null}
          {chartsBody}
        </section>
      ) : run.status === 'Running' ? (
        <div className="space-y-3">
          <p className="text-sm text-muted">The first numbers arrive within a couple of seconds.</p>
          <Skeleton className="h-64 w-full rounded-xl" />
        </div>
      ) : null}
      {/* A run that ended without a report (e.g. still loading) keeps its charts visible. */}
      {!active && !report.data && charts}

      {active && live.steps.length > 0 && scenario.data ? <LiveSteps steps={live.steps} scenario={scenario.data} /> : null}
    </>
  )
}

/** The last second at a glance while load runs: the same four numbers the charts plot, large. */
function LiveNumbers({ point, thresholds }: { point: RunPoint; thresholds: ScenarioThresholds | null }) {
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
  const progress = elapsed === null ? 0 : Math.min(elapsed / Math.max(run.plannedDurationSeconds, 1), 1)

  return (
    <header className="space-y-5">
      <BackLink to={`/projects/${run.projectId}?tab=runs`}>Runs</BackLink>
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="min-w-0">
          <div className="mb-2.5 flex flex-wrap items-center gap-2">
            <RunStatusBadge status={run.status} />
            <VerdictBadge verdict={run.verdict} />
          </div>
          <h1 className={pageTitleClass}>{run.scenarioName}</h1>
          <p className="mt-1 truncate font-mono text-xs text-muted">{run.targetOrigin}</p>
        </div>
        {active ? <StopButton run={run} /> : null}
      </div>
      <dl className="flex flex-wrap gap-x-10 gap-y-3">
        <Fact label={elapsed === null ? 'Duration' : 'Elapsed'}>
          {elapsed === null ? `${formatDuration(run.plannedDurationSeconds)} planned` : `${formatDuration(elapsed)} of ${formatDuration(run.plannedDurationSeconds)}`}
        </Fact>
        {active ? null : <Fact label="Ran">{formatDateTime(run.startedAt ?? run.queuedAt)}</Fact>}
        <Fact label="Peak load">{peakLoad(run)}</Fact>
        {run.label ? <Fact label="Label"><span className="font-mono text-[13px]">{run.label}</span></Fact> : null}
        {run.trigger === 'CI' ? <Fact label="Trigger">started by CI</Fact> : null}
      </dl>
      {run.status === 'Running' ? (
        // Planned time, filling as it passes: how much load is still to come.
        <div aria-hidden className="h-1 overflow-hidden rounded-full bg-live-soft">
          <div className="h-full rounded-full bg-live transition-[width] duration-1000 ease-linear" style={{ width: `${progress * 100}%` }} />
        </div>
      ) : null}
      {reason ? (
        <p className={`flex items-center gap-2 text-sm ${run.status === 'Cancelled' ? 'text-ink-soft' : 'text-fail'}`}>
          {run.status === 'Cancelled' ? <InfoIcon className="text-muted" /> : <AlertIcon />}
          {reason}
        </p>
      ) : null}
    </header>
  )
}

const toolLinkClass =
  'inline-flex h-9 items-center gap-1.5 rounded-lg px-3 text-sm font-medium text-ink-soft transition-colors duration-150 hover:bg-ink/[0.06] hover:text-ink'

/** FR-09: mark a completed run as its scenario's baseline, or open the comparison with the current one. */
function BaselineBar({ run }: { run: Run }) {
  const hasScenario = run.scenarioId !== null
  const baseline = useBaseline(run.id, hasScenario)
  const mark = useMarkBaseline(run.id)
  if (!hasScenario) return null
  const other = baseline.data && baseline.data.id !== run.id ? baseline.data : null

  return (
    <>
      {run.isBaseline ? (
        <span className="inline-flex h-9 items-center gap-1.5 px-1 text-sm font-medium text-ink">
          <FlagIcon />
          Baseline of this scenario
        </span>
      ) : run.status === 'Completed' ? (
        <Button variant="secondary" disabled={mark.isPending} onClick={() => mark.mutate()}><FlagIcon />Mark as baseline</Button>
      ) : null}
      {other ? (
        <Link to={`/runs/${other.id}/compare/${run.id}`} viewTransition className={toolLinkClass}>
          <CompareIcon />
          Compare with the baseline ({formatDateTime(other.queuedAt)}{other.label ? `, ${other.label}` : ''})
        </Link>
      ) : null}
      {mark.isError ? <div className="basis-full"><Alert>{errorMessage(mark.error)}</Alert></div> : null}
    </>
  )
}

/** FR-08 AC6 (F-14): the target's own server-side view of the same minutes, if its owner set App Insights on it. */
function TelemetryLink({ run }: { run: Run }) {
  const link = useTelemetryLink(run.id, true)
  const url = link.data?.url
  if (!url) return null
  return (
    <a href={url} target="_blank" rel="noopener noreferrer" className={toolLinkClass}>
      <ExternalIcon />
      Open target telemetry (App Insights)
    </a>
  )
}

/** FR-08 AC5 (F-15): a read-only link anyone can open. The token exists only in the answer that created it. */
function ShareBar({ runId }: { runId: string }) {
  const link = useShareLink(runId, true)
  const create = useCreateShareLink(runId)
  const revoke = useRevokeShareLink(runId)
  const [created, setCreated] = useState<ShareLinkCreated | null>(null)
  const active = link.data ?? null
  const fresh = created && active?.createdAt === created.createdAt ? created : null
  // Until the answer arrives, "Not shared." could be wrong; an error leaves the run page as it was.
  if (link.isPending || link.isError) return null

  return (
    <>
      <div className="ml-auto flex flex-wrap items-center gap-2 text-sm">
        <span className="flex items-center gap-1.5 pr-1 text-muted">
          {active ? <span aria-hidden className="h-1.5 w-1.5 rounded-full bg-pass" /> : null}
          <span>{active ? `Shared: a read-only link is active since ${formatDateTime(active.createdAt)}.` : 'Not shared.'}</span>
        </span>
        <Button
          variant="secondary"
          disabled={create.isPending}
          onClick={() => {
            if (!active || window.confirm('A new link replaces the current one, which stops working. Continue?')) {
              create.mutate(undefined, { onSuccess: setCreated })
            }
          }}
        >
          <LinkIcon />
          {active ? 'New share link' : 'Create share link'}
        </Button>
        {active ? (
          <Button
            variant="ghost"
            disabled={revoke.isPending}
            onClick={() => {
              if (window.confirm('Revoke the link? Anyone who has it loses access at once.')) {
                revoke.mutate(undefined, { onSuccess: () => setCreated(null) })
              }
            }}
          >
            Revoke link
          </Button>
        ) : null}
      </div>
      {fresh ? (
        <div className="basis-full animate-rise space-y-2 rounded-xl border border-pass/25 bg-pass-soft/50 p-4">
          <div className="flex items-center gap-2">
            <code className="min-w-0 flex-1 overflow-x-auto rounded-lg border border-rule bg-surface px-3 py-2 font-mono text-xs whitespace-nowrap text-ink">{fresh.url}</code>
            <CopyButton text={fresh.url} label="Copy link" />
          </div>
          <p className="text-xs text-ink-soft">
            Copy it now: it is shown only once. Anyone with it sees this report without signing in (numbers, charts, step names and
            paths), never request headers or bodies.
          </p>
        </div>
      ) : null}
      {create.isError ? <div className="basis-full"><Alert>{errorMessage(create.error)}</Alert></div> : null}
      {revoke.isError ? <div className="basis-full"><Alert>{errorMessage(revoke.error)}</Alert></div> : null}
    </>
  )
}

/** FR-07 AC4: stopping sends no more load, so it asks once before doing it. */
function StopButton({ run }: { run: Run }) {
  const cancel = useCancelRun(run.id)
  const [confirming, setConfirming] = useState(false)

  if (run.cancelRequested || cancel.isSuccess) {
    return <p className="flex h-9 items-center gap-2 text-sm text-ink-soft" role="status"><span aria-hidden className="h-2 w-2 animate-shimmer rounded-full bg-warn" />Stopping… the agent stops within a couple of seconds.</p>
  }

  return (
    <div className="flex flex-col items-end gap-2">
      {confirming ? (
        <div className="flex animate-rise flex-wrap items-center justify-end gap-2" role="group" aria-label="Confirm stopping the run">
          <span className="text-sm font-medium text-ink">Stop sending load now?</span>
          <Button variant="destructive" disabled={cancel.isPending} onClick={() => cancel.mutate()}><StopIcon />Stop now</Button>
          <Button variant="secondary" onClick={() => setConfirming(false)}>Keep running</Button>
        </div>
      ) : (
        <Button variant="danger" onClick={() => setConfirming(true)}><StopIcon />Stop run</Button>
      )}
      {cancel.isError ? <Alert>{errorMessage(cancel.error)}</Alert> : null}
    </div>
  )
}

/** FR-07 AC2: every step's rps and p95 in the last second (percentiles of one second; never averaged). */
function LiveSteps({ steps, scenario }: { steps: StepPoint[]; scenario: ScenarioDefinition }) {
  return (
    <div className={table.wrap}>
      <table className="w-full text-sm">
        <caption className={table.caption}>Steps in the last second</caption>
        <thead className={table.head}>
          <tr>
            <th scope="col" className={`${table.th} text-left`}>Step</th>
            <th scope="col" className={`${table.th} text-right`}>Requests/s</th>
            <th scope="col" className={`${table.th} text-right`}>p95</th>
          </tr>
        </thead>
        <tbody className="tabular-nums">
          {steps.map((s) => (
            <tr key={s.stepIndex} className={table.row}>
              <th scope="row" className={`${table.td} text-left font-medium text-ink`}>{scenario.steps[s.stepIndex]?.name ?? `Step ${s.stepIndex + 1}`}</th>
              <td className={`${table.td} text-right text-ink-soft`}>{s.requests}</td>
              <td className={`${table.td} text-right font-semibold text-ink`}>{formatMs(s.p95Ms)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
