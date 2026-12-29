import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Target } from '../api/types'
import { routes } from '../routes'
import { stubFetch } from '../test/fetchStub'

const resourceId = '/subscriptions/0b1f6471-1bf0-4dda-aec3-cb9272f09590/resourceGroups/rg/providers/microsoft.insights/components/appi'

const target: Target = {
  id: 't1', projectId: 'p1', origin: 'https://shop.example.com', status: 'Verified', verifiedAt: '2026-12-13T10:00:00Z',
  verificationExpiresAt: '2027-01-12T10:00:00Z', lastVerificationAttemptAt: null, lastVerificationError: null,
  verification: {
    method: 'HttpFile', fileUrl: 'https://shop.example.com/.well-known/breakpoint-verification.txt', fileContent: 'bpv_x', dnsName: '_breakpoint-verify.shop.example.com',
  },
  appInsightsResourceId: null,
}

const me = { status: 200, body: { id: 'u', email: 'u@x.y', displayName: 'U', roles: ['User'] } }

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={createMemoryRouter(routes, { initialEntries: [path] })} />
    </QueryClientProvider>,
  )
}

describe('TargetPage verification', () => {
  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('shows the DNS record and verifies with the chosen method', async () => {
    const fetch = stubFetch({
      '/api/auth/me': me,
      'GET /api/targets/t1': { status: 200, body: target },
      'POST /api/targets/t1/verify': { status: 200, body: { ...target, verification: { ...target.verification, method: 'DnsTxt' } } },
    })

    renderAt('/targets/t1')
    expect(await screen.findByText(target.verification.fileUrl)).toBeTruthy()
    fireEvent.click(screen.getByRole('radio', { name: 'DNS TXT record' }))
    expect(screen.getByText('_breakpoint-verify.shop.example.com')).toBeTruthy()
    expect(screen.queryByText(target.verification.fileUrl)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Verify now' }))

    expect(await screen.findByText(/re-checks the DNS record before every run/)).toBeTruthy()
    const post = fetch.mock.calls.find(([url]) => url === '/api/targets/t1/verify')
    expect(JSON.parse(post![1]!.body as string)).toEqual({ method: 'DnsTxt' })
  })

  it('offers only the file for an IP address', async () => {
    stubFetch({
      '/api/auth/me': me,
      'GET /api/targets/t1': { status: 200, body: { ...target, verification: { ...target.verification, dnsName: null } } },
    })

    renderAt('/targets/t1')
    expect(await screen.findByText(target.verification.fileUrl)).toBeTruthy()
    expect(screen.queryByRole('radio')).toBeNull()
  })
})

describe('TargetPage App Insights', () => {
  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('saves the resource id and then offers to remove it', async () => {
    const fetch = stubFetch({
      '/api/auth/me': me,
      'GET /api/targets/t1': { status: 200, body: target },
      'PUT /api/targets/t1/app-insights': { status: 200, body: { ...target, appInsightsResourceId: resourceId } },
    })

    renderAt('/targets/t1')
    const input = await screen.findByLabelText(/App Insights resource ID/)
    fireEvent.change(input, { target: { value: `  ${resourceId} ` } })
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))

    expect(await screen.findByRole('button', { name: 'Remove' })).toBeTruthy()
    const put = fetch.mock.calls.find(([url, init]) => url === '/api/targets/t1/app-insights' && init?.method === 'PUT')
    expect(JSON.parse(put![1]!.body as string)).toEqual({ resourceId })
    expect((screen.getByLabelText(/App Insights resource ID/) as HTMLInputElement).value).toBe(resourceId)
  })

  it('shows why the server refused the value', async () => {
    stubFetch({
      '/api/auth/me': me,
      'GET /api/targets/t1': { status: 200, body: target },
      'PUT /api/targets/t1/app-insights': {
        status: 400,
        body: { title: 'One or more validation errors occurred.', status: 400, errors: { resourceId: ['Enter the Resource ID of an Application Insights component.'] } },
      },
    })

    renderAt('/targets/t1')
    fireEvent.change(await screen.findByLabelText(/App Insights resource ID/), { target: { value: 'https://evil.example' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save' }))

    expect(await screen.findByText('Enter the Resource ID of an Application Insights component.')).toBeTruthy()
  })
})
