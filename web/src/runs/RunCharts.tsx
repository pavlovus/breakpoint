import type { ReactElement } from 'react'
import { Area, CartesianGrid, ComposedChart, Line, LineChart, ReferenceArea, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { ReportWindow, RunPoint, ScenarioThresholds } from '../api/types'
import { formatMs, formatPercent } from '../components/format'
import { ChevronDownIcon } from '../components/icons'

/** The same colour for the same series everywhere (§12.2); CSS variables, so the dark theme recolours the charts. */
const SERIES_COLORS = {
  rps: 'var(--chart-rps)',
  vus: 'var(--chart-vus)',
  p50: 'var(--chart-p50)',
  p95: 'var(--chart-p95)',
  p99: 'var(--chart-p99)',
  errors: 'var(--chart-errors)',
  limit: 'var(--signal)',
} as const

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

const axis = { stroke: 'var(--faint)', fontSize: 11, tickLine: false, axisLine: false } as const
const grid = <CartesianGrid stroke="var(--chart-grid)" vertical={false} />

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
  const cursor = { stroke: 'var(--faint)', strokeDasharray: '3 3' }

  return (
    <div className="space-y-4">
      <Chart
        title="Requests per second and virtual users"
        description="Throughput levels off when the target saturates; more users only wait longer."
        legend={[{ name: 'Requests/s', color: SERIES_COLORS.rps }, { name: 'Virtual users', color: SERIES_COLORS.vus, dashed: true }]}
        height="h-64"
      >
        <ComposedChart data={points} margin={{ top: 12, right: 4, bottom: 0, left: -12 }} syncId="run">
          {grid}
          {xAxis}
          <YAxis yAxisId="rps" allowDecimals={false} {...axis} />
          <YAxis yAxisId="vus" orientation="right" allowDecimals={false} {...axis} />
          {markers ? <WindowShading markers={markers} yAxisId="rps" /> : null}
          <Tooltip cursor={cursor} content={<ChartTooltip format={(v) => String(Math.round(v))} />} />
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
        <LineChart data={points} margin={{ top: 12, right: 4, bottom: 0, left: -12 }} syncId="run">
          {grid}
          {xAxis}
          <YAxis {...axis} tickFormatter={(ms: number) => formatMs(ms)} width={68} />
          {shading}
          {thresholds?.p95LatencyMs != null ? <LimitLine y={thresholds.p95LatencyMs} label="p95 limit" color={SERIES_COLORS.limit} /> : null}
          {thresholds?.p99LatencyMs != null ? <LimitLine y={thresholds.p99LatencyMs} label="p99 limit" color={SERIES_COLORS.p99} /> : null}
          <Tooltip cursor={cursor} content={<ChartTooltip format={formatMs} />} />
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
        <LineChart data={points} margin={{ top: 12, right: 4, bottom: 0, left: -12 }} syncId="run">
          {grid}
          {xAxis}
          <YAxis {...axis} tickFormatter={(v: number) => `${v}%`} />
          {shading}
          {thresholds?.maxErrorRatePercent != null ? <LimitLine y={thresholds.maxErrorRatePercent} label="limit" color={SERIES_COLORS.limit} /> : null}
          <Tooltip cursor={cursor} content={<ChartTooltip format={formatPercent} />} />
          <Line name="Errors" dataKey="errorRatePercent" stroke={SERIES_COLORS.errors} strokeWidth={2} dot={false} activeDot={{ r: 3.5, strokeWidth: 0 }} isAnimationActive={false} />
        </LineChart>
      </Chart>

      <details className="group rounded-xl border border-rule bg-surface">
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

interface LegendItem {
  name: string
  color: string
  dashed?: boolean
  strong?: boolean
}

function Chart({ title, description, legend, height, children }: { title: string; description: string; legend: LegendItem[]; height: string; children: ReactElement }) {
  return (
    <figure className="rounded-xl border border-rule bg-surface px-5 pt-4 pb-3">
      <figcaption className="mb-3 flex flex-wrap items-baseline justify-between gap-x-6 gap-y-1">
        <span>
          <span className="block text-sm font-semibold text-ink">{title}</span>
          <span className="block text-xs text-muted">{description}</span>
        </span>
        {/* The legend is drawn here, not by the chart library, so it reads as text and never overlaps the lines. */}
        <span className="flex items-center gap-4 text-xs text-ink-soft" aria-hidden>
          {legend.map((l) => (
            <span key={l.name} className="flex items-center gap-1.5">
              <svg width="16" height="8" viewBox="0 0 16 8">
                <path d="M1 4h14" stroke={l.color} strokeWidth={l.strong ? 3 : 2} strokeDasharray={l.dashed ? '4 3' : undefined} strokeLinecap="round" />
              </svg>
              <span className={l.strong ? 'font-semibold text-ink' : ''}>{l.name}</span>
            </span>
          ))}
        </span>
      </figcaption>
      {/* The table under "Show numbers" carries the same data for screen readers. */}
      <div className={`${height} w-full`} aria-hidden>
        <ResponsiveContainer width="100%" height="100%">
          {children}
        </ResponsiveContainer>
      </div>
    </figure>
  )
}

function LimitLine({ y, label, color }: { y: number; label: string; color: string }) {
  return (
    <ReferenceLine
      y={y}
      stroke={color}
      strokeDasharray="5 4"
      strokeWidth={1.25}
      label={{ value: label, fontSize: 11, fontWeight: 600, fill: color, position: 'insideTopRight' }}
    />
  )
}

interface TooltipEntry {
  name?: string | number
  value?: number | string | readonly (number | string)[]
  color?: string
  dataKey?: unknown
}

/** One card for every chart: the second, then each series with its swatch, numbers aligned. */
function ChartTooltip({ active, payload, label, format }: { active?: boolean; payload?: readonly TooltipEntry[]; label?: number | string; format: (v: number) => string }) {
  if (!active || !payload || payload.length === 0) return null
  return (
    <div className="min-w-36 rounded-lg border border-rule bg-surface/95 px-3 py-2 text-xs shadow-lift backdrop-blur-sm">
      <p className="mb-1.5 font-semibold text-ink tabular-nums">{label} s</p>
      <ul className="space-y-1">
        {payload.map((p) => (
          <li key={String(p.dataKey ?? p.name)} className="flex items-center justify-between gap-4">
            <span className="flex items-center gap-1.5 text-muted">
              <span aria-hidden className="h-2 w-2 rounded-full" style={{ background: p.color }} />
              {p.name}
            </span>
            <span className="font-medium text-ink tabular-nums">{typeof p.value === 'number' ? format(p.value) : String(p.value)}</span>
          </li>
        ))}
      </ul>
    </div>
  )
}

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
