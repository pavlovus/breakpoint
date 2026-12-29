import type { ReactElement } from 'react'
import { ReferenceLine, ResponsiveContainer } from 'recharts'

interface LegendItem {
  name: string
  color: string
  dashed?: boolean
  strong?: boolean
}

export function Chart({ title, description, legend, height, children }: { title: string; description: string; legend: LegendItem[]; height: string; children: ReactElement }) {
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
      {/* A table next to the charts carries the same data for screen readers. */}
      {/* The numbers are in the table below the charts. So the charts also turn off accessibilityLayer: it would put
          them into the tab order, where a keyboard user would land on something hidden. */}
      <div className={`${height} w-full print:h-auto`} aria-hidden>
        <ResponsiveContainer width="100%" height="100%">
          {children}
        </ResponsiveContainer>
      </div>
    </figure>
  )
}

/** `extendScale`: keep the limit visible even when every value is far below it. */
export function LimitLine({ y, label, color, extendScale = false }: { y: number; label: string; color: string; extendScale?: boolean }) {
  return (
    <ReferenceLine
      y={y}
      ifOverflow={extendScale ? 'extendDomain' : 'discard'}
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

/** One card for every chart: its title, then each series with its swatch, numbers aligned. */
export function ChartTooltip({ active, payload, label, title, format }: { active?: boolean; payload?: readonly TooltipEntry[]; label?: number | string; title: (label: number) => string; format: (v: number) => string }) {
  if (!active || !payload || payload.length === 0) return null
  return (
    <div className="min-w-36 rounded-lg border border-rule bg-surface/95 px-3 py-2 text-xs shadow-lift backdrop-blur-sm">
      <p className="mb-1.5 font-semibold text-ink tabular-nums">{title(Number(label))}</p>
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
