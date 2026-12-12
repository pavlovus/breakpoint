import { CartesianGrid, Line, LineChart, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { LoadStage } from '../api/types'
import { CAPS } from './form'
import { formatDuration, loadProfilePoints, peakVirtualUsers, totalDurationSeconds } from './loadProfile'

/** Live preview of the stages (FR-04 AC4): virtual users over time, exactly as the agent will ramp them. */
export function LoadProfileChart({ stages }: { stages: readonly LoadStage[] }) {
  const points = loadProfilePoints(stages)
  const total = totalDurationSeconds(stages)
  const peak = peakVirtualUsers(stages)

  return (
    <figure>
      <div className="h-48 w-full" aria-hidden>
        <ResponsiveContainer width="100%" height="100%">
          <LineChart data={points} margin={{ top: 8, right: 16, bottom: 4, left: -8 }}>
            <CartesianGrid stroke="#e2e8f0" strokeDasharray="3 3" />
            <XAxis dataKey="t" type="number" domain={[0, Math.max(total, 1)]} tickFormatter={(t: number) => `${t}s`} stroke="#64748b" fontSize={12} />
            <YAxis allowDecimals={false} domain={[0, Math.max(peak, 1)]} stroke="#64748b" fontSize={12} />
            {peak > CAPS.maxVirtualUsers ? <ReferenceLine y={CAPS.maxVirtualUsers} stroke="#dc2626" strokeDasharray="4 4" label={{ value: 'cap', fontSize: 11, fill: '#dc2626' }} /> : null}
            <Tooltip formatter={(v) => [`${String(v)} VUs`, 'Virtual users']} labelFormatter={(t) => `${String(t)} s`} />
            <Line type="linear" dataKey="vus" stroke="#ea580c" strokeWidth={2} dot={{ r: 3 }} isAnimationActive={false} />
          </LineChart>
        </ResponsiveContainer>
      </div>
      <figcaption className="mt-2 text-sm text-slate-600">
        Ramps to <strong>{peak}</strong> virtual users over <strong>{formatDuration(total)}</strong> in total.
        {total > CAPS.maxDurationSeconds ? <span className="text-red-700"> Exceeds the {CAPS.maxDurationSeconds} s limit.</span> : null}
      </figcaption>
    </figure>
  )
}
