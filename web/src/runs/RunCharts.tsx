import { Area, ComposedChart, Line, LineChart, ReferenceArea, Tooltip, XAxis, YAxis } from 'recharts'
import type { ReportWindow, RunPoint, ScenarioThresholds } from '../api/types'
import { formatMs, formatPercent } from '../components/format'
import { ChevronDownIcon } from '../components/icons'
import { Chart, ChartTooltip, LimitLine } from './chartParts'
import { axis, cursor, grid, SERIES_COLORS } from './chartStyle'

interface Markers {
  capacityPoint: ReportWindow | null
  firstBreach: ReportWindow | null
}

interface Props {
  points: readonly RunPoint[]
  thresholds: ScenarioThresholds | null
  plannedSeconds: number
  markers?: Markers
}

/**
 * The three run charts (FR-07 AC3): throughput with users, latency percentiles with the threshold, error rate.
 * On a report the capacity point and the first breach are shaded (FR-08 AC3). "Show numbers" is the data-table
 * alternative to the charts (§5 accessibility).
 */
export function RunCharts({ points, thresholds, plannedSeconds, markers }: Props) {
  const lastSecond = points.at(-1)?.second ?? 0
  const domain: [number, number] = [0, Math.max(plannedSeconds, lastSecond + 1, 1)]
  const shading = markers ? <WindowShading markers={markers} /> : null
  const xAxis = <XAxis dataKey="second" type="number" domain={domain} tickFormatter={seconds} {...axis} tickMargin={8} />

  return (
    <div className="space-y-4">
      <Chart
        title="Requests per second and virtual users"
        description="Throughput levels off when the target saturates; more users only wait longer."
        legend={[{ name: 'Requests/s', color: SERIES_COLORS.rps }, { name: 'Virtual users', color: SERIES_COLORS.vus, dashed: true }]}
        height="h-64"
      >
        <ComposedChart accessibilityLayer={false} data={points} margin={{ top: 12, right: 4, bottom: 0, left: -12 }} syncId="run">
          {grid}
          {xAxis}
          <YAxis yAxisId="rps" allowDecimals={false} {...axis} />
          <YAxis yAxisId="vus" orientation="right" allowDecimals={false} {...axis} />
          {markers ? <WindowShading markers={markers} yAxisId="rps" /> : null}
          <Tooltip cursor={cursor} content={<ChartTooltip title={secondTitle} format={(v) => String(Math.round(v))} />} />
          <Area yAxisId="rps" name="Requests/s" dataKey="requests" stroke={SERIES_COLORS.rps} strokeWidth={2} fill={SERIES_COLORS.rps} fillOpacity={0.08} dot={false} activeDot={{ r: 3.5, strokeWidth: 0 }} isAnimationActive={false} />
          <Line yAxisId="vus" name="Virtual users" dataKey="activeVirtualUsers" stroke={SERIES_COLORS.vus} strokeWidth={1.5} strokeDasharray="5 4" dot={false} activeDot={{ r: 3, strokeWidth: 0 }} isAnimationActive={false} />
        </ComposedChart>
      </Chart>

      <Chart
        title="Latency percentiles"
        description="p95: 1 in 20 requests is slower than this line."
        legend={[{ name: 'p50', color: SERIES_COLORS.p50 }, { name: 'p95', color: SERIES_COLORS.p95, strong: true }, { name: 'p99', color: SERIES_COLORS.p99 }]}
        height="h-64"
      >
        <LineChart accessibilityLayer={false} data={points} margin={{ top: 12, right: 4, bottom: 0, left: -12 }} syncId="run">
          {grid}
          {xAxis}
          <YAxis {...axis} tickFormatter={(ms: number) => formatMs(ms)} width={68} />
          {shading}
          {thresholds?.p95LatencyMs != null ? <LimitLine y={thresholds.p95LatencyMs} label="p95 limit" color={SERIES_COLORS.limit} /> : null}
          {thresholds?.p99LatencyMs != null ? <LimitLine y={thresholds.p99LatencyMs} label="p99 limit" color={SERIES_COLORS.p99} /> : null}
          <Tooltip cursor={cursor} content={<ChartTooltip title={secondTitle} format={formatMs} />} />
          <Line name="p50" dataKey="p50Ms" stroke={SERIES_COLORS.p50} strokeWidth={1.5} dot={false} activeDot={{ r: 3, strokeWidth: 0 }} isAnimationActive={false} />
          <Line name="p95" dataKey="p95Ms" stroke={SERIES_COLORS.p95} strokeWidth={2.25} dot={false} activeDot={{ r: 3.5, strokeWidth: 0 }} isAnimationActive={false} />
          <Line name="p99" dataKey="p99Ms" stroke={SERIES_COLORS.p99} strokeWidth={1.5} dot={false} activeDot={{ r: 3, strokeWidth: 0 }} isAnimationActive={false} />
        </LineChart>
      </Chart>

      <Chart
        title="Error rate"
        description="HTTP errors, timeouts, connection errors and missing values, as a share of requests."
        legend={[{ name: 'Errors', color: SERIES_COLORS.errors }]}
        height="h-44"
      >
        <LineChart accessibilityLayer={false} data={points} margin={{ top: 12, right: 4, bottom: 0, left: -12 }} syncId="run">
          {grid}
          {xAxis}
          <YAxis {...axis} tickFormatter={(v: number) => `${v}%`} />
          {shading}
          {thresholds?.maxErrorRatePercent != null ? <LimitLine y={thresholds.maxErrorRatePercent} label="limit" color={SERIES_COLORS.limit} /> : null}
          <Tooltip cursor={cursor} content={<ChartTooltip title={secondTitle} format={formatPercent} />} />
          <Line name="Errors" dataKey="errorRatePercent" stroke={SERIES_COLORS.errors} strokeWidth={2} dot={false} activeDot={{ r: 3.5, strokeWidth: 0 }} isAnimationActive={false} />
        </LineChart>
      </Chart>

      <details className="group print:hidden rounded-xl border border-rule bg-surface">
        <summary className="flex cursor-pointer items-center gap-2 rounded-xl px-4 py-3 text-sm font-medium text-ink-soft transition-colors select-none hover:text-ink">
          <ChevronDownIcon className="-rotate-90 text-faint transition-transform duration-200 group-open:rotate-0" />
          <span>Show numbers</span>
        </summary>
        <PointsTable points={points} />
      </details>
    </div>
  )
}

const seconds = (s: number) => `${s}s`
const secondTitle = (s: number) => `${s} s`

/** Green: the window of the capacity point; red: the first window of the sustained breach. */
function WindowShading({ markers, yAxisId }: { markers: Markers; yAxisId?: string }) {
  return (
    <>
      {markers.capacityPoint ? (
        <ReferenceArea
          yAxisId={yAxisId}
          x1={markers.capacityPoint.startSecond}
          x2={markers.capacityPoint.startSecond + markers.capacityPoint.seconds}
          fill="var(--pass)"
          fillOpacity={0.1}
          stroke="var(--pass)"
          strokeOpacity={0.25}
          label={{ value: 'capacity', fontSize: 11, fontWeight: 600, fill: 'var(--pass)', position: 'insideTop' }}
        />
      ) : null}
      {markers.firstBreach ? (
        <ReferenceArea
          yAxisId={yAxisId}
          x1={markers.firstBreach.startSecond}
          x2={markers.firstBreach.startSecond + markers.firstBreach.seconds}
          fill="var(--fail)"
          fillOpacity={0.1}
          stroke="var(--fail)"
          strokeOpacity={0.25}
          label={{ value: 'breach', fontSize: 11, fontWeight: 600, fill: 'var(--fail)', position: 'insideTop' }}
        />
      ) : null}
    </>
  )
}

function PointsTable({ points }: { points: readonly RunPoint[] }) {
  return (
    <div className="max-h-80 overflow-auto border-t border-rule">
      <table className="w-full text-right text-xs tabular-nums">
        <caption className="sr-only">Per-second numbers of the run</caption>
        <thead className="sticky top-0 bg-sunken text-muted">
          <tr>
            <th scope="col" className="px-4 py-2 font-medium">Second</th>
            <th scope="col" className="px-3 py-2 font-medium">Users</th>
            <th scope="col" className="px-3 py-2 font-medium">Requests/s</th>
            <th scope="col" className="px-3 py-2 font-medium">p50</th>
            <th scope="col" className="px-3 py-2 font-medium">p95</th>
            <th scope="col" className="px-3 py-2 font-medium">p99</th>
            <th scope="col" className="px-4 py-2 font-medium">Errors</th>
          </tr>
        </thead>
        <tbody className="text-ink-soft">
          {points.map((p) => (
            <tr key={p.second} className="border-t border-rule-soft hover:bg-sunken/60">
              <th scope="row" className="px-4 py-1.5 font-normal text-muted">{p.second}</th>
              <td className="px-3 py-1.5">{p.activeVirtualUsers}</td>
              <td className="px-3 py-1.5">{p.requests}</td>
              <td className="px-3 py-1.5">{formatMs(p.p50Ms)}</td>
              <td className="px-3 py-1.5 font-medium text-ink">{formatMs(p.p95Ms)}</td>
              <td className="px-3 py-1.5">{formatMs(p.p99Ms)}</td>
              <td className="px-4 py-1.5">{formatPercent(p.errorRatePercent)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
