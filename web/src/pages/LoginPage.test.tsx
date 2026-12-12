import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { routes } from '../routes'
import { stubFetch } from '../test/fetchStub'

function renderLogin() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createMemoryRouter(routes, { initialEntries: ['/login'] })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  )
  return router
}

async function fillAndSubmit(email: string, password: string) {
  fireEvent.input(await screen.findByLabelText('Email'), { target: { value: email } })
  fireEvent.input(screen.getByLabelText('Password'), { target: { value: password } })
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }))
}

describe('LoginPage', () => {
  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('signs in and opens the projects page', async () => {
    const me = { id: '1', email: 'pavlo@example.com', displayName: 'Pavlo', roles: ['User'] }
    stubFetch({
      '/api/auth/me': { status: 401 },
      'GET /api/auth/antiforgery': () => {
        document.cookie = 'XSRF-TOKEN=t; path=/'
        return { status: 204 }
      },
      'POST /api/auth/login': { status: 200, body: me },
      '/api/projects': { status: 200, body: [] },
    })

    const router = renderLogin()
    await fillAndSubmit('pavlo@example.com', 'secret-password')

    expect(await screen.findByRole('heading', { name: 'Projects' })).toBeDefined()
    expect(router.state.location.pathname).toBe('/')
  })

  it('shows the API message when the credentials are wrong', async () => {
    stubFetch({
      '/api/auth/me': { status: 401 },
      'GET /api/auth/antiforgery': { status: 204 },
      'POST /api/auth/login': { status: 401, body: { title: 'Invalid email or password.' } },
    })

    renderLogin()
    await fillAndSubmit('pavlo@example.com', 'wrong')

    expect((await screen.findByRole('alert')).textContent).toBe('Invalid email or password.')
  })

  it('validates the email before calling the API', async () => {
    const fetch = stubFetch({ '/api/auth/me': { status: 401 } })

    renderLogin()
    await fillAndSubmit('not-an-email', 'x')

    expect(await screen.findByText('Enter a valid email address.')).toBeDefined()
    expect(fetch.mock.calls.some(([url]) => url === '/api/auth/login')).toBe(false)
  })
})
