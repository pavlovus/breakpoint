import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Agent, AgentCredentials } from '../api/types'
import { routes } from '../routes'
import { stubFetch } from '../test/fetchStub'
import { detailPairs } from './audit'

const online: Agent = {
  id: 'a1', name: 'vm-1', region: 'swedencentral', isEnabled: true, online: true, lastHeartbeatAt: '2026-12-29T10:00:00Z',
  version: '1.0.0+d6572d47a6ccee4de320506affae9d5d5d46458a', cpuPercent: 12.4, memoryMb: 210, openSockets: 34, currentRunId: null,
}
const disabled: Agent = { ...online, id: 'a2', name: 'vm-2', isEnabled: false, online: false }
const offline: Agent = { ...online, id: 'a3', name: 'vm-3', online: false }
const credentials: AgentCredentials = {
  agent: { ...online, id: 'a4', name: 'vm-4' }, secret: 's3cret', envFile: 'Agent__Id=a4\nAgent__Secret=s3cret\n', authorizationHeader: 'Agent a4.s3cret',
}
const pavlo = { id: 'u1', email: 'admin@example.com', displayName: 'Ada', roles: ['Admin'] }

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  )
}

function stub(extra: Parameters<typeof stubFetch>[0] = {}, roles = ['Admin']) {
  return stubFetch({
    '/api/auth/me': { status: 200, body: { ...pavlo, roles } },
    '/api/projects': { status: 200, body: [] },
    'GET /api/admin/kill-switch': { status: 200, body: { enabled: false } },
    'GET /api/admin/agents': { status: 200, body: [online, disabled, offline] },
    'GET /api/admin/users': { status: 200, body: [pavlo] },
    ...extra,
  })
}

const posts = (fetch: ReturnType<typeof stub>) =>
  fetch.mock.calls.filter(([, init]) => init?.method === 'POST').map(([url, init]) => [String(url), init?.body ? JSON.parse(String(init.body)) : undefined])
const rowOf = (name: string) => screen.getByRole('rowheader', { name: new RegExp(name) }).closest('tr')!

describe('administration', () => {
  const confirm = vi.fn(() => true)

  beforeEach(() => {
    document.cookie = 'XSRF-TOKEN=t; path=/'
    confirm.mockReturnValue(true)
  })

  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it.each(['/admin/agents', '/admin/users', '/admin/audit'])('keeps %s, the link and the kill switch from other users, without asking the API', async (path) => {
    const fetch = stub({}, ['User'])
    renderAt(path)

    expect((await screen.findByRole('alert')).textContent).toContain('Only an administrator')
    expect(screen.queryByRole('link', { name: 'Admin' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Stop all traffic' })).toBeNull()
    expect(fetch.mock.calls.some(([url]) => String(url).startsWith('/api/admin'))).toBe(false)
  })

  it('shows which agents are online, and live numbers for those only', async () => {
    stub()
    renderAt('/admin/agents')

    await screen.findByText('Online')
    expect(within(rowOf('vm-1')).getByText('12 %')).toBeTruthy()
    expect(within(rowOf('vm-1')).getByText('swedencentral, 1.0.0+d6572d4')).toBeTruthy()
    expect(within(rowOf('vm-2')).getByText('Disabled')).toBeTruthy()
    expect(within(rowOf('vm-3')).getByText('Offline')).toBeTruthy()
    expect(within(rowOf('vm-3')).queryByText('12 %')).toBeNull()
  })

  it('registers an agent and shows its settings file once', async () => {
    const fetch = stub({ 'POST /api/admin/agents': { status: 201, body: credentials } })
    renderAt('/admin/agents')

    fireEvent.change(await screen.findByLabelText('New agent'), { target: { value: ' vm-4 ' } })
    fireEvent.click(screen.getByRole('button', { name: 'Register' }))

    expect((await screen.findByLabelText('Agent settings file')).textContent).toBe(credentials.envFile)
    expect(posts(fetch)).toEqual([['/api/admin/agents', { name: 'vm-4', region: null }]])

    fireEvent.click(screen.getByRole('button', { name: 'Done' }))
    expect(screen.queryByText(/s3cret/)).toBeNull()
  })

  it('rotates and disables only after confirmation, and enables at once', async () => {
    vi.stubGlobal('confirm', confirm)
    const fetch = stub({
      'POST /api/admin/agents/a1/rotate': { status: 200, body: credentials },
      'POST /api/admin/agents/a1/disable': { status: 200, body: online },
      'POST /api/admin/agents/a2/enable': { status: 200, body: disabled },
    })
    renderAt('/admin/agents')
    const button = (name: string) => screen.findByRole('button', { name })

    confirm.mockReturnValue(false)
    fireEvent.click(await button('Rotate secret of vm-1'))
    fireEvent.click(await button('Disable vm-1'))
    expect(posts(fetch)).toHaveLength(0)

    confirm.mockReturnValue(true)
    fireEvent.click(await button('Rotate secret of vm-1'))
    await screen.findByLabelText('Agent settings file')
    await waitFor(() => expect((screen.getByRole('button', { name: 'Disable vm-1' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(await button('Disable vm-1'))
    await waitFor(() => expect(posts(fetch)).toHaveLength(2))
    await waitFor(() => expect((screen.getByRole('button', { name: 'Enable vm-2' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(await button('Enable vm-2'))
    await waitFor(() => expect(posts(fetch).map(([url]) => url)).toEqual(['/api/admin/agents/a1/rotate', '/api/admin/agents/a1/disable', '/api/admin/agents/a2/enable']))
  })

  it('disables another account after a question, never the own one', async () => {
    const eve = { id: 'u9', email: 'eve@example.com', displayName: 'Eve', roles: ['User'], isDisabled: false }
    const gone = { ...eve, id: 'u8', email: 'gone@example.com', isDisabled: true }
    const fetch = stub({
      'GET /api/admin/users': { status: 200, body: [pavlo, eve, gone] },
      'POST /api/admin/users/u9/disable': { status: 204 },
      'POST /api/admin/users/u8/enable': { status: 204 },
    })
    vi.stubGlobal('confirm', confirm)
    renderAt('/admin/users')

    const disable = await screen.findByRole('button', { name: 'Disable eve@example.com' })
    expect(within(rowOf('admin@example.com')).queryByRole('button', { name: /^Disable/ })).toBeNull()
    expect(rowOf('gone@example.com').textContent).toContain('Disabled')
    confirm.mockReturnValueOnce(false)
    fireEvent.click(disable)
    expect(posts(fetch)).toHaveLength(0)
    fireEvent.click(disable)
    await waitFor(() => expect(posts(fetch).map(([url]) => url)).toEqual(['/api/admin/users/u9/disable']))
    await waitFor(() => expect((screen.getByRole('button', { name: 'Enable gone@example.com' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'Enable gone@example.com' }))
    await waitFor(() => expect(posts(fetch).map(([url]) => url)).toContain('/api/admin/users/u8/enable'))
  })

  it('creates a user, then empties the form', async () => {
    const fetch = stub({ 'POST /api/admin/users': { status: 201, body: { id: 'u2', email: 'new@example.com', displayName: 'New', roles: ['User'] } } })
    renderAt('/admin/users')

    const password = (await screen.findByLabelText(/^Password/)) as HTMLInputElement
    fireEvent.click(screen.getByRole('button', { name: 'Create user' }))
    expect(await screen.findByText('Use at least 12 characters.')).toBeTruthy()
    expect(posts(fetch)).toHaveLength(0)

    fireEvent.change(screen.getByLabelText(/^Email/), { target: { value: 'new@example.com' } })
    fireEvent.change(screen.getByLabelText(/^Name/), { target: { value: 'New' } })
    fireEvent.change(password, { target: { value: 'Passw0rd!Passw0rd!' } })
    fireEvent.click(screen.getByRole('button', { name: 'Create user' }))

    expect(await screen.findByText(/give them the password yourself/)).toBeTruthy()
    expect(posts(fetch)).toEqual([['/api/admin/users', { email: 'new@example.com', displayName: 'New', password: 'Passw0rd!Passw0rd!', isAdmin: false }]])
    expect(password.value).toBe('')
  })

  it("shows the server's reasons next to the fields", async () => {
    stub({
      'POST /api/admin/users': {
        status: 400,
        body: { title: 'One or more validation errors occurred.', errors: { email: ["Username 'x' is already taken.", "Email 'x' is already taken."], password: ['Needs a digit.', 'Needs a symbol.'] } },
      },
    })
    renderAt('/admin/users')

    fireEvent.change(await screen.findByLabelText(/^Email/), { target: { value: 'new@example.com' } })
    fireEvent.change(screen.getByLabelText(/^Name/), { target: { value: 'New' } })
    fireEvent.change(screen.getByLabelText(/^Password/), { target: { value: 'passwordpassword' } })
    fireEvent.click(screen.getByRole('button', { name: 'Create user' }))

    expect(await screen.findByText("Email 'x' is already taken.")).toBeTruthy()
    expect(screen.getByText('Needs a digit. Needs a symbol.')).toBeTruthy()
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('names who did what and pages back in time', async () => {
    const entry = { id: 'e1', at: '2026-12-29T10:00:00Z', userId: 'u1', action: 'killswitch.set', entityType: 'PlatformSetting', entityId: '0', details: '{"enabled":true,"stoppedRuns":2}' }
    const page = (items: unknown[], n: number) => ({ status: 200, body: { items, page: n, pageSize: 50, total: 51 } })
    stub({
      '/api/admin/audit?page=1&pageSize=50': page([entry, { ...entry, id: 'e2', userId: null, action: 'run.end' }], 1),
      '/api/admin/audit?page=2&pageSize=50': page([{ ...entry, id: 'e3', userId: 'gone', action: 'agent.register' }], 2),
    })
    renderAt('/admin/audit')

    expect(await screen.findByText('admin@example.com')).toBeTruthy()
    expect(screen.getByText('Platform')).toBeTruthy()
    expect(screen.getAllByText('stoppedRuns:')).toHaveLength(2)

    fireEvent.click(screen.getByRole('button', { name: 'Older' }))
    expect(await screen.findByText('agent.register')).toBeTruthy()
    expect(screen.getByText('gone')).toBeTruthy()
  })

  it('stops all traffic from any page, only after confirmation, and allows it again', async () => {
    vi.stubGlobal('confirm', confirm)
    let enabled = false
    const fetch = stub({
      'GET /api/admin/kill-switch': () => ({ status: 200, body: { enabled } }),
      'POST /api/admin/kill-switch': (init) => {
        enabled = JSON.parse(String(init!.body)).enabled
        return { status: 200, body: { enabled } }
      },
    })
    renderAt('/')
    const stop = await screen.findByRole('button', { name: 'Stop all traffic' })

    confirm.mockReturnValue(false)
    fireEvent.click(stop)
    expect(posts(fetch)).toHaveLength(0)

    confirm.mockReturnValue(true)
    fireEvent.click(stop)
    expect(await screen.findByText('All traffic is stopped')).toBeTruthy()
    await waitFor(() => expect((screen.getByRole('button', { name: 'Allow traffic' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'Allow traffic' }))
    expect(await screen.findByRole('button', { name: 'Stop all traffic' })).toBeTruthy()
    expect(posts(fetch).map(([, body]) => body)).toEqual([{ enabled: true }, { enabled: false }])
  })

  it('keeps the stop button when the state cannot be read, and says when stopping failed', async () => {
    vi.stubGlobal('confirm', confirm)
    stub({ 'GET /api/admin/kill-switch': { status: 500 }, 'POST /api/admin/kill-switch': { status: 503 } })
    renderAt('/')

    fireEvent.click(await screen.findByRole('button', { name: 'Stop all traffic' }))
    expect((await screen.findByRole('alert')).textContent).toContain('Something went wrong')
  })

  it('reads audit details as pairs and survives text that is not JSON', () => {
    expect(detailPairs('{"a":1,"b":null,"c":{"d":2}}')).toEqual([['a', '1'], ['c', '{"d":2}']])
    expect(detailPairs('{}')).toEqual([])
    expect(detailPairs('oops')).toEqual([['details', 'oops']])
  })

  it('makes a password reset link and shows it once', async () => {
    const fetch = stub({ 'POST /api/admin/users/u1/password-reset-link': { status: 200, body: { token: 'tok-1', expiresAt: '2026-12-30T10:00:00Z' } } })
    renderAt('/admin/users')

    fireEvent.click(await screen.findByRole('button', { name: 'Reset password of admin@example.com' }))

    expect((await screen.findByLabelText('Password reset link')).textContent).toBe(`${window.location.origin}/reset-password#tok-1`)
    expect(posts(fetch)).toEqual([['/api/admin/users/u1/password-reset-link', undefined]])

    fireEvent.click(screen.getByRole('button', { name: 'Done' }))
    await vi.waitFor(() => expect(screen.queryByLabelText('Password reset link')).toBeNull())
  })

  it('offers no reset link for a disabled account', async () => {
    stub({ 'GET /api/admin/users': { status: 200, body: [{ ...pavlo, id: 'u2', email: 'off@example.com', isDisabled: true }] } })
    renderAt('/admin/users')

    await screen.findByRole('button', { name: 'Enable off@example.com' })
    expect(screen.queryByRole('button', { name: 'Reset password of off@example.com' })).toBeNull()
  })
})
