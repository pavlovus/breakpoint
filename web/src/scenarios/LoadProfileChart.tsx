import { Area, AreaChart, CartesianGrid, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { LoadStage } from '../api/types'
import { CAPS } from './form'
import { formatDuration, loadProfilePoints, peakVirtualUsers, totalDurationSeconds } from './loadProfile'

const axis = { stroke: 'var(--faint)', fontSize: 11, tickLine: false, axisLine: false } as const

/** Live preview of the stages (FR-04 AC4): virtual users over time, exactly as the agent will ramp them. */
export function LoadProfileChart({ stages }: { stages: readonly LoadStage[] }) {
  const points = loadProfilePoints(stages)
  const total = totalDurationSeconds(stages)
  const peak = peakVirtualUsers(stages)

  return (
    <figure>
      <div className="h-48 w-full" aria-hidden>
        <ResponsiveContainer width="100%" height="100%">
          <AreaChart data={points} margin={{ top: 8, right: 8, bottom: 0, left: -16 }}>
            <CartesianGrid stroke="var(--chart-grid)" vertical={false} />
            <XAxis dataKey="t" type="number" domain={[0, Math.max(total, 1)]} tickFormatter={(t: number) => `${t}s`} {...axis} tickMargin={8} />
            <YAxis allowDecimals={false} domain={[0, Math.max(peak, 1)]} {...axis} />
            {peak > CAPS.maxVirtualUsers ? <ReferenceLine y={CAPS.maxVirtualUsers} stroke="var(--fail)" strokeDasharray="4 4" label={{ value: 'cap', position: 'insideTopRight', fontSize: 11, fill: 'var(--fail)' }} /> : null}
            <Tooltip
              formatter={(v) => [`${String(v)} VUs`, 'Virtual users']}
              labelFormatter={(t) => `${String(t)} s`}
              cursor={{ stroke: 'var(--faint)', strokeDasharray: '3 3' }}
              contentStyle={{ background: 'var(--surface)', border: '1px solid var(--rule)', borderRadius: 10, boxShadow: 'var(--shadow-lift)', fontSize: 12, padding: '8px 12px' }}
              labelStyle={{ color: 'var(--muted)', marginBottom: 2 }}
              itemStyle={{ color: 'var(--ink)', padding: 0 }}
            />
            <Area type="linear" dataKey="vus" stroke="var(--ink)" strokeWidth={2} fill="var(--ink)" fillOpacity={0.06} dot={{ r: 3, fill: 'var(--surface)', strokeWidth: 2 }} activeDot={{ r: 4.5, strokeWidth: 0, fill: 'var(--ink)' }} isAnimationActive={false} />
          </AreaChart>
        </ResponsiveContainer>
      </div>
      <figcaption className="mt-3 text-sm text-ink-soft">
        Ramps to <strong className="font-semibold text-ink tabular-nums">{peak}</strong> virtual users over <strong className="font-semibold text-ink tabular-nums">{formatDuration(total)}</strong> in total.
        {total > CAPS.maxDurationSeconds ? <span className="font-medium text-fail"> Exceeds the {CAPS.maxDurationSeconds} s limit.</span> : null}
      </figcaption>
    </figure>
  )
}
