import { CartesianGrid } from 'recharts'

/** The same colour for the same series everywhere (§12.2); CSS variables, so the dark theme recolours the charts. */
export const SERIES_COLORS = {
  rps: 'var(--chart-rps)',
  vus: 'var(--chart-vus)',
  p50: 'var(--chart-p50)',
  p95: 'var(--chart-p95)',
  p99: 'var(--chart-p99)',
  errors: 'var(--chart-errors)',
  limit: 'var(--signal)',
} as const

export const axis = { stroke: 'var(--faint)', fontSize: 11, tickLine: false, axisLine: false } as const
export const grid = <CartesianGrid stroke="var(--chart-grid)" vertical={false} />
export const cursor = { stroke: 'var(--faint)', strokeDasharray: '3 3' }
