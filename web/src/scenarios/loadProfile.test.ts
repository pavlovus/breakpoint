import { describe, expect, it } from 'vitest'
import { formatDuration, loadProfilePoints, peakVirtualUsers, totalDurationSeconds } from './loadProfile'

describe('load profile', () => {
  const stages = [
    { durationSeconds: 30, targetVirtualUsers: 20 }, // ramp 0 → 20
    { durationSeconds: 60, targetVirtualUsers: 20 }, // hold
    { durationSeconds: 30, targetVirtualUsers: 60 }, // ramp 20 → 60
    { durationSeconds: 15, targetVirtualUsers: 0 }, //  ramp down
  ]

  it('starts at zero and puts a corner at the end of every stage', () => {
    expect(loadProfilePoints(stages)).toEqual([
      { t: 0, vus: 0 },
      { t: 30, vus: 20 },
      { t: 90, vus: 20 },
      { t: 120, vus: 60 },
      { t: 135, vus: 0 },
    ])
  })

  it('sums the duration and finds the peak', () => {
    expect(totalDurationSeconds(stages)).toBe(135)
    expect(peakVirtualUsers(stages)).toBe(60)
  })

  it('treats half-typed (NaN) inputs as zero instead of breaking the chart', () => {
    const points = loadProfilePoints([{ durationSeconds: Number.NaN, targetVirtualUsers: 10 }, { durationSeconds: 20, targetVirtualUsers: Number.NaN }])
    expect(points).toEqual([{ t: 0, vus: 0 }, { t: 0, vus: 10 }, { t: 20, vus: 0 }])
    expect(totalDurationSeconds([{ durationSeconds: Number.NaN, targetVirtualUsers: 1 }])).toBe(0)
  })

  it('formats durations for people', () => {
    expect(formatDuration(45)).toBe('45 s')
    expect(formatDuration(120)).toBe('2 min')
    expect(formatDuration(135)).toBe('2 min 15 s')
  })
})
