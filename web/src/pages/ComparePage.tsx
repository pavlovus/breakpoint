import { Link, useParams } from 'react-router'
import { useComparison } from '../api/hooks'
import type { ComparedRun, MetricChange, RunComparison } from '../api/types'
import { formatCount, formatDateTime } from '../components/format'
import { AlertIcon, CheckIcon } from '../components/icons'
import { table } from '../components/table'
import { Alert, BackLink, pageTitleClass, QueryState, VerdictBadge } from '../components/ui'
import { peakLoad } from '../scenarios/loadProfile'
import { changeTone, comparedMetricLabel, formatChange, formatMetricValue } from '../runs/compare'

// A worse number is the one thing to find on this page, so only it gets a filled pill.
const toneClass = { worse: 'bg-fail-soft text-fail font-semibold', better: 'text-pass', same: 'text-muted' } as const
const toneLabel = { worse: 'worse', better: 'better', same: 'within 10 %' } as const

/** /runs/:a/compare/:b — what got slower between a baseline (a) and a later run (b) (FR-09, US-5). */
export function ComparePage() {
  const { a = '', b = '' } = useParams()
  const comparison = useComparison(a, b)

  return (
    <div className="space-y-6">
      <header>
        <BackLink to={`/runs/${b}`}>Run</BackLink>
        <h1 className={`mt-3 ${pageTitleClass}`}>Comparison with the baseline</h1>
      </header>
      <QueryState isPending={comparison.isPending} error={comparison.error} />
      {comparison.data ? <ComparisonView comparison={comparison.data} /> : null}
    </div>
  )
}

function ComparisonView({ comparison }: { comparison: RunComparison }) {
  const { baseline, current } = comparison
  const bad = comparison.hasRegression
  return (
    <>
      <div className="relative animate-rise overflow-hidden rounded-2xl border border-rule bg-surface">
        <span aria-hidden className={`absolute inset-x-0 top-0 h-1 origin-left animate-fill ${bad ? 'bg-fail' : 'bg-pass'}`} />
        <div className="flex gap-4 px-6 pt-7 pb-6 sm:gap-5 sm:px-7">
          <span aria-hidden className={`grid h-10 w-10 shrink-0 animate-pop place-items-center rounded-full text-white [animation-delay:200ms] ${bad ? 'bg-fail' : 'bg-pass'}`}>
            {bad ? <AlertIcon width={20} height={20} strokeWidth={2.2} /> : <CheckIcon width={20} height={20} strokeWidth={2.2} />}
          </span>
          <div className="min-w-0">
            <h2 className={`text-[1.3rem] leading-snug font-semibold tracking-[-0.01em] sm:text-[1.45rem] ${bad ? 'text-fail' : 'text-pass'}`}>
              {bad ? 'Slower than the baseline' : 'No regression against the baseline'}
            </h2>
            <p className="mt-1.5 max-w-[65ch] text-sm text-ink-soft">
              {bad
                ? 'At least one number got worse by more than 10 %. The rows marked "worse" show where.'
                : 'Every number is within 10 % of the baseline or better.'}
            </p>
          </div>
        </div>
      </div>
      {!comparison.sameScenario ? (
        <Alert tone="info">These runs belong to different scenarios, so differences may come from the scenarios, not the target.</Alert>
      ) : null}

      <div className="grid gap-4 sm:grid-cols-2">
        <RunCard title="Baseline" run={baseline} />
        <RunCard title="This run" run={current} />
      </div>

      <div className={table.wrap}>
        <table className="w-full text-sm">
          <caption className={table.caption}>Whole run</caption>
          <ChangeHead />
          <tbody>
            {comparison.overall.map((c) => <ChangeRow key={c.metric} change={c} />)}
          </tbody>
        </table>
      </div>

      <div className={table.wrap}>
        <table className="w-full text-sm">
          <caption className={table.caption}>Per step</caption>
          <ChangeHead />
          {comparison.steps.map((step, i) => (
            <tbody key={`${step.name}-${i}`} className="border-t border-rule">
              <tr>
                <th scope="rowgroup" colSpan={4} className="px-5 pt-4 pb-1.5 text-left font-semibold text-ink">
                  {step.name}
                  {!step.inBaseline ? <span className="ml-2 rounded-full bg-live-soft px-2 py-0.5 text-xs font-medium text-live">only in this run</span> : null}
                  {!step.inCurrent ? <span className="ml-2 rounded-full bg-sunken px-2 py-0.5 text-xs font-medium text-muted">only in the baseline</span> : null}
                </th>
              </tr>
              {step.changes?.map((c) => <ChangeRow key={c.metric} change={c} />)}
            </tbody>
          ))}
        </table>
      </div>
      <p className="max-w-[80ch] text-xs leading-relaxed text-muted">
        Change = (this run − baseline) / baseline. Higher latency or error rate is worse, fewer requests per second is worse;
        a change within 10 % counts as noise between two runs. From an error-free baseline, an error rate of 0.1 % or more is worse.
      </p>
    </>
  )
}

function RunCard({ title, run }: { title: string; run: ComparedRun }) {
  return (
    <section className="flex flex-col rounded-xl border border-rule bg-surface p-5">
      <div className="flex items-center justify-between gap-3">
        <p className="text-xs font-medium text-muted">{title}</p>
        <VerdictBadge verdict={run.verdict} />
      </div>
      <Link to={`/runs/${run.id}`} viewTransition className="mt-2 block text-[15px] font-semibold text-ink underline-offset-4 decoration-rule hover:underline">{run.scenarioName}</Link>
      <p className="mt-1 flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted">
        <span>{formatDateTime(run.queuedAt)}</span>
        {run.label ? <span className="rounded bg-sunken px-1.5 py-0.5 font-mono text-ink-soft">{run.label}</span> : null}
      </p>
      <p className="mt-3 text-sm text-ink-soft">{run.sentence}</p>
      <p className="mt-auto pt-3 text-xs text-muted tabular-nums">{formatCount(run.requests)} requests, {peakLoad(run)}</p>
    </section>
  )
}

function ChangeHead() {
  return (
    <thead className={table.head}>
      <tr>
        <th scope="col" className={`${table.th} text-left`}>Metric</th>
        <th scope="col" className={`${table.th} text-right whitespace-nowrap`}>Baseline</th>
        <th scope="col" className={`${table.th} text-right whitespace-nowrap`}>This run</th>
        <th scope="col" className={`${table.th} text-right whitespace-nowrap`}>Change</th>
      </tr>
    </thead>
  )
}

function ChangeRow({ change }: { change: MetricChange }) {
  const tone = changeTone(change)
  return (
    <tr className={table.row}>
      <th scope="row" className={`${table.td} text-left font-normal whitespace-nowrap text-ink-soft`}>{comparedMetricLabel[change.metric]}</th>
      <td className={`${table.td} text-right whitespace-nowrap text-muted tabular-nums`}>{formatMetricValue(change.metric, change.baseline)}</td>
      <td className={`${table.td} text-right whitespace-nowrap text-ink tabular-nums`}>{formatMetricValue(change.metric, change.current)}</td>
      <td className={`${table.td} text-right whitespace-nowrap`}>
        <span className={`inline-block rounded-full px-2 py-0.5 tabular-nums ${toneClass[tone]}`}>
          {formatChange(change)} <span className="text-xs font-normal">{tone === 'same' ? '' : toneLabel[tone]}</span>
        </span>
      </td>
    </tr>
  )
}
