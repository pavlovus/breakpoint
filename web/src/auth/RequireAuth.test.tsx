import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, render, screen } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { routes } from '../routes'
import { stubFetch } from '../test/fetchStub'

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

describe('RequireAuth', () => {
  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('redirects anonymous visitors to /login when the API answers 401', async () => {
    stubFetch({ '/api/auth/me': { status: 401 } })

    const router = renderAt('/')

    expect(await screen.findByRole('heading', { name: 'Sign in to Breakpoint' })).toBeDefined()
    expect(router.state.location.pathname).toBe('/login')
  })

  it('shows the protected page for a signed-in user', async () => {
    stubFetch({
      '/api/auth/me': { status: 200, body: { id: '1', email: 'pavlo@example.com', displayName: 'Pavlo', roles: ['Admin'] } },
      '/api/projects': { status: 200, body: [{ id: 'p1', name: 'Shop', createdAt: '2026-12-11T10:00:00Z' }] },
    })

    renderAt('/')

    expect(await screen.findByRole('heading', { name: 'Projects' })).toBeDefined()
    expect(await screen.findByText('Shop')).toBeDefined()
    expect(screen.getByText('Pavlo')).toBeDefined()
  })

  it('shows an error instead of the login page when the API is down', async () => {
    stubFetch({ '/api/auth/me': { status: 503 } })

    const router = renderAt('/')

    expect(await screen.findByRole('alert')).toBeDefined()
    expect(router.state.location.pathname).toBe('/')
  })
})
