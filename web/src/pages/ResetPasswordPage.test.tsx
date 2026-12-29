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

const stub = (extra: Routes = {}, byEmail = true) =>
  stubFetch({
    '/api/auth/me': { status: 401 },
    'GET /api/auth/register': { status: 200, body: { enabled: false } },
    'GET /api/auth/password-reset': { status: 200, body: { byEmail } },
    ...extra,
  })

const bodyOf = (fetch: ReturnType<typeof stub>, url: string) =>
  JSON.parse(String(fetch.mock.calls.find(([u, init]) => u === url && init?.method === 'POST')![1]!.body))

const choose = async (password: string) => {
  fireEvent.input(await screen.findByLabelText(/^New password/), { target: { value: password } })
  fireEvent.click(screen.getByRole('button', { name: 'Save the password' }))
}

describe('ResetPasswordPage', () => {
  beforeEach(() => {
    document.cookie = 'XSRF-TOKEN=t; path=/'
  })

  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('is reached from the sign-in page and asks for a link without saying whether the account exists', async () => {
    const fetch = stub({ 'POST /api/auth/password-reset': { status: 202 } })
    renderAt('/login')

    fireEvent.click(await screen.findByRole('link', { name: 'Forgot your password?' }))
    // The sign-in page has an "Email" too, and stays until this one is loaded.
    const send = await screen.findByRole('button', { name: 'Send the link' })
    fireEvent.input(screen.getByLabelText('Email'), { target: { value: 'ada@example.com' } })
    fireEvent.click(send)

    expect((await screen.findByRole('status')).textContent).toContain('If ada@example.com has an account')
    expect(bodyOf(fetch, '/api/auth/password-reset')).toEqual({ email: 'ada@example.com' })
  })

  it('sends people to an administrator when the site has no email', async () => {
    stub({}, false)
    renderAt('/reset-password')

    expect(await screen.findByText(/Ask an administrator for a reset link/)).toBeTruthy()
    expect(screen.queryByLabelText('Email')).toBeNull()
  })

  it('saves the new password with the token of the link, also when the site has no email', async () => {
    const fetch = stub({ 'POST /api/auth/password-reset/complete': { status: 204 } }, false)
    renderAt('/reset-password#tok-1')

    await choose('Correct-Horse-42')

    expect(await screen.findByRole('heading', { name: 'Password changed' })).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Go to sign in' }).getAttribute('href')).toBe('/login')
    expect(bodyOf(fetch, '/api/auth/password-reset/complete')).toEqual({ token: 'tok-1', password: 'Correct-Horse-42' })
  })

  it('says what is wrong with the password, and offers a new link when the link is', async () => {
    let answer: { status: number; body: unknown } = { status: 400, body: { title: 'x', errors: { password: ['Needs a digit.'] } } }
    stub({ 'POST /api/auth/password-reset/complete': () => answer })
    const router = renderAt('/reset-password#old')

    await choose('passwordpassword')
    expect(await screen.findByText('Needs a digit.')).toBeTruthy()

    answer = { status: 400, body: { title: 'This link is not valid any more. Ask for a new one.' } }
    fireEvent.click(screen.getByRole('button', { name: 'Save the password' }))
    expect(await screen.findByText(/not valid any more/)).toBeTruthy()
    fireEvent.click(screen.getByRole('link', { name: 'Ask for a new link' }))
    expect(await screen.findByRole('heading', { name: 'Forgot your password?' })).toBeTruthy()
    expect(router.state.location.hash).toBe('')
  })
})
