import type { RouteObject } from 'react-router'
import { RequireAuth } from './auth/RequireAuth'
import { AppShell } from './components/AppShell'
import { LoginPage } from './pages/LoginPage'
import { ProjectPage } from './pages/ProjectPage'
import { ProjectsPage } from './pages/ProjectsPage'
import { TargetPage } from './pages/TargetPage'

export const routes: RouteObject[] = [
  { path: '/login', element: <LoginPage /> },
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
        ],
      },
    ],
  },
]
