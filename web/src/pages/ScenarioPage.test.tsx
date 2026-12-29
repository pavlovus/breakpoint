import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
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
  peakVirtualUsers: 10, peakArrivalsPerSecond: null,
  definition: defaultDefinition(),
}

const target = {
  id: 't1', projectId: 'p1', origin: 'https://shop.example.com', status: 'Verified', verifiedAt: null,
  verificationExpiresAt: null, lastVerificationAttemptAt: null, lastVerificationError: null,
  verification: { method: 'HttpFile', fileUrl: '', fileContent: '', dnsName: null },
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

  function stubApi(onPut?: (body: unknown) => void, trend: unknown[] = []) {
    return stubFetch({
      '/api/auth/me': { status: 200, body: { id: 'u', email: 'u@x.y', displayName: 'U', roles: ['User'] } },
      'GET /api/scenarios/s1': { status: 200, body: scenario },
      '/api/projects/p1/targets': { status: 200, body: [target] },
      '/api/scenarios/s1/trend': { status: 200, body: trend },
      'PUT /api/scenarios/s1': (init) => {
        const body = JSON.parse(String(init?.body)) as Record<string, unknown>
        onPut?.(body)
        return { status: 200, body: { ...scenario, version: 4 } }
      },
    })
  }

  it('lists the completed runs, newest first, and links to them', async () => {
    const point = {
      runId: 'r1', label: 'build 7', queuedAt: '2026-12-13T10:00:00Z', verdict: 'Passed', isBaseline: true, agentSaturated: false,
      peakVirtualUsers: 60, peakArrivalsPerSecond: null, p95Ms: 212, requestsPerSecond: 80.5, errorRatePercent: 0,
    }
    stubApi(undefined, [point, { ...point, runId: 'r2', label: null, isBaseline: false, verdict: 'Failed', peakVirtualUsers: 0, peakArrivalsPerSecond: 25, p95Ms: 640 }])
    renderEditor()

    const rows = within(await screen.findByRole('table', { name: 'Completed runs' })).getAllByRole('row').slice(1)
    expect(rows).toHaveLength(2)
    expect(rows[0]!.textContent).toContain('25 new users/s')
    expect(within(rows[0]!).getByRole('link').getAttribute('href')).toBe('/runs/r2')
    expect(rows[1]!.textContent).toContain('build 7')
    expect(rows[1]!.textContent).toContain('baseline')
    expect(rows[1]!.textContent).toContain('212 ms')
  })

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

  it('switches to a fixed arrival rate and saves it', async () => {
    let sent: Scenario | undefined
    stubApi((body) => (sent = body as Scenario))
    renderEditor()

    fireEvent.click(await screen.findByRole('radio', { name: /Fixed arrival rate/ }))
    fireEvent.input(await screen.findByLabelText('Stage 2 new users per second'), { target: { value: '25' } })
    await waitFor(() => expect(screen.getByText(/Ramps to/).textContent).toContain('25 new users per second'))
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))

    await waitFor(() => expect(sent).toBeDefined())
    expect(sent!.definition.loadModel).toBe('Open')
    expect(sent!.definition.stages[1]).toEqual({ durationSeconds: 60, targetVirtualUsers: 10, targetArrivalsPerSecond: 25 })
  })

  it('adds a value to extract and sends it', async () => {
    let sent: Scenario | undefined
    stubApi((body) => (sent = body as Scenario))
    renderEditor()

    fireEvent.click(await screen.findByRole('button', { name: 'Extract a value' }))
    fireEvent.input(screen.getByLabelText('Step 1 value 1 name'), { target: { value: 'etag' } })
    fireEvent.change(screen.getByLabelText('Step 1 value 1 source'), { target: { value: 'Header' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))
    expect(await screen.findByText('Enter the name of a response header.')).toBeDefined()

    fireEvent.input(screen.getByLabelText('Step 1 value 1 expression'), { target: { value: 'ETag' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))

    await waitFor(() => expect(sent).toBeDefined())
    expect(sent!.definition.steps[0]!.extract).toEqual([{ name: 'etag', source: 'Header', expression: 'ETag' }])
  })

  describe('secret headers', () => {
    const withHeader = (secretId: string): Scenario => {
      const definition = defaultDefinition()
      definition.steps[0]!.headers = [{ name: 'Authorization', value: '', isSecret: true, secretId }]
      return { ...scenario, definition }
    }

    function stubSecrets(sent: { headers: unknown }[]) {
      stubFetch({
        '/api/auth/me': { status: 200, body: { id: 'u', email: 'u@x.y', displayName: 'U', roles: ['User'] } },
        'GET /api/scenarios/s1': { status: 200, body: withHeader('id-1') },
        '/api/projects/p1/targets': { status: 200, body: [target] },
        'PUT /api/scenarios/s1': (init) => {
          const body = JSON.parse(String(init?.body)) as Scenario
          sent.push({ headers: body.definition.steps[0]!.headers })
          return { status: 200, body: { ...withHeader('id-2'), version: 4 } }
        },
      })
    }

    const valueInput = async () => (await screen.findByLabelText('Step 1 header 1 value')) as HTMLInputElement

    it('replaces a stored secret and forgets the typed value once it is saved', async () => {
      const sent: { headers: unknown }[] = []
      stubSecrets(sent)
      renderEditor()

      const input = await valueInput()
      expect(input.type).toBe('password')
      expect(input.placeholder).toMatch(/^Saved/)
      fireEvent.input(input, { target: { value: 'Bearer typed' } })
      fireEvent.click(screen.getByRole('button', { name: 'Save' }))

      expect(await screen.findByText('Saved as version 4.')).toBeDefined()
      expect(sent).toEqual([{ headers: [{ name: 'Authorization', value: 'Bearer typed', isSecret: true, secretId: 'id-1' }] }])
      await waitFor(async () => expect((await valueInput()).value).toBe(''))
      expect(screen.queryByText('Unsaved changes')).toBeNull()

      // The next save keeps it under the id the server just gave.
      fireEvent.input(screen.getByLabelText('Scenario name'), { target: { value: 'Renamed' } })
      fireEvent.click(screen.getByRole('button', { name: 'Save' }))
      await waitFor(() => expect(sent).toHaveLength(2))
      expect(sent[1]).toEqual({ headers: [{ name: 'Authorization', value: '', isSecret: true, secretId: 'id-2' }] })
    })

    it('knows a header added just now is stored once it is saved, so the next save keeps it', async () => {
      const sent: { headers: unknown }[] = []
      stubFetch({
        '/api/auth/me': { status: 200, body: { id: 'u', email: 'u@x.y', displayName: 'U', roles: ['User'] } },
        'GET /api/scenarios/s1': { status: 200, body: scenario },
        '/api/projects/p1/targets': { status: 200, body: [target] },
        'PUT /api/scenarios/s1': (init) => {
          sent.push({ headers: (JSON.parse(String(init?.body)) as Scenario).definition.steps[0]!.headers })
          return { status: 200, body: { ...withHeader('id-1'), version: 4 } }
        },
      })
      renderEditor()

      fireEvent.click((await screen.findAllByRole('button', { name: 'Header' }))[0]!)
      fireEvent.input(await screen.findByLabelText('Step 1 header 1 name'), { target: { value: 'Authorization' } })
      fireEvent.click(screen.getByLabelText('Step 1 header 1 is secret'))
      fireEvent.input(await valueInput(), { target: { value: 'Bearer typed' } })
      fireEvent.click(screen.getByRole('button', { name: 'Save' }))

      await waitFor(async () => expect((await valueInput()).placeholder).toMatch(/^Saved/))
      expect((await valueInput()).value).toBe('')
      fireEvent.input(screen.getByLabelText('Scenario name'), { target: { value: 'Renamed' } })
      fireEvent.click(screen.getByRole('button', { name: 'Save' }))
      await waitFor(() => expect(sent).toHaveLength(2))
      expect(sent[1]).toEqual({ headers: [{ name: 'Authorization', value: '', isSecret: true, secretId: 'id-1' }] })
    })

    it('starts over with an empty, readable value when "Secret" is unticked', async () => {
      const sent: { headers: unknown }[] = []
      stubSecrets(sent)
      renderEditor()

      await valueInput()
      const secret = screen.getByLabelText('Step 1 header 1 is secret')
      fireEvent.click(secret)
      await waitFor(async () => expect((await valueInput()).type).toBe('text'))
      fireEvent.click(secret)
      fireEvent.click(screen.getByRole('button', { name: 'Save' }))

      // Ticked again, but the stored secret is gone for good: a value is required.
      expect(await screen.findByText('Enter the secret value.')).toBeDefined()
      expect(sent).toEqual([])
    })
  })
})
