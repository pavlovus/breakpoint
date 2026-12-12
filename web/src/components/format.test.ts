import { describe, expect, it } from 'vitest'
import { formatMs } from './format'

describe('formatMs', () => {
  it('writes latencies for people', () => {
    expect(formatMs(4.2)).toBe('4.2 ms')
    expect(formatMs(480.4)).toBe('480 ms')
    expect(formatMs(999.6)).toBe('1.00 s')
    expect(formatMs(1940)).toBe('1.94 s')
  })
})
