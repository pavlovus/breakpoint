import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { stubFetch } from '../test/fetchStub'
import { ApiError, apiFetch, postJson } from './client'

function clearCookies() {
  for (const cookie of document.cookie.split('; ')) {
    const name = cookie.split('=')[0]
    if (name) document.cookie = `${name}=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/`
  }
}

const headerOf = (init: RequestInit | undefined, name: string) => new Headers(init?.headers).get(name)

describe('apiFetch', () => {
  beforeEach(clearCookies)
  afterEach(() => vi.unstubAllGlobals())

  it('sends the antiforgery cookie value as X-XSRF-TOKEN on unsafe requests', async () => {
    document.cookie = 'XSRF-TOKEN=token-1; path=/'
    const fetch = stubFetch({ 'POST /api/projects': { status: 201, body: { id: 'p1' } } })

    await postJson('/api/projects', { name: 'Shop' })

    const [, init] = fetch.mock.calls[0]!
    expect(headerOf(init, 'X-XSRF-TOKEN')).toBe('token-1')
    expect(headerOf(init, 'Content-Type')).toBe('application/json')
  })

  it('accepts an answer without a body, also when nothing announces it', async () => {
    document.cookie = 'XSRF-TOKEN=token-1; path=/'
    stubFetch({ 'POST /api/auth/register': { status: 202 } })

    await expect(postJson('/api/auth/register', { email: 'a@b.c' })).resolves.toBeUndefined()
  })

  it('fetches a token first when there is none yet', async () => {
    const fetch = stubFetch({
      'GET /api/auth/antiforgery': () => {
        document.cookie = 'XSRF-TOKEN=fresh; path=/'
        return { status: 204 }
      },
      'POST /api/auth/login': { status: 200, body: {} },
    })

    await postJson('/api/auth/login', { email: 'a@b.c', password: 'x' })

    expect(fetch.mock.calls.map(([url]) => url)).toEqual(['/api/auth/antiforgery', '/api/auth/login'])
    expect(headerOf(fetch.mock.calls[1]![1], 'X-XSRF-TOKEN')).toBe('fresh')
  })

  it('does not send the header on GET', async () => {
    document.cookie = 'XSRF-TOKEN=token-1; path=/'
    const fetch = stubFetch({ '/api/projects': { status: 200, body: [] } })

    await apiFetch('/api/projects')

    expect(headerOf(fetch.mock.calls[0]![1], 'X-XSRF-TOKEN')).toBeNull()
  })

  it('refreshes a rejected token once and retries', async () => {
    document.cookie = 'XSRF-TOKEN=stale; path=/'
    let attempts = 0
    const fetch = stubFetch({
      'GET /api/auth/antiforgery': () => {
        document.cookie = 'XSRF-TOKEN=renewed; path=/'
        return { status: 204 }
      },
      'POST /api/projects': (init) => {
        attempts++
        return headerOf(init, 'X-XSRF-TOKEN') === 'renewed'
          ? { status: 201, body: { id: 'p1' } }
          : { status: 400, body: { title: 'Missing or invalid antiforgery token. Reload the page and try again.' } }
      },
    })

    await expect(postJson('/api/projects', { name: 'Shop' })).resolves.toEqual({ id: 'p1' })
    expect(attempts).toBe(2)
    expect(fetch).toHaveBeenCalledTimes(3)
  })

  it('turns problem details into an ApiError with field errors', async () => {
    document.cookie = 'XSRF-TOKEN=t; path=/'
    stubFetch({ 'POST /api/x': { status: 400, body: { title: 'One or more validation errors occurred.', errors: { origin: ['Only https targets are allowed.'] } } } })

    const error = await postJson('/api/x', {}).catch((e: unknown) => e)

    expect(error).toBeInstanceOf(ApiError)
    expect((error as ApiError).problem.errors?.origin).toEqual(['Only https targets are allowed.'])
  })
})
