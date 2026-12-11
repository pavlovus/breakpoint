import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, render, screen } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { routes } from '../routes'

function stubFetch(status: number, body: unknown = {}) {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })),
  )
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

describe('RequireAuth', () => {
  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('redirects anonymous visitors to /login when the API answers 401', async () => {
    stubFetch(401)

    const router = renderAt('/')

    expect(await screen.findByRole('heading', { name: 'Sign in to Breakpoint' })).toBeDefined()
    expect(router.state.location.pathname).toBe('/login')
  })

  it('shows the protected page for a signed-in user', async () => {
    stubFetch(200, { id: '1', email: 'pavlo@example.com', displayName: 'Pavlo', roles: ['Admin'] })

    renderAt('/')

    expect(await screen.findByRole('heading', { name: 'Projects' })).toBeDefined()
    expect(screen.getByText('Signed in as pavlo@example.com.')).toBeDefined()
  })

  it('shows an error instead of the login page when the API is down', async () => {
    stubFetch(503)

    const router = renderAt('/')

    expect(await screen.findByRole('alert')).toBeDefined()
    expect(router.state.location.pathname).toBe('/')
  })
})
