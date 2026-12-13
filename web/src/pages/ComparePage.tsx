import { Link, useParams } from 'react-router'
import { useComparison } from '../api/hooks'
import type { ComparedRun, MetricChange, RunComparison } from '../api/types'
import { formatCount, formatDateTime } from '../components/format'
import { Alert, Card, QueryState, VerdictBadge } from '../components/ui'
import { changeTone, comparedMetricLabel, formatChange, formatMetricValue } from '../runs/compare'

const toneClass = { worse: 'text-red-700 font-semibold', better: 'text-emerald-700', same: 'text-slate-600' } as const
const toneLabel = { worse: 'worse', better: 'better', same: 'within 10 %' } as const

/** /runs/:a/compare/:b — what got slower between a baseline (a) and a later run (b) (FR-09, US-5). */
export function ComparePage() {
  const { a = '', b = '' } = useParams()
  const comparison = useComparison(a, b)

  return (
    <div className="space-y-6">
      <div>
        <Link to={`/runs/${b}`} className="text-sm text-slate-500 hover:text-slate-800">← Run</Link>
        <h1 className="mt-1 text-2xl font-semibold">Comparison with the baseline</h1>
      </div>
      <QueryState isPending={comparison.isPending} error={comparison.error} />
      {comparison.data ? <ComparisonView comparison={comparison.data} /> : null}
    </div>
  )
}

function ComparisonView({ comparison }: { comparison: RunComparison }) {
  const { baseline, current } = comparison
  return (
    <>
      <div className={`rounded-lg border px-5 py-4 ${comparison.hasRegression ? 'border-red-200 bg-red-50 text-red-900' : 'border-emerald-200 bg-emerald-50 text-emerald-900'}`}>
        <h2 className="text-lg font-semibold">{comparison.hasRegression ? 'Slower than the baseline' : 'No regression against the baseline'}</h2>
        <p className="mt-1 text-sm">
          {comparison.hasRegression
            ? 'At least one number got worse by more than 10 %. The rows marked "worse" show where.'
            : 'Every number is within 10 % of the baseline or better.'}
        </p>
      </div>
      {!comparison.sameScenario ? (
        <Alert tone="info">These runs belong to different scenarios, so differences may come from the scenarios, not the target.</Alert>
      ) : null}

      <div className="grid gap-4 sm:grid-cols-2">
        <RunCard title="Baseline" run={baseline} />
        <RunCard title="This run" run={current} />
      </div>

      <Card className="overflow-x-auto p-0">
        <table className="w-full text-sm">
          <caption className="px-5 pt-4 text-left text-base font-semibold">Whole run</caption>
          <ChangeHead />
          <tbody>
            {comparison.overall.map((c) => <ChangeRow key={c.metric} change={c} />)}
          </tbody>
        </table>
      </Card>

      <Card className="overflow-x-auto p-0">
        <table className="w-full text-sm">
          <caption className="px-5 pt-4 text-left text-base font-semibold">Per step</caption>
          <ChangeHead />
          {comparison.steps.map((step, i) => (
            <tbody key={`${step.name}-${i}`} className="border-t border-slate-200">
              <tr>
                <th scope="rowgroup" colSpan={4} className="px-5 pt-3 pb-1 text-left font-medium">
                  {step.name}
                  {!step.inBaseline ? <span className="ml-2 text-xs font-normal text-slate-500">only in this run</span> : null}
                  {!step.inCurrent ? <span className="ml-2 text-xs font-normal text-slate-500">only in the baseline</span> : null}
                </th>
              </tr>
              {step.changes?.map((c) => <ChangeRow key={c.metric} change={c} />)}
            </tbody>
          ))}
        </table>
      </Card>
      <p className="text-xs text-slate-500">
        Change = (this run − baseline) / baseline. Higher latency or error rate is worse, fewer requests per second is worse;
        a change within 10 % counts as noise between two runs. From an error-free baseline, an error rate of 0.1 % or more is worse.
      </p>
    </>
  )
}

function RunCard({ title, run }: { title: string; run: ComparedRun }) {
  return (
    <Card>
      <p className="text-xs font-medium tracking-wide text-slate-500 uppercase">{title}</p>
      <Link to={`/runs/${run.id}`} className="mt-1 block font-medium text-slate-900 underline-offset-2 hover:underline">{run.scenarioName}</Link>
      <p className="mt-1 flex flex-wrap items-center gap-2 text-xs text-slate-500">
        <span>{formatDateTime(run.queuedAt)}</span>
        {run.label ? <span className="font-mono">{run.label}</span> : null}
        <VerdictBadge verdict={run.verdict} />
      </p>
      <p className="mt-2 text-sm text-slate-700">{run.sentence}</p>
      <p className="mt-1 text-xs text-slate-500">{formatCount(run.requests)} requests, up to {run.peakVirtualUsers} virtual users</p>
    </Card>
  )
}

function ChangeHead() {
  return (
    <thead className="text-xs text-slate-500">
      <tr className="border-b border-slate-200">
        <th scope="col" className="px-5 py-2 text-left font-medium">Metric</th>
        <th scope="col" className="px-3 py-2 text-right font-medium">Baseline</th>
        <th scope="col" className="px-3 py-2 text-right font-medium">This run</th>
        <th scope="col" className="px-5 py-2 text-right font-medium">Change</th>
      </tr>
    </thead>
  )
}

function ChangeRow({ change }: { change: MetricChange }) {
  const tone = changeTone(change)
  return (
    <tr className="border-b border-slate-100 last:border-0">
      <th scope="row" className="px-5 py-2 text-left font-normal text-slate-700">{comparedMetricLabel[change.metric]}</th>
      <td className="px-3 py-2 text-right tabular-nums">{formatMetricValue(change.metric, change.baseline)}</td>
      <td className="px-3 py-2 text-right tabular-nums">{formatMetricValue(change.metric, change.current)}</td>
      <td className={`px-5 py-2 text-right tabular-nums ${toneClass[tone]}`}>
        {formatChange(change)} <span className="text-xs font-normal">{tone === 'same' ? '' : toneLabel[tone]}</span>
      </td>
    </tr>
  )
}
