import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, render, screen, within } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { ComparedRun, MetricChange, RunComparison } from '../api/types'
import { routes } from '../routes'
import { stubFetch } from '../test/fetchStub'

const run = (id: string, label: string): ComparedRun => ({
  id, scenarioName: 'Slowshop smoke', label, queuedAt: '2026-12-13T10:00:00Z', status: 'Completed', verdict: 'Passed',
  isBaseline: id === 'b0', peakVirtualUsers: 60, peakArrivalsPerSecond: null, requests: 12000, sentence: `Sentence of ${label}.`,
})

const same = (metric: MetricChange['metric'], value: number): MetricChange => ({
  metric, baseline: value, current: value, changePercent: 0, regression: false, improvement: false,
})

const comparison: RunComparison = {
  baseline: run('b0', 'v1'),
  current: run('r1', 'v2'),
  sameScenario: true,
  hasRegression: true,
  overall: [same('P50Ms', 80), { metric: 'P95Ms', baseline: 100, current: 300, changePercent: 200, regression: true, improvement: false }],
  steps: [
    { name: 'List', inBaseline: true, inCurrent: true, changes: [same('P95Ms', 100)] },
    { name: 'Search', inBaseline: true, inCurrent: true, changes: [{ metric: 'P95Ms', baseline: 100, current: 300, changePercent: 200, regression: true, improvement: false }] },
    { name: 'Checkout', inBaseline: false, inCurrent: true, changes: null },
  ],
}

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={createMemoryRouter(routes, { initialEntries: [path] })} />
    </QueryClientProvider>,
  )
}

describe('ComparePage', () => {
  beforeEach(() => {
    stubFetch({
      '/api/auth/me': { status: 200, body: { id: 'u', email: 'u@x.y', displayName: 'U', roles: ['User'] } },
      '/api/runs/b0/compare/r1': { status: 200, body: comparison },
    })
  })

  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('leads with the verdict and shows which step got slower', async () => {
    renderAt('/runs/b0/compare/r1')

    expect(await screen.findByRole('heading', { name: 'Slower than the baseline' })).toBeTruthy()
    expect(screen.getByText('Sentence of v1.')).toBeTruthy()
    expect(screen.getByText('Sentence of v2.')).toBeTruthy()
    const steps = screen.getByRole('table', { name: 'Per step' })
    const search = within(steps).getByText('Search').closest('tbody')!
    expect(search.textContent).toContain('+200 %')
    expect(search.textContent).toContain('worse')
    expect(within(steps).getByText('List').closest('tbody')!.textContent).not.toContain('worse')
    expect(within(steps).getByText('only in this run')).toBeTruthy()
    expect(screen.queryByText(/different scenarios/)).toBeNull()
  })
})
