import { describe, expect, it } from 'vitest'
import type { RunStatus } from '../api/types'
import { elapsedSeconds, endReason, isTerminal } from './status'

describe('run status helpers', () => {
  it('knows which statuses are final', () => {
    const final: RunStatus[] = ['Completed', 'Failed', 'Cancelled', 'TimedOut']
    const active: RunStatus[] = ['Queued', 'Assigned', 'Running']
    expect(final.every(isTerminal)).toBe(true)
    expect(active.some(isTerminal)).toBe(false)
  })

  it('counts elapsed time from start to end, or to now while running, and never below zero', () => {
    const start = '2026-12-13T10:00:00Z'
    expect(elapsedSeconds({ startedAt: null, endedAt: null }, Date.parse(start))).toBeNull()
    expect(elapsedSeconds({ startedAt: start, endedAt: null }, Date.parse('2026-12-13T10:01:05.900Z'))).toBe(65)
    expect(elapsedSeconds({ startedAt: start, endedAt: '2026-12-13T10:00:30Z' }, Date.parse('2026-12-14T00:00:00Z'))).toBe(30)
    expect(elapsedSeconds({ startedAt: start, endedAt: null }, Date.parse('2026-12-13T09:59:00Z'))).toBe(0)
  })

  it('explains how a run ended', () => {
    expect(endReason({ status: 'Failed', failureReason: 'AgentLost', error: null })).toMatch(/stopped reporting/)
    expect(endReason({ status: 'Failed', failureReason: 'AgentError', error: 'Blocked address' })).toBe('Blocked address')
    expect(endReason({ status: 'Completed', failureReason: null, error: null })).toBeNull()
  })
})
