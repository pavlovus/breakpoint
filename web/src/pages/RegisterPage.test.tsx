import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { routes } from '../routes'
import { stubFetch, type Routes } from '../test/fetchStub'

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

const stub = (extra: Routes = {}, enabled = true) =>
  stubFetch({ '/api/auth/me': { status: 401 }, 'GET /api/auth/register': { status: 200, body: { enabled } }, ...extra })

const bodyOf = (fetch: ReturnType<typeof stub>, url: string) =>
  JSON.parse(String(fetch.mock.calls.find(([u, init]) => u === url && init?.method === 'POST')![1]!.body))

describe('RegisterPage', () => {
  beforeEach(() => {
    document.cookie = 'XSRF-TOKEN=t; path=/'
  })

  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('asks for a link', async () => {
    const fetch = stub({ 'POST /api/auth/register': { status: 202 } })
    renderAt('/register')

    fireEvent.input(await screen.findByLabelText('Email'), { target: { value: 'new@example.com' } })
    fireEvent.click(screen.getByRole('button', { name: 'Send the link' }))

    expect(await screen.findByRole('heading', { name: 'Check your email' })).toBeTruthy()
    expect(screen.getByText('new@example.com')).toBeTruthy()
    expect(bodyOf(fetch, '/api/auth/register')).toEqual({ email: 'new@example.com' })
  })

  it('finishes the account behind the link and opens the app', async () => {
    const me = { id: 'u', email: 'new@example.com', displayName: 'New', roles: ['User'] }
    const fetch = stub({ 'POST /api/auth/register/complete': { status: 200, body: me }, '/api/projects': { status: 200, body: [] } })
    const router = renderAt('/register#tok-1')

    fireEvent.input(await screen.findByLabelText('Name'), { target: { value: 'New' } })
    fireEvent.input(screen.getByLabelText(/^Password/), { target: { value: 'Correct-Horse-42' } })
    fireEvent.click(screen.getByRole('button', { name: 'Create account' }))

    await vi.waitFor(() => expect(router.state.location.pathname).toBe('/'))
    expect(bodyOf(fetch, '/api/auth/register/complete')).toEqual({ token: 'tok-1', displayName: 'New', password: 'Correct-Horse-42' })
  })

  it('says what is wrong with the password, and offers a new link when the link is', async () => {
    let answer: { status: number; body: unknown } = { status: 400, body: { title: 'x', errors: { password: ['Needs a digit.'] } } }
    stub({ 'POST /api/auth/register/complete': () => answer })
    const router = renderAt('/register#old')

    fireEvent.input(await screen.findByLabelText('Name'), { target: { value: 'New' } })
    fireEvent.input(screen.getByLabelText(/^Password/), { target: { value: 'passwordpassword' } })
    fireEvent.click(screen.getByRole('button', { name: 'Create account' }))
    expect(await screen.findByText('Needs a digit.')).toBeTruthy()

    answer = { status: 400, body: { title: 'This link is not valid or has expired. Ask for a new one.' } }
    fireEvent.click(screen.getByRole('button', { name: 'Create account' }))
    expect(await screen.findByText(/not valid or has expired/)).toBeTruthy()
    fireEvent.click(screen.getByRole('link', { name: 'Ask for a new link' }))
    expect(await screen.findByRole('heading', { name: 'Create an account' })).toBeTruthy()
    expect(router.state.location.hash).toBe('')
  })

  it('is closed unless the server says otherwise', async () => {
    stub({}, false)
    renderAt('/register')

    expect(await screen.findByRole('heading', { name: 'Registration is closed' })).toBeTruthy()
    expect(screen.queryByLabelText('Email')).toBeNull()
  })

  it('is offered on the sign-in page only when open', async () => {
    stub()
    renderAt('/login')
    expect((await screen.findByRole('link', { name: 'Create one' })).getAttribute('href')).toBe('/register')
    cleanup()

    stub({}, false)
    renderAt('/login')
    expect(await screen.findByText('Accounts are created by an administrator.')).toBeTruthy()
  })
})
