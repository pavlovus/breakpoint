import { Link } from 'react-router'
import { Line, LineChart, ReferenceLine, Tooltip, XAxis, YAxis } from 'recharts'
import { useScenarioTrend } from '../api/hooks'
import type { TrendPoint } from '../api/types'
import { errorMessage, formatCount, formatDateTime, formatMs, formatPercent } from '../components/format'
import { table } from '../components/table'
import { Alert, textLinkClass, VerdictBadge } from '../components/ui'
import { Chart, ChartTooltip, LimitLine } from '../runs/chartParts'
import { axis, cursor, grid, SERIES_COLORS } from '../runs/chartStyle'

/** F-21: p95 and throughput of the scenario's completed runs, one step per run (not per day: runs come in bursts). */
export function ScenarioTrend({ scenarioId, p95LimitMs }: { scenarioId: string; p95LimitMs: number | null }) {
  const trend = useScenarioTrend(scenarioId)
  if (trend.isError) return <Alert>{errorMessage(trend.error)}</Alert>
  const runs = trend.data ?? []
  if (runs.length === 0) return null

  return (
    <section aria-label="Trend" className="space-y-4">
      {/* One run is a point, not a trend: the table is enough. */}
      {runs.length > 1 ? (
        <div className="grid gap-4 lg:grid-cols-2">
          <TrendChart runs={runs} title="p95 latency by run" description="Lower is better." dataKey="p95Ms" name="p95" color={SERIES_COLORS.p95} format={formatMs} limit={p95LimitMs} />
          <TrendChart runs={runs} title="Requests per second by run" description="Average over the run; more load gives more." dataKey="requestsPerSecond" name="Requests/s" color={SERIES_COLORS.rps} format={formatCount} limit={null} />
        </div>
      ) : null}
      <TrendTable runs={runs} />
    </section>
  )
}

function TrendChart({ runs, title, description, dataKey, name, color, format, limit }: {
  runs: readonly TrendPoint[]
  title: string
  description: string
  dataKey: 'p95Ms' | 'requestsPerSecond'
  name: string
  color: string
  format: (value: number) => string
  limit: number | null
}) {
  const data = runs.map((run, index) => ({ ...run, index }))
  const baseline = runs.findIndex((r) => r.isBaseline)
  const runTitle = (index: number) => {
    const run = runs[index]
    return run ? [formatDateTime(run.queuedAt), run.label].filter(Boolean).join(' · ') : ''
  }

  return (
    <Chart title={title} description={description} legend={[]} height="h-48">
      <LineChart accessibilityLayer={false} data={data} margin={{ top: 12, right: 12, bottom: 0, left: -12 }} syncId="trend">
        {grid}
        <XAxis
          dataKey="index"
          type="number"
          domain={[0, runs.length - 1]}
          allowDecimals={false}
          tickFormatter={(index: number) => shortDate(runs[index]?.queuedAt)}
          minTickGap={24}
          {...axis}
          tickMargin={8}
        />
        <YAxis {...axis} domain={[0, 'auto']} tickFormatter={format} width={68} />
        {baseline >= 0 ? (
          <ReferenceLine x={baseline} stroke="var(--faint)" strokeDasharray="2 4" label={{ value: 'baseline', fontSize: 11, fill: 'var(--muted)', position: 'insideBottomLeft' }} />
        ) : null}
        {limit !== null ? <LimitLine extendScale y={limit} label="p95 limit" color={SERIES_COLORS.limit} /> : null}
        <Tooltip cursor={cursor} content={<ChartTooltip title={runTitle} format={format} />} />
        <Line name={name} dataKey={dataKey} stroke={color} strokeWidth={2} dot={{ r: 4, fill: color, stroke: 'var(--surface)', strokeWidth: 2 }} activeDot={{ r: 5, strokeWidth: 0 }} isAnimationActive={false} />
      </LineChart>
    </Chart>
  )
}

const shortDate = (iso: string | undefined) => (iso ? new Date(iso).toLocaleDateString(undefined, { month: 'short', day: 'numeric' }) : '')

function TrendTable({ runs }: { runs: readonly TrendPoint[] }) {
  return (
    <div className={`${table.wrap} max-h-80 overflow-y-auto`}>
      <table className="w-full text-sm tabular-nums">
        <caption className={table.caption}>Completed runs</caption>
        <thead className={table.head}>
          <tr className="text-left">
            <th scope="col" className={table.th}>Run</th>
            <th scope="col" className={table.th}>Peak load</th>
            <th scope="col" className={`${table.th} text-right`}>p95</th>
            <th scope="col" className={`${table.th} text-right`}>Requests/s</th>
            <th scope="col" className={`${table.th} text-right`}>Errors</th>
            <th scope="col" className={table.th}>Verdict</th>
          </tr>
        </thead>
        <tbody>
          {runs.toReversed().map((run) => (
            <tr key={run.runId} className={table.row}>
              <th scope="row" className={`${table.td} text-left font-normal`}>
                <Link className={`${textLinkClass} whitespace-nowrap`} to={`/runs/${run.runId}`} viewTransition>{formatDateTime(run.queuedAt)}</Link>
                {run.label ? <span className="ml-2 text-muted">{run.label}</span> : null}
                {run.isBaseline ? <span className="ml-2 text-xs font-medium text-muted">baseline</span> : null}
              </th>
              <td className={`${table.td} whitespace-nowrap`}>{run.peakArrivalsPerSecond === null ? `${run.peakVirtualUsers} users` : `${run.peakArrivalsPerSecond} new users/s`}</td>
              <td className={`${table.td} text-right font-medium whitespace-nowrap text-ink`}>{formatMs(run.p95Ms)}</td>
              <td className={`${table.td} text-right`}>{formatCount(run.requestsPerSecond)}</td>
              <td className={`${table.td} text-right`}>{formatPercent(run.errorRatePercent)}</td>
              <td className={table.td}>
                <VerdictBadge verdict={run.verdict} />
                {run.agentSaturated ? <span className="ml-2 text-xs text-warn">agent saturated</span> : null}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
