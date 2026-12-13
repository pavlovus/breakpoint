import { useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router'
import { useBaseline, useCancelRun, useCreateShareLink, useMarkBaseline, useRevokeShareLink, useRun, useRunReport, useRunScenario, useRunSeries, useShareLink, useTelemetryLink } from '../api/hooks'
import type { Run, ScenarioDefinition, ShareLinkCreated, StepPoint } from '../api/types'
import { errorMessage, formatDateTime, formatMs } from '../components/format'
import { Alert, Button, Card, CopyButton, QueryState, RunStatusBadge, VerdictBadge } from '../components/ui'
import { RunCharts } from '../runs/RunCharts'
import { ReportSection } from '../runs/RunReport'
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
      {!active ? <ShareBar runId={run.id} /> : null}
      {run.status === 'Queued' ? <Alert tone="info">Waiting for a load agent to pick up the run…</Alert> : null}
      {run.status === 'Assigned' ? <Alert tone="info">The load agent is starting the run…</Alert> : null}

      {!active ? <ReportSection status={run.status} report={report.data} error={report.error} isPending={report.isPending} /> : null}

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
    <div className="space-y-2 text-sm">
      <div className="flex flex-wrap items-center gap-3">
        <span className="text-slate-600">
          {active ? `Shared: a read-only link is active since ${formatDateTime(active.createdAt)}.` : 'Not shared.'}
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
        <div className="space-y-1 rounded-md border border-slate-200 bg-white px-4 py-3">
          <div className="flex items-center gap-2">
            <code className="flex-1 overflow-x-auto rounded bg-slate-100 px-2 py-1 font-mono text-xs">{fresh.url}</code>
            <CopyButton text={fresh.url} label="Copy link" />
          </div>
          <p className="text-xs text-slate-500">
            Copy it now: it is shown only once. Anyone with it sees this report without signing in (numbers, charts, step names and
            paths), never request headers or bodies.
          </p>
        </div>
      ) : null}
      {create.isError ? <Alert>{errorMessage(create.error)}</Alert> : null}
      {revoke.isError ? <Alert>{errorMessage(revoke.error)}</Alert> : null}
    </div>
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
