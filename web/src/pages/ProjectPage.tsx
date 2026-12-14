import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../api/client'
import { useCreateScenario, useCreateTarget, useProject, useRuns, useScenarios, useTargets } from '../api/hooks'
import { CiTokensTab } from '../ci/CiTokensTab'
import { errorMessage, formatDateTime } from '../components/format'
import { PlusIcon } from '../components/icons'
import { table } from '../components/table'
import { Alert, BackLink, Badge, Button, Card, EmptyState, inputClass, LinkList, LinkRow, pageTitleClass, QueryState, RunStatusBadge, TargetStatusBadge, VerdictBadge } from '../components/ui'
import { elapsedSeconds } from '../runs/status'
import { formatDuration } from '../scenarios/loadProfile'
import { defaultDefinition } from '../scenarios/form'

const TABS = [
  { id: 'targets', label: 'Targets' },
  { id: 'scenarios', label: 'Scenarios' },
  { id: 'runs', label: 'Runs' },
  { id: 'ci', label: 'CI tokens' },
] as const

type TabId = (typeof TABS)[number]['id']

export function ProjectPage() {
  const { id = '' } = useParams()
  const project = useProject(id)
  const [params, setParams] = useSearchParams()
  const tab = (TABS.find((t) => t.id === params.get('tab'))?.id ?? 'targets') satisfies TabId

  return (
    <div className="space-y-6">
      <div>
        <BackLink to="/">Projects</BackLink>
        <h1 className={`mt-2 ${pageTitleClass}`}>{project.data?.name ?? '\u00a0'}</h1>
      </div>
      <QueryState isPending={project.isPending} error={project.error} />
      {project.data ? (
        <>
          <nav className="flex gap-1 overflow-x-auto border-b border-rule" aria-label="Project sections">
            {TABS.map((t) => (
              <button
                key={t.id}
                type="button"
                aria-current={tab === t.id ? 'page' : undefined}
                // The browser morphs the underline from the old tab to the new one (view transition "tab-indicator").
                onClick={() => setParams({ tab: t.id }, { replace: true, viewTransition: true })}
                className={`relative cursor-pointer rounded-t-md px-3.5 pt-2 pb-3 text-sm font-medium whitespace-nowrap transition-colors duration-150 ${tab === t.id ? 'text-ink' : 'text-muted hover:text-ink'}`}
              >
                {t.label}
                {tab === t.id ? (
                  <span aria-hidden className="absolute inset-x-2 -bottom-px h-0.5 rounded-full bg-signal [view-transition-name:tab-indicator]" />
                ) : null}
              </button>
            ))}
          </nav>
          {tab === 'targets' ? <TargetsTab projectId={id} /> : null}
          {tab === 'scenarios' ? <ScenariosTab projectId={id} /> : null}
          {tab === 'runs' ? <RunsTab projectId={id} /> : null}
          {tab === 'ci' ? <CiTokensTab projectId={id} /> : null}
        </>
      ) : null}
    </div>
  )
}

function TargetsTab({ projectId }: { projectId: string }) {
  const targets = useTargets(projectId)
  const create = useCreateTarget(projectId)
  const navigate = useNavigate()
  const [origin, setOrigin] = useState('')
  const fieldError = create.error instanceof ApiError ? create.error.problem.errors?.origin?.[0] : undefined

  return (
    <div className="animate-fade space-y-4">
      <Card>
        <form
          className="flex flex-wrap items-end gap-3"
          onSubmit={(e) => {
            e.preventDefault()
            create.mutate(origin.trim(), { onSuccess: (target) => navigate(`/targets/${target.id}`, { viewTransition: true }) })
          }}
        >
          <label className="min-w-64 flex-1 text-sm">
            <span className="mb-1.5 block text-[13px] font-medium text-ink-soft">Add a target</span>
            <input className={`${inputClass} font-mono`} value={origin} placeholder="https://shop.example.com" onChange={(e) => setOrigin(e.target.value)} />
            <span className="mt-1.5 block text-xs text-muted">Only the origin (scheme and host). Test only systems you own or are authorized to test.</span>
          </label>
          <Button type="submit" className="mb-[1.375rem]" disabled={origin.trim() === '' || create.isPending}><PlusIcon />Add</Button>
        </form>
        {create.isError ? <div className="mt-3"><Alert>{fieldError ?? errorMessage(create.error)}</Alert></div> : null}
      </Card>
      <QueryState isPending={targets.isPending} error={targets.error} />
      {targets.data?.length === 0 ? <EmptyState>No targets yet.</EmptyState> : null}
      {targets.data && targets.data.length > 0 ? (
        <LinkList>
          {targets.data.map((t) => (
            <LinkRow key={t.id} to={`/targets/${t.id}`}>
              <span className="truncate font-mono text-sm">{t.origin}</span>
              <span className="flex shrink-0 items-center gap-3 text-xs text-muted">
                {t.status === 'Verified' ? <span className="hidden sm:inline">until {formatDateTime(t.verificationExpiresAt)}</span> : null}
                <TargetStatusBadge status={t.status} />
              </span>
            </LinkRow>
          ))}
        </LinkList>
      ) : null}
    </div>
  )
}

function ScenariosTab({ projectId }: { projectId: string }) {
  const scenarios = useScenarios(projectId)
  const targets = useTargets(projectId)
  const create = useCreateScenario(projectId)
  const navigate = useNavigate()
  const [targetId, setTargetId] = useState('')
  const chosen = targetId || targets.data?.[0]?.id || ''

  return (
    <div className="animate-fade space-y-4">
      <Card>
        {targets.data?.length === 0 ? (
          <p className="text-sm text-muted">Add a target first; every scenario runs against one target.</p>
        ) : (
          <div className="flex flex-wrap items-end gap-3">
            <label className="min-w-64 flex-1 text-sm">
              <span className="mb-1.5 block text-[13px] font-medium text-ink-soft">New scenario against</span>
              <select className={`${inputClass} font-mono`} value={chosen} onChange={(e) => setTargetId(e.target.value)}>
                {targets.data?.map((t) => <option key={t.id} value={t.id}>{t.origin}</option>)}
              </select>
            </label>
            <Button
              disabled={chosen === '' || create.isPending}
              onClick={() =>
                create.mutate(
                  { name: 'New scenario', targetId: chosen, definition: defaultDefinition() },
                  { onSuccess: (s) => navigate(`/scenarios/${s.id}`, { viewTransition: true }) },
                )
              }
            >
              <PlusIcon />
              New scenario
            </Button>
          </div>
        )}
        {create.isError ? <div className="mt-3"><Alert>{errorMessage(create.error)}</Alert></div> : null}
      </Card>
      <QueryState isPending={scenarios.isPending} error={scenarios.error} />
      {scenarios.data?.length === 0 ? <EmptyState>No scenarios yet.</EmptyState> : null}
      {scenarios.data && scenarios.data.length > 0 ? (
        <LinkList>
          {scenarios.data.map((s) => (
            <LinkRow key={s.id} to={`/scenarios/${s.id}`}>
              <span className="min-w-0">
                <span className="block truncate text-[15px] font-medium">{s.name}</span>
                <span className="mt-0.5 block truncate font-mono text-xs text-muted">{s.targetOrigin}</span>
              </span>
              <span className="shrink-0 text-right text-xs text-muted">
                <span className="block font-medium text-ink-soft">Version {s.version}</span>
                <span className="mt-0.5 hidden sm:block">Updated {formatDateTime(s.updatedAt)}</span>
              </span>
            </LinkRow>
          ))}
        </LinkList>
      ) : null}
    </div>
  )
}

/** FR-05 AC6: status, verdict, duration, label, trigger; newest first. Refreshes itself while a run is active. */
function RunsTab({ projectId }: { projectId: string }) {
  const [page, setPage] = useState(1)
  const runs = useRuns(projectId, page)
  const data = runs.data
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1

  return (
    <div className="animate-fade space-y-4">
      <QueryState isPending={runs.isPending} error={runs.error} />
      {data?.total === 0 ? <EmptyState>No runs yet. Open a scenario and start one.</EmptyState> : null}
      {data && data.items.length > 0 ? (
        <div className={table.wrap}>
          <table className="w-full text-sm">
            <caption className="sr-only">Runs of this project, newest first</caption>
            <thead className={table.head}>
              <tr>
                <th scope="col" className={`${table.th} text-left`}>Scenario</th>
                <th scope="col" className={`${table.th} text-left`}>Status</th>
                <th scope="col" className={`${table.th} text-left`}>Verdict</th>
                <th scope="col" className={`${table.th} text-right`}>Duration</th>
                <th scope="col" className={`${table.th} text-left`}>Label</th>
                <th scope="col" className={`${table.th} text-right`}>Queued</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((run) => {
                // Ended runs only: a running one shows its live time on its own page.
                const duration = run.endedAt === null ? null : elapsedSeconds(run, 0)
                return (
                  <tr key={run.id} className={table.row}>
                    <th scope="row" className={`${table.td} text-left font-normal`}>
                      <span className="flex items-center gap-2">
                        <Link to={`/runs/${run.id}`} viewTransition className="font-medium text-ink underline decoration-transparent decoration-2 underline-offset-4 transition-colors hover:decoration-signal">{run.scenarioName}</Link>
                        {run.trigger === 'CI' ? <Badge tone="neutral" dot={false}>CI</Badge> : null}
                        {run.isBaseline ? <Badge tone="accent" dot={false}>Baseline</Badge> : null}
                      </span>
                    </th>
                    <td className={table.td}><RunStatusBadge status={run.status} /></td>
                    <td className={table.td}><VerdictBadge verdict={run.verdict} /></td>
                    <td className={`${table.td} text-right text-ink-soft tabular-nums`}>{duration === null ? '—' : formatDuration(duration)}</td>
                    <td className={`${table.td} font-mono text-xs text-muted`}>{run.label ?? ''}</td>
                    <td className={`${table.td} text-right text-xs whitespace-nowrap text-muted`}>{formatDateTime(run.queuedAt)}</td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      ) : null}
      {pages > 1 ? (
        <nav className="flex items-center justify-end gap-2 text-sm" aria-label="Pages">
          <Button variant="secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>Newer</Button>
          <span className="px-2 text-muted tabular-nums">Page {page} of {pages}</span>
          <Button variant="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>Older</Button>
        </nav>
      ) : null}
    </div>
  )
}
