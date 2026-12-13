import { useParams } from 'react-router'
import { ApiError } from '../api/client'
import { useSharedRun } from '../api/hooks'
import type { SharedRun } from '../api/types'
import { errorMessage, formatDateTime } from '../components/format'
import { Alert, QueryState, RunStatusBadge, VerdictBadge } from '../components/ui'
import { RunCharts } from '../runs/RunCharts'
import { ReportSection } from '../runs/RunReport'
import { formatDuration } from '../scenarios/loadProfile'

/** /r/:token — a run report anyone with the link can read, without signing in (US-8, F-15). */
export function SharedRunPage() {
  const { token = '' } = useParams()
  const shared = useSharedRun(token)

  return (
    <div className="min-h-screen bg-slate-50 text-slate-900">
      {/* React hoists these into <head>: keep shared reports out of search engines, and the token out of Referer headers. */}
      <meta name="robots" content="noindex, nofollow" />
      <meta name="referrer" content="no-referrer" />
      <header className="border-b border-slate-200 bg-white">
        <div className="mx-auto flex max-w-6xl items-center justify-between px-6 py-3">
          <span className="flex items-center gap-2 font-semibold tracking-tight">
            <span aria-hidden className="inline-block h-3 w-3 rotate-45 bg-orange-600" />
            Breakpoint
          </span>
          <span className="text-sm text-slate-500">Shared report · read-only</span>
        </div>
      </header>
      <main className="mx-auto max-w-6xl space-y-6 px-6 py-8">
        {shared.isPending ? <QueryState isPending error={null} /> : null}
        {shared.error ? (
          <Alert>
            {shared.error instanceof ApiError && shared.error.status === 404
              ? 'This link doesn\u2019t work: it was revoked, replaced by a newer one, or never existed. Ask whoever shared it for a new one.'
              : errorMessage(shared.error)}
          </Alert>
        ) : null}
        {shared.data ? <SharedRunView run={shared.data} /> : null}
      </main>
    </div>
  )
}

function SharedRunView({ run }: { run: SharedRun }) {
  const { report } = run
  return (
    <>
      <div>
        <h1 className="text-2xl font-semibold">{run.scenarioName}</h1>
        <p className="font-mono text-xs text-slate-500">{run.targetOrigin}</p>
        <div className="mt-2 flex flex-wrap items-center gap-2 text-sm text-slate-600">
          <RunStatusBadge status={run.status} />
          <VerdictBadge verdict={run.verdict} />
          <span>{formatDateTime(run.startedAt ?? run.queuedAt)}</span>
          <span aria-hidden>·</span>
          <span>{formatDuration(run.plannedDurationSeconds)} planned, up to {run.peakVirtualUsers} virtual users</span>
          {run.label ? <><span aria-hidden>·</span><span className="font-mono text-xs">{run.label}</span></> : null}
        </div>
      </div>
      <ReportSection status={run.status} report={report} error={null} isPending={false} />
      {run.series.length > 0 ? (
        <section className="space-y-3" aria-label="Charts">
          <RunCharts
            points={run.series}
            thresholds={run.thresholds}
            plannedSeconds={run.plannedDurationSeconds}
            markers={{ capacityPoint: report.summary.capacityPoint, firstBreach: report.summary.firstBreach }}
          />
        </section>
      ) : null}
    </>
  )
}
