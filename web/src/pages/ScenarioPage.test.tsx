import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Scenario } from '../api/types'
import { routes } from '../routes'
import { defaultDefinition } from '../scenarios/form'
import { stubFetch } from '../test/fetchStub'

const scenario: Scenario = {
  id: 's1',
  projectId: 'p1',
  targetId: 't1',
  name: 'Browse',
  version: 3,
  createdAt: '2026-12-11T10:00:00Z',
  updatedAt: '2026-12-11T10:00:00Z',
  totalDurationSeconds: 90,
  peakVirtualUsers: 10,
  definition: defaultDefinition(),
}

const target = {
  id: 't1', projectId: 'p1', origin: 'https://shop.example.com', status: 'Verified', verifiedAt: null,
  verificationExpiresAt: null, lastVerificationAttemptAt: null, lastVerificationError: null,
  verification: { fileUrl: '', fileContent: '' },
}

function renderEditor() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createMemoryRouter(routes, { initialEntries: ['/scenarios/s1'] })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  )
}

describe('ScenarioPage', () => {
  beforeEach(() => {
    // Recharts' ResponsiveContainer needs ResizeObserver, which jsdom doesn't have.
    vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} })
    document.cookie = 'XSRF-TOKEN=t; path=/'
  })

  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  function stubApi(onPut?: (body: unknown) => void) {
    return stubFetch({
      '/api/auth/me': { status: 200, body: { id: 'u', email: 'u@x.y', displayName: 'U', roles: ['User'] } },
      'GET /api/scenarios/s1': { status: 200, body: scenario },
      '/api/projects/p1/targets': { status: 200, body: [target] },
      'PUT /api/scenarios/s1': (init) => {
        const body = JSON.parse(String(init?.body)) as Record<string, unknown>
        onPut?.(body)
        return { status: 200, body: { ...scenario, version: 4 } }
      },
    })
  }

  it('previews the load profile and updates it while typing', async () => {
    stubApi()
    renderEditor()

    expect((await screen.findByText(/Ramps to/)).textContent).toContain('10 virtual users over 1 min 30 s')

    fireEvent.input(screen.getByLabelText('Stage 2 virtual users'), { target: { value: '40' } })

    await waitFor(() => expect(screen.getByText(/Ramps to/).textContent).toContain('40 virtual users'))
  })

  it('blocks saving a path that would leave the origin', async () => {
    const fetch = stubApi()
    renderEditor()

    fireEvent.input(await screen.findByDisplayValue('/'), { target: { value: '//evil.example' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))

    expect(await screen.findByText(/cannot change the origin/)).toBeDefined()
    expect(fetch.mock.calls.some(([, init]) => init?.method === 'PUT')).toBe(false)
  })

  it('saves with the version it was loaded at', async () => {
    let sent: Record<string, unknown> | undefined
    stubApi((body) => (sent = body as Record<string, unknown>))
    renderEditor()

    fireEvent.input(await screen.findByLabelText('Scenario name'), { target: { value: 'Browse v2' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))

    await waitFor(() => expect(sent).toBeDefined())
    expect(sent).toMatchObject({ name: 'Browse v2', targetId: 't1', version: 3 })
  })
})
