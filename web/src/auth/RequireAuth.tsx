import { Navigate, Outlet, useLocation } from 'react-router'
import { BrandMark } from '../components/icons'
import { useMe } from './me'

/** Guards every page except /login: anonymous visitors are sent to /login (FR-01 AC5). */
export function RequireAuth() {
  const me = useMe()
  const location = useLocation()

  if (me.isPending) {
    // The app's first paint: the mark alone, breathing, for the moment the session check takes.
    return (
      <div role="status" className="grid min-h-dvh place-items-center">
        <BrandMark className="h-9 w-9 animate-pulse text-ink" />
        <span className="sr-only">Loading…</span>
      </div>
    )
  }
  if (me.isError) {
    return (
      <div className="grid min-h-dvh place-items-center px-6">
        <div className="flex max-w-sm animate-rise flex-col items-center gap-4 text-center">
          <BrandMark className="h-9 w-9 text-ink" />
          <p role="alert" className="text-sm text-ink-soft">
            Breakpoint is not reachable right now. Try again in a minute.
          </p>
        </div>
      </div>
    )
  }
  if (me.data === null) {
    return <Navigate to="/login" replace state={{ from: location.pathname }} />
  }
  return <Outlet />
}
