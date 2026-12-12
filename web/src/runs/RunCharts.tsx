import type { ReactElement } from 'react'
import { CartesianGrid, Legend, Line, LineChart, ReferenceArea, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { ReportWindow, RunPoint, ScenarioThresholds } from '../api/types'
import { formatMs, formatPercent } from '../components/format'

/** The same colour for the same series everywhere (§12.2). */
const SERIES_COLORS = {
  rps: '#0369a1',
  vus: '#64748b',
  p50: '#0d9488',
  p95: '#ea580c',
  p99: '#7c3aed',
  errors: '#dc2626',
  limit: '#b91c1c',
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

/**
 * The three run charts (FR-07 AC3): throughput with users, latency percentiles with the threshold, error rate.
 * On a report the capacity point and the first breach are shaded (FR-08 AC3). "Show numbers" is the data-table
 * alternative to the charts (§5 accessibility).
 */
export function RunCharts({ points, thresholds, plannedSeconds, markers }: Props) {
  const lastSecond = points.at(-1)?.second ?? 0
  const domain: [number, number] = [0, Math.max(plannedSeconds, lastSecond + 1, 1)]
  const shading = markers ? <WindowShading markers={markers} /> : null

  return (
    <div className="space-y-6">
      <Chart title="Requests per second and virtual users" description="Throughput grows with users until the target saturates.">
        <LineChart data={points} margin={{ top: 8, right: 8, bottom: 4, left: -8 }} syncId="run">
          <CartesianGrid stroke="#e2e8f0" strokeDasharray="3 3" />
          <XAxis dataKey="second" type="number" domain={domain} tickFormatter={seconds} stroke="#64748b" fontSize={12} />
          <YAxis yAxisId="rps" stroke="#64748b" fontSize={12} allowDecimals={false} />
          <YAxis yAxisId="vus" orientation="right" stroke="#64748b" fontSize={12} allowDecimals={false} />
          {markers ? <WindowShading markers={markers} yAxisId="rps" /> : null}
          <Tooltip labelFormatter={(s) => `${String(s)} s`} />
          <Legend />
          <Line yAxisId="rps" name="Requests/s" dataKey="requests" stroke={SERIES_COLORS.rps} strokeWidth={2} dot={false} isAnimationActive={false} />
          <Line yAxisId="vus" name="Virtual users" dataKey="activeVirtualUsers" stroke={SERIES_COLORS.vus} strokeDasharray="5 3" dot={false} isAnimationActive={false} />
        </LineChart>
      </Chart>

      <Chart title="Latency percentiles" description="p95: 1 in 20 requests is slower than this line.">
        <LineChart data={points} margin={{ top: 8, right: 8, bottom: 4, left: -8 }} syncId="run">
          <CartesianGrid stroke="#e2e8f0" strokeDasharray="3 3" />
          <XAxis dataKey="second" type="number" domain={domain} tickFormatter={seconds} stroke="#64748b" fontSize={12} />
          <YAxis stroke="#64748b" fontSize={12} tickFormatter={(ms: number) => formatMs(ms)} width={64} />
          {shading}
          {thresholds?.p95LatencyMs != null ? (
            <ReferenceLine y={thresholds.p95LatencyMs} stroke={SERIES_COLORS.limit} strokeDasharray="4 4" label={{ value: 'p95 limit', fontSize: 11, fill: SERIES_COLORS.limit, position: 'insideTopRight' }} />
          ) : null}
          {thresholds?.p99LatencyMs != null ? (
            <ReferenceLine y={thresholds.p99LatencyMs} stroke={SERIES_COLORS.p99} strokeDasharray="4 4" label={{ value: 'p99 limit', fontSize: 11, fill: SERIES_COLORS.p99, position: 'insideTopRight' }} />
          ) : null}
          <Tooltip labelFormatter={(s) => `${String(s)} s`} formatter={(v) => formatMs(Number(v))} />
          <Legend />
          <Line name="p50" dataKey="p50Ms" stroke={SERIES_COLORS.p50} dot={false} isAnimationActive={false} />
          <Line name="p95" dataKey="p95Ms" stroke={SERIES_COLORS.p95} strokeWidth={2} dot={false} isAnimationActive={false} />
          <Line name="p99" dataKey="p99Ms" stroke={SERIES_COLORS.p99} dot={false} isAnimationActive={false} />
        </LineChart>
      </Chart>

      <Chart title="Error rate" description="HTTP errors, timeouts and connection errors, as a share of requests.">
        <LineChart data={points} margin={{ top: 8, right: 8, bottom: 4, left: -8 }} syncId="run">
          <CartesianGrid stroke="#e2e8f0" strokeDasharray="3 3" />
          <XAxis dataKey="second" type="number" domain={domain} tickFormatter={seconds} stroke="#64748b" fontSize={12} />
          <YAxis stroke="#64748b" fontSize={12} tickFormatter={(v: number) => `${v}%`} />
          {shading}
          {thresholds?.maxErrorRatePercent != null ? (
            <ReferenceLine y={thresholds.maxErrorRatePercent} stroke={SERIES_COLORS.limit} strokeDasharray="4 4" label={{ value: 'limit', fontSize: 11, fill: SERIES_COLORS.limit, position: 'insideTopRight' }} />
          ) : null}
          <Tooltip labelFormatter={(s) => `${String(s)} s`} formatter={(v) => formatPercent(Number(v))} />
          <Line name="Errors" dataKey="errorRatePercent" stroke={SERIES_COLORS.errors} strokeWidth={2} dot={false} isAnimationActive={false} />
        </LineChart>
      </Chart>

      <details className="rounded-lg border border-slate-200 bg-white">
        <summary className="cursor-pointer px-4 py-2 text-sm font-medium text-slate-700">Show numbers</summary>
        <PointsTable points={points} />
      </details>
    </div>
  )
}

const seconds = (s: number) => `${s}s`

function Chart({ title, description, children }: { title: string; description: string; children: ReactElement }) {
  return (
    <figure className="rounded-lg border border-slate-200 bg-white p-4">
      <figcaption className="mb-2">
        <span className="text-sm font-semibold">{title}</span>
        <span className="ml-2 text-xs text-slate-500">{description}</span>
      </figcaption>
      {/* The table under "Show numbers" carries the same data for screen readers. */}
      <div className="h-56 w-full" aria-hidden>
        <ResponsiveContainer width="100%" height="100%">
          {children}
        </ResponsiveContainer>
      </div>
    </figure>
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
          fill="#10b981"
          fillOpacity={0.15}
          label={{ value: 'capacity', fontSize: 11, fill: '#047857', position: 'insideTop' }}
        />
      ) : null}
      {markers.firstBreach ? (
        <ReferenceArea
          yAxisId={yAxisId}
          x1={markers.firstBreach.startSecond}
          x2={markers.firstBreach.startSecond + markers.firstBreach.seconds}
          fill="#ef4444"
          fillOpacity={0.12}
          label={{ value: 'breach', fontSize: 11, fill: '#b91c1c', position: 'insideTop' }}
        />
      ) : null}
    </>
  )
}

function PointsTable({ points }: { points: readonly RunPoint[] }) {
  return (
    <div className="max-h-80 overflow-auto border-t border-slate-200">
      <table className="w-full text-right text-xs tabular-nums">
        <caption className="sr-only">Per-second numbers of the run</caption>
        <thead className="sticky top-0 bg-slate-50 text-slate-600">
          <tr>
            <th scope="col" className="px-3 py-1.5">Second</th>
            <th scope="col" className="px-3 py-1.5">Users</th>
            <th scope="col" className="px-3 py-1.5">Requests/s</th>
            <th scope="col" className="px-3 py-1.5">p50</th>
            <th scope="col" className="px-3 py-1.5">p95</th>
            <th scope="col" className="px-3 py-1.5">p99</th>
            <th scope="col" className="px-3 py-1.5">Errors</th>
          </tr>
        </thead>
        <tbody>
          {points.map((p) => (
            <tr key={p.second} className="border-t border-slate-100">
              <th scope="row" className="px-3 py-1 font-normal">{p.second}</th>
              <td className="px-3 py-1">{p.activeVirtualUsers}</td>
              <td className="px-3 py-1">{p.requests}</td>
              <td className="px-3 py-1">{formatMs(p.p50Ms)}</td>
              <td className="px-3 py-1">{formatMs(p.p95Ms)}</td>
              <td className="px-3 py-1">{formatMs(p.p99Ms)}</td>
              <td className="px-3 py-1">{formatPercent(p.errorRatePercent)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
