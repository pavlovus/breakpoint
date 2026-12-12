import { Link, Outlet, useNavigate } from 'react-router'
import { useMe } from '../auth/me'
import { useLogout } from '../auth/session'
import { Button } from './ui'

/** Header + page frame for every signed-in page. */
export function AppShell() {
  const me = useMe()
  const logout = useLogout()
  const navigate = useNavigate()

  return (
    <div className="min-h-screen bg-slate-50 text-slate-900">
      <header className="border-b border-slate-200 bg-white">
        <div className="mx-auto flex max-w-6xl items-center justify-between px-6 py-3">
          <Link to="/" className="flex items-center gap-2 font-semibold tracking-tight">
            <span aria-hidden className="inline-block h-3 w-3 rotate-45 bg-orange-600" />
            Breakpoint
          </Link>
          <div className="flex items-center gap-3 text-sm">
            <span className="text-slate-600">{me.data?.displayName}</span>
            <Button
              variant="ghost"
              disabled={logout.isPending}
              onClick={() => logout.mutate(undefined, { onSuccess: () => navigate('/login', { replace: true }) })}
            >
              Sign out
            </Button>
          </div>
        </div>
      </header>
      <main className="mx-auto max-w-6xl px-6 py-8">
        <Outlet />
      </main>
    </div>
  )
}
