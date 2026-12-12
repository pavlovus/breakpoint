import { describe, expect, it } from 'vitest'
import type { RunPoint } from '../api/types'
import { mergePoints } from './live'

const p = (second: number, requests = 10): RunPoint => ({
  second, activeVirtualUsers: 1, requests, errors: 0, errorRatePercent: 0, p50Ms: 1, p95Ms: 2, p99Ms: 3, maxMs: 4,
})

describe('mergePoints', () => {
  it('appends the next second', () => {
    expect(mergePoints([p(0), p(1)], [p(2)]).map((x) => x.second)).toEqual([0, 1, 2])
  })

  it('merges a late join: history plus the points that streamed in meanwhile, without duplicates', () => {
    const streamed = [p(5), p(6)]
    const history = [p(0), p(1), p(2), p(3), p(4), p(5)]
    expect(mergePoints(streamed, history).map((x) => x.second)).toEqual([0, 1, 2, 3, 4, 5, 6])
  })

  it('sorts out-of-order arrivals and lets the newer copy of a second win', () => {
    const merged = mergePoints([p(0), p(2, 10)], [p(1), p(2, 99)])
    expect(merged.map((x) => x.second)).toEqual([0, 1, 2])
    expect(merged[2]?.requests).toBe(99)
  })

  it('replaces a resent last second instead of appending it twice', () => {
    expect(mergePoints([p(0), p(1, 10)], [p(1, 12)]).map((x) => [x.second, x.requests])).toEqual([[0, 10], [1, 12]])
  })

  it('keeps everything when nothing arrives and never mutates its input', () => {
    const existing = [p(0)]
    const merged = mergePoints(existing, [])
    expect(merged).toEqual(existing)
    expect(merged).not.toBe(existing)
    mergePoints(existing, [p(1)])
    expect(existing).toHaveLength(1)
  })
})
