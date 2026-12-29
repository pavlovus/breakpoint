import { useParams } from 'react-router'
import { ApiError } from '../api/client'
import { useSharedRun } from '../api/hooks'
import type { SharedRun } from '../api/types'
import { errorMessage, formatDateTime } from '../components/format'
import { BrandMark } from '../components/icons'
import { Alert, Badge, Fact, pageTitleClass, QueryState, RunStatusBadge, VerdictBadge } from '../components/ui'
import { ExportButtons } from '../runs/ExportButtons'
import { RunCharts } from '../runs/RunCharts'
import { LiveNumbers } from '../runs/LiveNumbers'
import { ReportSection } from '../runs/RunReport'
import { elapsedSeconds, isActive } from '../runs/status'
import { useNow } from '../runs/useNow'
import { formatDuration, peakLoad } from '../scenarios/loadProfile'

/** /r/:token — a run anyone with the link can follow while it is active, and its report afterwards (US-8, F-15). */
export function SharedRunPage() {
  const { token = '' } = useParams()
  const shared = useSharedRun(token)
  const gone = shared.error instanceof ApiError && shared.error.status === 404

  return (
    <div className="min-h-screen bg-paper text-ink">
      {/* React hoists these into <head>: keep shared reports out of search engines, and the token out of Referer headers. */}
      <meta name="robots" content="noindex, nofollow" />
      <meta name="referrer" content="no-referrer" />
      <header className="sticky top-0 z-40 print:hidden border-b border-rule/70 bg-paper/80 backdrop-blur-md backdrop-saturate-150">
        <div className="mx-auto flex h-14 max-w-6xl items-center justify-between px-6">
          <span className="flex items-center gap-2 text-[15px] font-semibold tracking-tight font-stretch-semi-expanded">
            <BrandMark className="h-6 w-6" />
            Breakpoint
          </span>
          <Badge tone="neutral" dot={false}>Shared run, read-only</Badge>
        </div>
      </header>
      <main className="mx-auto max-w-6xl space-y-6 px-6 pt-8 pb-20">
        {shared.isPending ? <QueryState isPending error={null} /> : null}
        {shared.error ? (
          <Alert>
            {gone
              ? 'This link doesn\u2019t work: it was revoked, replaced by a newer one, or never existed. Ask whoever shared it for a new one.'
              : `${errorMessage(shared.error)}${shared.data && isActive(shared.data.status) ? ' Trying again in a few seconds.' : ''}`}
          </Alert>
        ) : null}
        {/* A failed refresh keeps what is on the screen; a revoked link does not. */}
        {shared.data && !gone ? <SharedRunView run={shared.data} /> : null}
      </main>
    </div>
  )
}

function SharedRunView({ run }: { run: SharedRun }) {
  const { report } = run
  const active = isActive(run.status)
  const elapsed = elapsedSeconds(run, useNow(run.status === 'Running'))
  const last = run.series.at(-1)
  const charts = run.series.length > 0 ? (
    <RunCharts
      points={run.series}
      thresholds={run.thresholds}
      plannedSeconds={run.plannedDurationSeconds}
      markers={report ? { capacityPoint: report.summary.capacityPoint, firstBreach: report.summary.firstBreach } : undefined}
    />
  ) : null
  return (
    <>
      <header className="space-y-5">
        <div className="min-w-0">
          <div className="mb-2.5 flex flex-wrap items-center gap-2">
            <RunStatusBadge status={run.status} />
            <VerdictBadge verdict={run.verdict} />
          </div>
          <h1 className={pageTitleClass}>{run.scenarioName}</h1>
          <p className="mt-1 truncate font-mono text-xs text-muted">{run.targetOrigin}</p>
        </div>
        <dl className="flex flex-wrap gap-x-10 gap-y-3">
          <Fact label="Ran">{formatDateTime(run.startedAt ?? run.queuedAt)}</Fact>
          <Fact label={active && elapsed !== null ? 'Elapsed' : 'Planned'}>
            {active && elapsed !== null ? `${formatDuration(elapsed)} of ${formatDuration(run.plannedDurationSeconds)}` : formatDuration(run.plannedDurationSeconds)}
          </Fact>
          <Fact label="Peak load">{peakLoad(run)}</Fact>
          {run.label ? <Fact label="Label"><span className="font-mono text-[13px]">{run.label}</span></Fact> : null}
        </dl>
        {report ? <ExportButtons run={run} report={report} /> : null}
      </header>
      {report ? (
        <ReportSection
          status={run.status}
          report={report}
          error={null}
          isPending={false}
          charts={charts ? (
            <section className="space-y-3 pt-1" aria-label="Charts">
              <h2 className="text-[15px] font-semibold text-ink">Second by second</h2>
              {charts}
            </section>
          ) : null}
        />
      ) : last ? (
        <section className="space-y-4" aria-label="Live charts">
          <p className="text-xs font-medium text-muted">Refreshes every few seconds; the report follows when the run ends.</p>
          <LiveNumbers point={last} thresholds={run.thresholds} />
          {charts}
        </section>
      ) : (
        <Alert tone="info">The run has not sent any numbers yet. This page updates by itself.</Alert>
      )}
    </>
  )
}
