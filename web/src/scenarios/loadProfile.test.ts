import { describe, expect, it } from 'vitest'
import { formatDuration, loadProfilePoints, peakLoad, peakTarget, totalDurationSeconds } from './loadProfile'

describe('load profile', () => {
  const stages = [
    { durationSeconds: 30, targetVirtualUsers: 20, targetArrivalsPerSecond: 7 }, // ramp 0 → 20
    { durationSeconds: 60, targetVirtualUsers: 20, targetArrivalsPerSecond: 0 }, // hold
    { durationSeconds: 30, targetVirtualUsers: 60, targetArrivalsPerSecond: 0 }, // ramp 20 → 60
    { durationSeconds: 15, targetVirtualUsers: 0, targetArrivalsPerSecond: 0 }, //  ramp down
  ]

  it('starts at zero and puts a corner at the end of every stage', () => {
    expect(loadProfilePoints(stages, 'Closed')).toEqual([
      { t: 0, load: 0 },
      { t: 30, load: 20 },
      { t: 90, load: 20 },
      { t: 120, load: 60 },
      { t: 135, load: 0 },
    ])
  })

  it('sums the duration and finds the peak', () => {
    expect(totalDurationSeconds(stages)).toBe(135)
    expect(peakTarget(stages, 'Closed')).toBe(60)
    expect(peakTarget(stages, 'Open')).toBe(7)
  })

  it('treats half-typed (NaN) inputs as zero instead of breaking the chart', () => {
    const points = loadProfilePoints([{ durationSeconds: Number.NaN, targetVirtualUsers: 10, targetArrivalsPerSecond: 0 }, { durationSeconds: 20, targetVirtualUsers: Number.NaN, targetArrivalsPerSecond: 0 }], 'Closed')
    expect(points).toEqual([{ t: 0, load: 0 }, { t: 0, load: 10 }, { t: 20, load: 0 }])
    expect(totalDurationSeconds([{ durationSeconds: Number.NaN, targetVirtualUsers: 1, targetArrivalsPerSecond: 0 }])).toBe(0)
  })

  it('draws the arrival rate in the open model', () => {
    expect(loadProfilePoints(stages, 'Open').map((p) => p.load)).toEqual([0, 7, 0, 0, 0])
  })

  it('names the planned load of a run', () => {
    expect(peakLoad({ peakVirtualUsers: 60, peakArrivalsPerSecond: null })).toBe('up to 60 virtual users')
    expect(peakLoad({ peakVirtualUsers: 0, peakArrivalsPerSecond: 40 })).toBe('up to 40 new users/s')
  })

  it('formats durations for people', () => {
    expect(formatDuration(45)).toBe('45 s')
    expect(formatDuration(120)).toBe('2 min')
    expect(formatDuration(135)).toBe('2 min 15 s')
  })
})
