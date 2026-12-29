import { NavLink } from 'react-router'
import { pageTitleClass } from '../components/ui'

const PAGES = [
  { to: '/admin/agents', label: 'Agents' },
  { to: '/admin/users', label: 'Users' },
  { to: '/admin/audit', label: 'Audit log' },
]

export function AdminNav() {
  return (
    <div>
      <h1 className={pageTitleClass}>Administration</h1>
      <nav className="mt-4 flex gap-1 overflow-x-auto border-b border-rule" aria-label="Administration sections">
        {PAGES.map((p) => (
          <NavLink
            key={p.to}
            to={p.to}
            viewTransition
            className={({ isActive }) =>
              `relative rounded-t-md px-3.5 pt-2 pb-3 text-sm font-medium whitespace-nowrap transition-colors duration-150 ${isActive ? 'text-ink' : 'text-muted hover:text-ink'}`
            }
          >
            {({ isActive }) => (
              <>
                {p.label}
                {isActive ? <span aria-hidden className="absolute inset-x-2 -bottom-px h-0.5 rounded-full bg-signal [view-transition-name:tab-indicator]" /> : null}
              </>
            )}
          </NavLink>
        ))}
      </nav>
    </div>
  )
}
