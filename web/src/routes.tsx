import type { RouteObject } from 'react-router'
import { RequireAdmin } from './auth/RequireAdmin'
import { RequireAuth } from './auth/RequireAuth'
import { AppShell } from './components/AppShell'
import { LoginPage } from './pages/LoginPage'
import { ProjectPage } from './pages/ProjectPage'
import { ProjectsPage } from './pages/ProjectsPage'
import { TargetPage } from './pages/TargetPage'

export const routes: RouteObject[] = [
  { path: '/login', element: <LoginPage /> },
  { path: '/register', lazy: async () => ({ Component: (await import('./pages/RegisterPage')).RegisterPage }) },
  { path: '/reset-password', lazy: async () => ({ Component: (await import('./pages/ResetPasswordPage')).ResetPasswordPage }) },
  // Public: a shared report needs no session (F-15). Lazy, like the run page, for the chart library.
  { path: '/r/:token', lazy: async () => ({ Component: (await import('./pages/SharedRunPage')).SharedRunPage }) },
  {
    element: <RequireAuth />,
    children: [
      {
        element: <AppShell />,
        children: [
          { path: '/', element: <ProjectsPage /> },
          { path: '/projects/:id', element: <ProjectPage /> },
          { path: '/targets/:id', element: <TargetPage /> },
          // Lazy: the editor pulls in the chart library, which the other pages don't need.
          { path: '/scenarios/:id', lazy: async () => ({ Component: (await import('./pages/ScenarioPage')).ScenarioPage }) },
          { path: '/runs/:id', lazy: async () => ({ Component: (await import('./pages/RunPage')).RunPage }) },
          { path: '/runs/:a/compare/:b', lazy: async () => ({ Component: (await import('./pages/ComparePage')).ComparePage }) },
          {
            element: <RequireAdmin />,
            children: [
              // Lazy: most people never open them.
              { path: '/admin/agents', lazy: async () => ({ Component: (await import('./admin/AgentsPage')).AgentsPage }) },
              { path: '/admin/users', lazy: async () => ({ Component: (await import('./admin/UsersPage')).UsersPage }) },
              { path: '/admin/audit', lazy: async () => ({ Component: (await import('./admin/AuditPage')).AuditPage }) },
            ],
          },
        ],
      },
    ],
  },
]
