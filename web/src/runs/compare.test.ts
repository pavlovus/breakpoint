import { describe, expect, it } from 'vitest'
import type { MetricChange } from '../api/types'
import { changeTone, formatChange, formatMetricValue } from './compare'

const change = (patch: Partial<MetricChange>): MetricChange => ({
  metric: 'P95Ms', baseline: 100, current: 100, changePercent: 0, regression: false, improvement: false, ...patch,
})

describe('compare formatting', () => {
  it('signs changes and names the undefined ones', () => {
    expect(formatChange(change({ changePercent: 15 }))).toBe('+15 %')
    expect(formatChange(change({ changePercent: -20.5 }))).toBe('−20.5 %')
    expect(formatChange(change({ changePercent: 0 }))).toBe('±0 %')
    expect(formatChange(change({ baseline: 0, current: 0.5, changePercent: null }))).toBe('new')
    expect(formatChange(change({ baseline: 0, current: 0, changePercent: null }))).toBe('—')
  })

  it('reads the verdict of a change from the server, not from its sign', () => {
    // Fewer requests per second is worse even though the number went down.
    expect(changeTone(change({ metric: 'RequestsPerSecond', changePercent: -20, regression: true }))).toBe('worse')
    expect(changeTone(change({ changePercent: -20, improvement: true }))).toBe('better')
    expect(changeTone(change({ changePercent: 8 }))).toBe('same')
  })

  it('formats each metric in its own unit', () => {
    expect(formatMetricValue('P95Ms', 1900)).toBe('1.90 s')
    expect(formatMetricValue('ErrorRatePercent', 0.5)).toBe('0.5 %')
    expect(formatMetricValue('RequestsPerSecond', 120)).toBe('120')
  })
})
