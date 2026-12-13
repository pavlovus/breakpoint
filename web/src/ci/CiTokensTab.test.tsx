import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { CiToken } from '../api/types'
import { routes } from '../routes'
import { stubFetch } from '../test/fetchStub'
import { gateCommand } from './gateCommand'

const active: CiToken = {
  id: 't1', projectId: 'p1', name: 'Main pipeline', prefix: '0a1b2c3d4e5f', createdAt: '2026-12-14T08:00:00Z', lastUsedAt: null, revokedAt: null,
}
const revoked: CiToken = { ...active, id: 't0', name: 'Old pipeline', prefix: 'ffffffffffff', lastUsedAt: '2026-12-14T08:30:00Z', revokedAt: '2026-12-14T09:00:00Z' }
const secret = 'bp_123456789abc_ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopq'

function renderTab() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createMemoryRouter(routes, { initialEntries: ['/projects/p1?tab=ci'] })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  )
}

function stub(extra: Parameters<typeof stubFetch>[0] = {}) {
  return stubFetch({
    '/api/auth/me': { status: 200, body: { id: 'u', email: 'u@x.y', displayName: 'U', roles: ['User'] } },
    '/api/projects/p1': { status: 200, body: { id: 'p1', name: 'Shop', createdAt: '2026-12-11T10:00:00Z' } },
    'GET /api/projects/p1/ci-tokens': { status: 200, body: [active, revoked] },
    ...extra,
  })
}

describe('CiTokensTab', () => {
  beforeEach(() => {
    document.cookie = 'XSRF-TOKEN=t; path=/'
  })

  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('lists tokens by prefix only, with revoked ones marked and not revocable', async () => {
    stub()
    renderTab()

    expect(await screen.findByText('Main pipeline')).toBeTruthy()
    expect(screen.getByText('bp_0a1b2c3d4e5f_…')).toBeTruthy()
    expect(screen.getByText('Never')).toBeTruthy()
    expect(screen.getByText(/^Revoked/)).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Revoke Main pipeline' })).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Revoke Old pipeline' })).toBeNull()
  })

  it('shows a new token once, with the pipeline command, until dismissed', async () => {
    const fetch = stub({ 'POST /api/projects/p1/ci-tokens': { status: 201, body: { ciToken: { ...active, id: 't2', name: 'Gate' }, token: secret } } })
    renderTab()

    fireEvent.change(await screen.findByPlaceholderText('Azure DevOps main pipeline'), { target: { value: '  Gate ' } })
    fireEvent.click(screen.getByRole('button', { name: 'Create' }))

    expect((await screen.findByLabelText('New CI token')).textContent).toBe(secret)
    expect(screen.getByText(/shown only once/)).toBeTruthy()
    expect(screen.getByText(/scripts\/perf-gate\.sh/).textContent).toContain(`BREAKPOINT_URL=${window.location.origin}`)
    const post = fetch.mock.calls.find(([, init]) => init?.method === 'POST' && String(init.body).includes('Gate'))
    expect(JSON.parse(String(post![1]!.body))).toEqual({ name: 'Gate' })

    fireEvent.click(screen.getByRole('button', { name: 'Done' }))
    expect(screen.queryByLabelText('New CI token')).toBeNull()
    expect(screen.queryByText(secret)).toBeNull()
  })

  it('revokes only after confirmation', async () => {
    const fetch = stub({ 'DELETE /api/ci-tokens/t1': { status: 204 } })
    const confirm = vi.fn(() => false)
    vi.stubGlobal('confirm', confirm)
    renderTab()
    const button = await screen.findByRole('button', { name: 'Revoke Main pipeline' })
    const deletes = () => fetch.mock.calls.filter(([, init]) => init?.method === 'DELETE')

    fireEvent.click(button)
    expect(deletes()).toHaveLength(0)

    confirm.mockReturnValue(true)
    fireEvent.click(button)
    await waitFor(() => expect(deletes()).toHaveLength(1))
    expect(String(deletes()[0]![0])).toBe('/api/ci-tokens/t1')
  })

  it('builds the gate command around the secret variable, never a token', () => {
    const command = gateCommand('https://bp.example.com')

    expect(command).toContain('BREAKPOINT_URL=https://bp.example.com')
    expect(command).toContain('BREAKPOINT_CI_TOKEN=$(BreakpointCiToken)')
    expect(command).not.toContain('bp_')
  })
})
