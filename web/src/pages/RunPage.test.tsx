import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Run, RunPoint, RunReport, ScenarioDefinition } from '../api/types'
import { routes } from '../routes'
import { stubFetch } from '../test/fetchStub'

// A stand-in for the SignalR connection: records handlers so a test can push events like the server does.
const hub = vi.hoisted(() => {
  const handlers = new Map<string, (...args: unknown[]) => void>()
  const connection = {
    on: (name: string, handler: (...args: unknown[]) => void) => handlers.set(name, handler),
    onreconnecting: () => {},
    onreconnected: () => {},
    onclose: () => {},
    start: vi.fn(async () => {}),
    stop: vi.fn(async () => {}),
    invoke: vi.fn(async () => {}),
  }
  return { handlers, connection, push: (name: string, ...args: unknown[]) => handlers.get(name)?.(...args) }
})

vi.mock('@microsoft/signalr', () => ({
  LogLevel: { Warning: 3 },
  HubConnectionBuilder: class {
    withUrl() { return this }
    withAutomaticReconnect() { return this }
    configureLogging() { return this }
    build() { return hub.connection }
  },
}))

const baseRun: Run = {
  id: 'r1', projectId: 'p1', scenarioId: 's1', scenarioName: 'Slowshop smoke', targetOrigin: 'https://shop.example.com',
  status: 'Running', cancelRequested: false, trigger: 'Manual', label: 'abc123', queuedAt: '2026-12-13T10:00:00Z',
  startedAt: '2026-12-13T10:00:01Z', endedAt: null, plannedDurationSeconds: 120, peakVirtualUsers: 60, peakArrivalsPerSecond: null,
  failureReason: null, error: null, agentSaturated: false, verdict: null, isBaseline: false,
}

const scenario: ScenarioDefinition = {
  steps: [
    { name: 'List', method: 'GET', path: '/api/products', headers: [], body: null, expectedStatus: null, thinkTimeMs: 0, extract: [] },
    { name: 'Search', method: 'GET', path: '/api/products/search?q=a', headers: [], body: null, expectedStatus: null, thinkTimeMs: 0, extract: [] },
  ],
  loadModel: 'Closed',
    stages: [{ durationSeconds: 120, targetVirtualUsers: 60, targetArrivalsPerSecond: 0 }],
  requestTimeoutSeconds: 10,
  thresholds: { p95LatencyMs: 500, p99LatencyMs: null, maxErrorRatePercent: 1 },
}

const point = (second: number): RunPoint => ({
  second, activeVirtualUsers: 10, requests: 40, errors: 0, errorRatePercent: 0, p50Ms: 80, p95Ms: 120, p99Ms: 150, maxMs: 200,
})

const stats = (p95Ms: number) => ({
  requests: 1000, successes: 990, httpErrors: 10, timeouts: 0, connectionErrors: 0, bodyTooLarge: 0, extractionErrors: 0, errors: 10, errorRatePercent: 1,
  seconds: 120, averageRequestsPerSecond: 8.3, maxRequestsPerSecond: 20, peakVirtualUsers: 60,
  p50Ms: 90, p90Ms: 300, p95Ms, p99Ms: 900, maxMs: 1200, statusCodes: { '200': 990, '503': 10 },
})

const report: RunReport = {
  runId: 'r1', status: 'Completed', verdict: 'Failed', agentSaturated: false, computedAt: '2026-12-13T10:02:00Z',
  summary: {
    sentence: 'shop.example.com handled up to ~40 virtual users (~160 req/s) with p95 under 500 ms and at most 1 % errors.',
    hasThresholds: true,
    overall: stats(640),
    steps: [
      { stepIndex: 1, name: 'Search', method: 'GET', path: '/api/products/search?q=a', stats: stats(1900) },
      { stepIndex: 0, name: 'List', method: 'GET', path: '/api/products', stats: stats(110) },
    ],
    errors: [{ stepIndex: 1, stepName: 'Search', kind: 'HttpError', statusCode: 503, count: 10, firstSecond: 95, description: 'HTTP 503' }],
    checks: [
      { metric: 'P95LatencyMs', limit: 500, measured: 640, passed: false },
      { metric: 'ErrorRatePercent', limit: 1, measured: 1, passed: true },
      { metric: 'P95LatencyMs', limit: 1000, measured: 1900, passed: false, stepIndex: 1, stepName: 'Search' },
    ],
    windows: [],
    capacityPoint: null,
    firstBreach: null,
    saturation: null, loadModel: 'Closed', arrivals: null,
  },
}

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  )
  return router
}

const me = { status: 200, body: { id: 'u', email: 'u@x.y', displayName: 'U', roles: ['User'] } }

describe('RunPage', () => {
  beforeEach(() => {
    vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} })
    document.cookie = 'XSRF-TOKEN=t; path=/'
    hub.handlers.clear()
  })

  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
    vi.clearAllMocks()
  })

  it('shows the report of an ended run: verdict and sentence first, then thresholds, steps and errors', async () => {
    stubFetch({
      '/api/auth/me': me,
      '/api/runs/r1': { status: 200, body: { ...baseRun, status: 'Completed', endedAt: '2026-12-13T10:02:01Z', verdict: 'Failed' } },
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [point(0), point(1)] },
      '/api/runs/r1/report': { status: 200, body: report },
    })

    renderAt('/runs/r1')

    expect(await screen.findByRole('heading', { name: 'Failed: thresholds were breached' })).toBeTruthy()
    expect(screen.getByText(report.summary.sentence)).toBeTruthy()
    const thresholds = screen.getByRole('list', { name: 'Thresholds' })
    expect(within(thresholds).getByText('640 ms')).toBeTruthy()
    expect(within(thresholds).queryByText('Search')).toBeNull()
    const stepLimit = within(screen.getByRole('list', { name: 'Limits of single steps' })).getByRole('listitem')
    expect(stepLimit.textContent).toBe('Search p95 latency1.90 s over 1.00 s')
    const steps = screen.getByRole('table', { name: 'Steps, slowest first' })
    const rows = within(steps).getAllByRole('row').slice(1)
    expect(rows[0]?.textContent).toContain('Search')
    expect(within(screen.getByRole('table', { name: 'Errors' })).getByText('HTTP 503')).toBeTruthy()
    expect(screen.getByText('2 min of 2 min')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Stop run' })).toBeNull()
    // An ended run does not open a live connection.
    expect(hub.connection.start).not.toHaveBeenCalled()
  })

  it('joins the run live, appends pushed seconds, and switches to the report when the run ends', async () => {
    let status: Run = baseRun
    stubFetch({
      '/api/auth/me': me,
      '/api/runs/r1': () => ({ status: 200, body: status }),
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [point(0)] },
      '/api/runs/r1/report': { status: 200, body: report },
    })

    renderAt('/runs/r1')
    await waitFor(() => expect(hub.connection.invoke).toHaveBeenCalledWith('JoinRun', 'r1'))
    await screen.findByText('Live — updates every second.')

    act(() => hub.push('RunPoint', 'r1', point(1), [{ stepIndex: 1, requests: 17, p95Ms: 430 }]))
    const live = await screen.findByRole('table', { name: 'Steps in the last second' })
    expect(within(live).getByText('Search')).toBeTruthy()
    expect(within(live).getByText('430 ms')).toBeTruthy()
    fireEvent.click(screen.getByText('Show numbers'))
    expect(within(screen.getByRole('table', { name: 'Per-second numbers of the run' })).getAllByRole('row')).toHaveLength(3)

    status = { ...baseRun, status: 'Completed', endedAt: '2026-12-13T10:02:01Z', verdict: 'Failed' }
    act(() => hub.push('RunStatusChanged', status))

    expect(await screen.findByRole('heading', { name: 'Failed: thresholds were breached' })).toBeTruthy()
    await waitFor(() => expect(hub.connection.stop).toHaveBeenCalled())
  })

  it('reads the whole series again when the run ends, so seconds whose push was lost still reach the chart', async () => {
    let status: Run = baseRun
    let stored = [point(0)]
    stubFetch({
      '/api/auth/me': me,
      '/api/runs/r1': () => ({ status: 200, body: status }),
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': () => ({ status: 200, body: stored }),
      '/api/runs/r1/report': { status: 200, body: report },
    })

    renderAt('/runs/r1')
    await screen.findByText('Live — updates every second.')
    // Seconds 1 and 2 were stored, but their live pushes never arrived; only the end did.
    stored = [point(0), point(1), point(2)]
    status = { ...baseRun, status: 'Completed', endedAt: '2026-12-13T10:02:01Z', verdict: 'Failed' }
    act(() => hub.push('RunStatusChanged', status))

    await screen.findByRole('heading', { name: 'Failed: thresholds were breached' })
    fireEvent.click(screen.getByText('Show numbers'))
    await waitFor(() =>
      expect(within(screen.getByRole('table', { name: 'Per-second numbers of the run' })).getAllByRole('row')).toHaveLength(4),
    )
  })

  it('marks a completed run as its scenario\'s baseline', async () => {
    const ended = { ...baseRun, status: 'Completed', endedAt: '2026-12-13T10:02:01Z', verdict: 'Passed' }
    const fetch = stubFetch({
      '/api/auth/me': me,
      '/api/runs/r1': { status: 200, body: ended },
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [point(0)] },
      '/api/runs/r1/report': { status: 200, body: { ...report, verdict: 'Passed' } },
      'GET /api/runs/r1/baseline': { status: 404 },
      'POST /api/runs/r1/baseline': { status: 200, body: { ...ended, isBaseline: true } },
    })

    renderAt('/runs/r1')
    fireEvent.click(await screen.findByRole('button', { name: 'Mark as baseline' }))

    expect(await screen.findByText('Baseline of this scenario')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Mark as baseline' })).toBeNull()
    expect(fetch.mock.calls.some(([url, init]) => url === '/api/runs/r1/baseline' && init?.method === 'POST')).toBe(true)
  })

  it('links an ended run to the comparison with its scenario\'s baseline', async () => {
    stubFetch({
      '/api/auth/me': me,
      '/api/runs/r1': { status: 200, body: { ...baseRun, status: 'Cancelled', endedAt: '2026-12-13T10:01:00Z', verdict: 'Inconclusive' } },
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [point(0)] },
      '/api/runs/r1/report': { status: 200, body: { ...report, status: 'Cancelled', verdict: 'Inconclusive' } },
      '/api/runs/r1/baseline': { status: 200, body: { ...baseRun, id: 'b0', status: 'Completed', label: 'v1.2', isBaseline: true } },
    })

    renderAt('/runs/r1')

    const link = await screen.findByRole('link', { name: /Compare with the baseline .*v1\.2/ })
    expect(link.getAttribute('href')).toBe('/runs/b0/compare/r1')
    // Only a completed run can become the baseline.
    expect(screen.queryByRole('button', { name: 'Mark as baseline' })).toBeNull()
  })

  it('links an ended run to its target telemetry when the target has App Insights set', async () => {
    const portal = 'https://portal.azure.com/#blade/Microsoft_OperationsManagementSuite_Workspace/AnalyticsBlade/x'
    stubFetch({
      '/api/auth/me': me,
      '/api/runs/r1': { status: 200, body: { ...baseRun, status: 'Completed', endedAt: '2026-12-13T10:02:01Z', verdict: 'Passed' } },
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [point(0)] },
      '/api/runs/r1/report': { status: 200, body: { ...report, verdict: 'Passed' } },
      '/api/runs/r1/telemetry': { status: 200, body: { url: portal } },
    })

    renderAt('/runs/r1')

    const link = await screen.findByRole('link', { name: /Open target telemetry/ })
    expect(link.getAttribute('href')).toBe(portal)
    expect(link.getAttribute('target')).toBe('_blank')
    expect(link.getAttribute('rel')).toContain('noopener')
  })

  it('creates a share link, shows it once and revokes it after asking', async () => {
    const ended = { ...baseRun, status: 'Completed', endedAt: '2026-12-13T10:02:01Z', verdict: 'Passed' }
    const url = 'https://breakpoint.example/r/bps_' + 'x'.repeat(43)
    const fetch = stubFetch({
      '/api/auth/me': me,
      '/api/runs/r1': { status: 200, body: ended },
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [point(0)] },
      '/api/runs/r1/report': { status: 200, body: { ...report, verdict: 'Passed' } },
      'GET /api/runs/r1/share': { status: 404 },
      'POST /api/runs/r1/share': { status: 201, body: { token: 'bps_x', url, createdAt: '2026-12-13T10:05:00Z' } },
      'DELETE /api/runs/r1/share': { status: 204 },
    })
    const confirm = vi.fn(() => true)
    vi.stubGlobal('confirm', confirm)

    renderAt('/runs/r1')
    fireEvent.click(await screen.findByRole('button', { name: 'Create share link' }))

    expect(await screen.findByText(url)).toBeTruthy()
    expect(screen.getByText(/shown only once/)).toBeTruthy()
    expect(confirm).not.toHaveBeenCalled() // nothing to replace yet

    fireEvent.click(screen.getByRole('button', { name: 'Revoke link' }))

    expect(await screen.findByText('Not shared.')).toBeTruthy()
    expect(screen.queryByText(url)).toBeNull()
    expect(confirm).toHaveBeenCalledTimes(1)
    expect(fetch.mock.calls.some(([u, init]) => u === '/api/runs/r1/share' && init?.method === 'DELETE')).toBe(true)
  })

  it('keeps a link made during the run on the screen when the run ends', async () => {
    const url = 'https://breakpoint.example/r/bps_' + 'x'.repeat(43)
    stubFetch({
      '/api/auth/me': me,
      '/api/runs/r1': { status: 200, body: baseRun },
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [point(0)] },
      '/api/runs/r1/report': { status: 200, body: report },
      'GET /api/runs/r1/share': { status: 404 },
      'POST /api/runs/r1/share': { status: 201, body: { token: 'bps_x', url, createdAt: '2026-12-13T10:01:00Z' } },
    })

    renderAt('/runs/r1')
    fireEvent.click(await screen.findByRole('button', { name: 'Create share link' }))
    await screen.findByText(url)
    act(() => hub.push('RunStatusChanged', { ...baseRun, status: 'Completed', endedAt: '2026-12-13T10:02:01Z', verdict: 'Failed' }))

    expect(await screen.findByText(report.summary.sentence)).toBeTruthy()
    expect(screen.getByText(url)).toBeTruthy()
  })

  it('asks before stopping a run and then cancels it', async () => {
    const fetch = stubFetch({
      '/api/auth/me': me,
      'GET /api/runs/r1': { status: 200, body: baseRun },
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [] },
      'POST /api/runs/r1/cancel': { status: 202, body: { ...baseRun, cancelRequested: true } },
    })

    renderAt('/runs/r1')
    fireEvent.click(await screen.findByRole('button', { name: 'Stop run' }))
    expect(fetch.mock.calls.some(([url, init]) => url === '/api/runs/r1/cancel' && init?.method === 'POST')).toBe(false)
    fireEvent.click(screen.getByRole('button', { name: 'Stop now' }))

    expect(await screen.findByText(/Stopping…/)).toBeTruthy()
    expect(fetch.mock.calls.some(([url, init]) => url === '/api/runs/r1/cancel' && init?.method === 'POST')).toBe(true)
  })

  it('starts a run from the scenario editor and opens it', async () => {
    const target = {
      id: 't1', projectId: 'p1', origin: 'https://shop.example.com', status: 'Verified', verifiedAt: null,
      verificationExpiresAt: null, lastVerificationAttemptAt: null, lastVerificationError: null, verification: { method: 'HttpFile', fileUrl: '', fileContent: '', dnsName: null },
    }
    stubFetch({
      '/api/auth/me': me,
      'GET /api/scenarios/s1': {
        status: 200,
        body: { id: 's1', projectId: 'p1', targetId: 't1', name: 'Slowshop smoke', version: 1, createdAt: '', updatedAt: '', totalDurationSeconds: 120, peakVirtualUsers: 60, peakArrivalsPerSecond: null, definition: scenario },
      },
      '/api/projects/p1/targets': { status: 200, body: [target] },
      'POST /api/scenarios/s1/runs': { status: 201, body: { ...baseRun, status: 'Queued', startedAt: null } },
      'GET /api/runs/r1': { status: 200, body: { ...baseRun, status: 'Queued', startedAt: null } },
      '/api/runs/r1/scenario': { status: 200, body: scenario },
      '/api/runs/r1/series': { status: 200, body: [] },
    })

    const router = renderAt('/scenarios/s1')
    const start = await screen.findByRole('button', { name: 'Start run' })
    await waitFor(() => expect((start as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(start)

    await waitFor(() => expect(router.state.location.pathname).toBe('/runs/r1'))
    expect(await screen.findByText('Waiting for a load agent to pick up the run…')).toBeTruthy()
  })
})
