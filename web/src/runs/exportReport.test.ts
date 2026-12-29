import { describe, expect, it } from 'vitest'
import type { RunReport } from '../api/types'
import { reportFileName, reportMarkdown, type ExportedRun } from './exportReport'

const stats: RunReport['summary']['overall'] = {
  requests: 900, successes: 890, httpErrors: 10, timeouts: 0, connectionErrors: 0, bodyTooLarge: 0, extractionErrors: 0, errors: 10, errorRatePercent: 1.11,
  seconds: 60, averageRequestsPerSecond: 15, maxRequestsPerSecond: 20, peakVirtualUsers: 10,
  p50Ms: 90, p90Ms: 200, p95Ms: 640, p99Ms: 1300, maxMs: 1400, statusCodes: { '200': 890, '500': 10 },
}

const report: RunReport = {
  runId: 'r1', status: 'Completed', verdict: 'Failed', agentSaturated: false, computedAt: '',
  summary: {
    sentence: 'shop.example.com missed p95 under 500 ms from the start.', hasThresholds: true, overall: stats,
    steps: [{ stepIndex: 0, name: 'List | <b>all</b>', method: 'GET', path: '/a?x=1|2', stats }],
    errors: [{ stepIndex: 0, stepName: 'List', kind: 'HttpError', statusCode: 500, count: 10, firstSecond: 4, description: 'HTTP 500' }],
    checks: [{ metric: 'P95LatencyMs', limit: 500, measured: 640, passed: false }],
    windows: [], capacityPoint: null, firstBreach: null, saturation: null, loadModel: 'Closed', arrivals: null,
  },
}

const run: ExportedRun = {
  scenarioName: 'Checkout: v2 / EU', targetOrigin: 'https://shop.example.com', label: 'thanks @someone\n# not a heading', status: 'Completed',
  queuedAt: '2026-12-13T10:00:00Z', startedAt: null, plannedDurationSeconds: 60, peakVirtualUsers: 10, peakArrivalsPerSecond: null,
}

describe('reportMarkdown', () => {
  it('says what the page says', () => {
    const text = reportMarkdown(run, report)

    expect(text).toContain('**Failed: thresholds were breached.** shop.example.com missed p95 under 500 ms from the start.')
    expect(text).toContain('| p95 latency | 640 ms | 500 ms | **over** |')
    expect(text).toContain('| HTTP 500 | List | 10 | 4 s |')
    expect(text).toContain('- Load: up to 10 virtual users')
    expect(text).toContain('closed model')
  })

  it("keeps the user's text from becoming markup or a mention", () => {
    const text = reportMarkdown(run, report)

    expect(text).toContain('| List \\| \\<b\\>all\\</b\\> | GET /a?x=1\\|2 |')
    expect(text).toContain('- Label: thanks @\u200bsomeone \\# not a heading')
    // Every row of the steps table has as many cells as its head.
    const rows = text.split('\n').filter((l) => l.startsWith('| Step |') || l.startsWith('| List '))
    expect(rows.map((r) => r.replaceAll('\\|', '').split('|').length)).toEqual([9, 9])
  })

  it('names the step a limit belongs to and says when nothing was measured', () => {
    const checks: RunReport['summary']['checks'] = [
      { metric: 'P95LatencyMs', limit: 500, measured: 640, passed: false, stepIndex: null, stepName: null },
      { metric: 'P95LatencyMs', limit: 200, measured: 150, passed: true, stepIndex: 0, stepName: 'A|B' },
      { metric: 'P99LatencyMs', limit: 900, measured: 0, passed: false, stepIndex: 1, stepName: 'Pay', noData: true },
    ]
    const text = reportMarkdown(run, { ...report, summary: { ...report.summary, checks } })

    expect(text).toContain('| p95 latency | 640 ms | 500 ms | **over** |')
    expect(text).toContain('| A\\|B: p95 latency | 150 ms | 200 ms | within |')
    expect(text).toContain('| Pay: p99 latency | no requests | 900 ms | **not measured** |')
  })

  it('explains a run without a verdict and leaves out empty parts', () => {
    const text = reportMarkdown(
      { ...run, label: null, status: 'Cancelled' },
      { ...report, verdict: 'Inconclusive', summary: { ...report.summary, checks: [], errors: [], steps: [] } },
    )

    expect(text).toContain('**Inconclusive.**')
    expect(text).toContain('Only a run that completes as planned')
    expect(text).toContain('No errors.')
    expect(text).not.toMatch(/Thresholds|Steps|Label/)
  })
})

describe('reportFileName', () => {
  it('is safe on any file system and keeps letters of any script', () => {
    expect(reportFileName(run)).toBe('breakpoint-checkout-v2-eu-2026-12-13.md')
    expect(reportFileName({ ...run, scenarioName: '../Кошик' })).toBe('breakpoint-кошик-2026-12-13.md')
    expect(reportFileName({ ...run, scenarioName: '///' })).toBe('breakpoint-2026-12-13.md')
  })
})
