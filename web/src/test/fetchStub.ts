import { vi } from 'vitest'

type Route = { status: number; body?: unknown }
export type Routes = Record<string, Route | ((init: RequestInit | undefined) => Route)>

/** Stubs global fetch with answers per "METHOD /path" (or "/path" for any method). Returns the mock. */
export function stubFetch(routes: Routes, fallback: Route = { status: 404 }) {
  const mock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.pathname : input.url
    const method = (init?.method ?? 'GET').toUpperCase()
    const entry = routes[`${method} ${url}`] ?? routes[url]
    const route = typeof entry === 'function' ? entry(init) : (entry ?? fallback)
    const hasBody = route.body !== undefined
    return new Response(hasBody ? JSON.stringify(route.body) : null, {
      status: route.status,
      headers: hasBody ? { 'Content-Type': 'application/json' } : {},
    })
  })
  vi.stubGlobal('fetch', mock)
  return mock
}
