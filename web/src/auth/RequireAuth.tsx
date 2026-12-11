import { Navigate, Outlet, useLocation } from 'react-router'
import { useMe } from './me'

/** Guards every page except /login: anonymous visitors are sent to /login (FR-01 AC5). */
export function RequireAuth() {
  const me = useMe()
  const location = useLocation()

  if (me.isPending) {
    return <p className="p-6 text-slate-500">Loading…</p>
  }
  if (me.isError) {
    return (
      <p role="alert" className="p-6 text-red-700">
        Breakpoint is not reachable right now. Try again in a minute.
      </p>
    )
  }
  if (me.data === null) {
    return <Navigate to="/login" replace state={{ from: location.pathname }} />
  }
  return <Outlet />
}
