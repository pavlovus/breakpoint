import { Link, Outlet, useNavigate } from 'react-router'
import { KillSwitch } from '../admin/KillSwitch'
import { isAdmin, useMe } from '../auth/me'
import { useLogout } from '../auth/session'
import { BrandMark, SignOutIcon } from './icons'
import { Button } from './ui'

/** Header + page frame for every signed-in page. */
export function AppShell() {
  const me = useMe()
  const logout = useLogout()
  const navigate = useNavigate()
  const name = me.data?.displayName ?? ''

  return (
    <div className="min-h-screen bg-paper text-ink">
      <a
        href="#main"
        className="sr-only z-50 rounded-lg bg-ink px-3 py-2 text-sm text-surface focus:not-sr-only focus:fixed focus:top-3 focus:left-3"
      >
        Skip to content
      </a>
      {/* Sticky and translucent: the page scrolls under it, so where you are stays one glance away. */}
      <header className="sticky top-0 z-40 print:hidden border-b border-rule/70 bg-paper/80 backdrop-blur-md backdrop-saturate-150">
        <div className="mx-auto flex min-h-14 max-w-6xl flex-wrap items-center justify-between gap-x-4 px-6 py-2">
          <Link to="/" viewTransition className="group flex items-center gap-2 rounded-md text-[15px] font-semibold tracking-tight font-stretch-semi-expanded">
            <BrandMark className="h-6 w-6 text-ink transition-transform duration-300 ease-out group-hover:-rotate-6 group-hover:scale-110" />
            Breakpoint
          </Link>
          {/* Wraps under the brand on a phone: an admin's header has more in it than fits one row. */}
          <div className="flex flex-wrap items-center gap-2 text-sm">
            {isAdmin(me.data) ? (
              <>
                <KillSwitch />
                <Link to="/admin/agents" viewTransition className="rounded-lg px-3 py-2 font-medium text-muted transition-colors hover:bg-ink/[0.06] hover:text-ink">
                  Admin
                </Link>
              </>
            ) : null}
            {name ? (
              <span className="flex items-center gap-2 pr-1 text-ink-soft">
                <span aria-hidden className="grid h-7 w-7 place-items-center rounded-full bg-ink text-[11px] font-semibold text-surface">
                  {initials(name)}
                </span>
                <span className="hidden sm:inline">{name}</span>
              </span>
            ) : null}
            <Button
              variant="ghost"
              disabled={logout.isPending}
              onClick={() => logout.mutate(undefined, { onSuccess: () => navigate('/login', { replace: true }) })}
            >
              <SignOutIcon />
              <span className="sr-only sm:not-sr-only">Sign out</span>
            </Button>
          </div>
        </div>
      </header>
      <main id="main" className="mx-auto max-w-6xl px-6 pt-8 pb-20">
        <Outlet />
      </main>
    </div>
  )
}

function initials(name: string) {
  const parts = name.trim().split(/\s+/)
  return ((parts[0]?.[0] ?? '') + (parts.length > 1 ? (parts.at(-1)?.[0] ?? '') : '')).toUpperCase()
}
