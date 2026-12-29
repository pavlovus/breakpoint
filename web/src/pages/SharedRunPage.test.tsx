import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { RunReport, SharedRun } from '../api/types'
import { routes } from '../routes'
import { stubFetch } from '../test/fetchStub'

const token = 'bps_' + 'A'.repeat(43)

const stats = {
  requests: 1000, successes: 1000, httpErrors: 0, timeouts: 0, connectionErrors: 0, bodyTooLarge: 0, extractionErrors: 0, errors: 0, errorRatePercent: 0,
  seconds: 60, averageRequestsPerSecond: 16.7, maxRequestsPerSecond: 20, peakVirtualUsers: 10,
  p50Ms: 90, p90Ms: 200, p95Ms: 240, p99Ms: 300, maxMs: 400, statusCodes: { '200': 1000 },
}

const report: RunReport = {
  runId: 'r1', status: 'Completed', verdict: 'Passed', agentSaturated: false, computedAt: '2026-12-13T10:02:00Z',
  summary: {
    sentence: 'shop.example.com handled up to 10 virtual users with p95 under 500 ms.',
    hasThresholds: true, overall: stats,
    steps: [{ stepIndex: 0, name: 'List', method: 'GET', path: '/api/products', stats }],
    errors: [], checks: [{ metric: 'P95LatencyMs', limit: 500, measured: 240, passed: true }],
    windows: [], capacityPoint: null, firstBreach: null, saturation: null, loadModel: 'Closed', arrivals: null,
  },
}

const shared: SharedRun = {
  scenarioName: 'Slowshop smoke', targetOrigin: 'https://shop.example.com', label: 'abc123', status: 'Completed', verdict: 'Passed',
  queuedAt: '2026-12-13T10:00:00Z', startedAt: '2026-12-13T10:00:01Z', endedAt: '2026-12-13T10:01:01Z',
  plannedDurationSeconds: 60, peakVirtualUsers: 10, peakArrivalsPerSecond: null, thresholds: { p95LatencyMs: 500, p99LatencyMs: null, maxErrorRatePercent: null },
  report,
  series: [{ second: 0, activeVirtualUsers: 10, requests: 16, errors: 0, errorRatePercent: 0, p50Ms: 90, p95Ms: 240, p99Ms: 300, maxMs: 400 }],
}

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={createMemoryRouter(routes, { initialEntries: [path] })} />
    </QueryClientProvider>,
  )
}

describe('SharedRunPage', () => {
  beforeEach(() => {
    vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} })
  })

  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('shows the report without a session', async () => {
    // No /api/auth/me route: the stub answers 404 there, and a signed-in-only page would never render.
    const fetch = stubFetch({ [`/api/shared/${token}`]: { status: 200, body: shared } })

    renderAt(`/r/${token}`)

    expect(await screen.findByRole('heading', { name: 'Slowshop smoke' })).toBeTruthy()
    expect(screen.getByRole('heading', { name: 'Passed: the thresholds held' })).toBeTruthy()
    expect(screen.getByText(report.summary.sentence)).toBeTruthy()
    expect(screen.getByRole('region', { name: 'Charts' })).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Sign out' })).toBeNull()
    expect(fetch.mock.calls.map(([url]) => url)).not.toContain('/api/auth/me')
  })

  it('downloads the report as Markdown', async () => {
    stubFetch({ [`/api/shared/${token}`]: { status: 200, body: shared } })
    let blob: Blob | undefined
    vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL: (b: Blob) => { blob = b; return 'blob:x' }, revokeObjectURL: () => {} }))
    let fileName = ''
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { fileName = this.download })

    renderAt(`/r/${token}`)
    fireEvent.click(await screen.findByRole('button', { name: 'Download Markdown' }))
    click.mockRestore()

    expect(fileName).toBe('breakpoint-slowshop-smoke-2026-12-13.md')
    const text = await blob!.text()
    expect(text).toContain('# Slowshop smoke')
    // The file may travel further than the link: the token must not be in it.
    expect(text).not.toContain(token)
  })

  describe('while the run is active', () => {
    const running: SharedRun = { ...shared, status: 'Running', verdict: null, endedAt: null, report: null }

    beforeEach(() => { vi.useFakeTimers({ shouldAdvanceTime: true }) })
    afterEach(() => { vi.useRealTimers() })

    it('follows the run to its report and then stops asking', async () => {
      let current = running
      const fetch = stubFetch({ [`/api/shared/${token}`]: () => ({ status: 200, body: current }) })

      renderAt(`/r/${token}`)
      expect(await screen.findByRole('region', { name: 'Live charts' })).toBeTruthy()
      expect(screen.getByText('p95 this second')).toBeTruthy()
      expect(screen.queryByRole('button', { name: 'Download Markdown' })).toBeNull()

      current = shared
      await act(() => vi.advanceTimersByTimeAsync(5100))
      expect(await screen.findByText(report.summary.sentence)).toBeTruthy()
      const calls = fetch.mock.calls.length
      await act(() => vi.advanceTimersByTimeAsync(20_000))
      expect(fetch.mock.calls.length).toBe(calls)
    })

    it('keeps the numbers through a failed refresh, and drops them when the link is revoked', async () => {
      let answer: { status: number; body?: unknown } = { status: 200, body: running }
      const fetch = stubFetch({ [`/api/shared/${token}`]: () => answer })

      renderAt(`/r/${token}`)
      await screen.findByRole('region', { name: 'Live charts' })
      answer = { status: 503 }
      await act(() => vi.advanceTimersByTimeAsync(5100))
      expect(await screen.findByText(/Trying again in a few seconds/)).toBeTruthy()
      expect(screen.getByRole('region', { name: 'Live charts' })).toBeTruthy()

      answer = { status: 404 }
      await act(() => vi.advanceTimersByTimeAsync(5100))
      expect(await screen.findByText(/This link doesn.t work: it was revoked/)).toBeTruthy()
      expect(screen.queryByRole('region', { name: 'Live charts' })).toBeNull()
      const calls = fetch.mock.calls.length
      await act(() => vi.advanceTimersByTimeAsync(20_000))
      expect(fetch.mock.calls.length).toBe(calls)
    })
  })

  it('explains a revoked or unknown link', async () => {
    stubFetch({})

    renderAt(`/r/${token}`)

    expect(await screen.findByText(/This link doesn.t work: it was revoked/)).toBeTruthy()
  })
})
