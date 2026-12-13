import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../api/client'
import { useCreateScenario, useCreateTarget, useProject, useRuns, useScenarios, useTargets } from '../api/hooks'
import { CiTokensTab } from '../ci/CiTokensTab'
import { errorMessage, formatDateTime } from '../components/format'
import { Alert, Button, Card, inputClass, QueryState, RunStatusBadge, TargetStatusBadge, VerdictBadge } from '../components/ui'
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
        <Link to="/" className="text-sm text-slate-500 hover:text-slate-800">← Projects</Link>
        <h1 className="mt-1 text-2xl font-semibold">{project.data?.name ?? ' '}</h1>
      </div>
      <QueryState isPending={project.isPending} error={project.error} />
      {project.data ? (
        <>
          <nav className="flex gap-1 border-b border-slate-200" aria-label="Project sections">
            {TABS.map((t) => (
              <button
                key={t.id}
                type="button"
                aria-current={tab === t.id ? 'page' : undefined}
                onClick={() => setParams({ tab: t.id }, { replace: true })}
                className={`-mb-px border-b-2 px-3 py-2 text-sm font-medium ${tab === t.id ? 'border-orange-600 text-slate-900' : 'border-transparent text-slate-500 hover:text-slate-800'}`}
              >
                {t.label}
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
    <div className="space-y-4">
      <Card>
        <form
          className="flex items-end gap-3"
          onSubmit={(e) => {
            e.preventDefault()
            create.mutate(origin.trim(), { onSuccess: (target) => navigate(`/targets/${target.id}`) })
          }}
        >
          <label className="flex-1 text-sm">
            <span className="mb-1 block font-medium text-slate-700">Add a target</span>
            <input className={inputClass} value={origin} placeholder="https://shop.example.com" onChange={(e) => setOrigin(e.target.value)} />
            <span className="mt-1 block text-xs text-slate-500">Only the origin (scheme and host). Test only systems you own or are authorized to test.</span>
          </label>
          <Button type="submit" disabled={origin.trim() === '' || create.isPending}>Add</Button>
        </form>
        {create.isError ? <div className="mt-3"><Alert>{fieldError ?? errorMessage(create.error)}</Alert></div> : null}
      </Card>
      <QueryState isPending={targets.isPending} error={targets.error} />
      {targets.data?.length === 0 ? <p className="text-sm text-slate-600">No targets yet.</p> : null}
      <ul className="divide-y divide-slate-200 overflow-hidden rounded-lg border border-slate-200 bg-white">
        {targets.data?.map((t) => (
          <li key={t.id}>
            <Link to={`/targets/${t.id}`} className="flex items-center justify-between px-5 py-3 hover:bg-slate-50">
              <span className="font-mono text-sm">{t.origin}</span>
              <span className="flex items-center gap-3 text-xs text-slate-500">
                {t.status === 'Verified' ? `until ${formatDateTime(t.verificationExpiresAt)}` : null}
                <TargetStatusBadge status={t.status} />
              </span>
            </Link>
          </li>
        ))}
      </ul>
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
    <div className="space-y-4">
      <Card>
        {targets.data?.length === 0 ? (
          <p className="text-sm text-slate-600">Add a target first; every scenario runs against one target.</p>
        ) : (
          <div className="flex items-end gap-3">
            <label className="flex-1 text-sm">
              <span className="mb-1 block font-medium text-slate-700">New scenario against</span>
              <select className={inputClass} value={chosen} onChange={(e) => setTargetId(e.target.value)}>
                {targets.data?.map((t) => <option key={t.id} value={t.id}>{t.origin}</option>)}
              </select>
            </label>
            <Button
              disabled={chosen === '' || create.isPending}
              onClick={() =>
                create.mutate(
                  { name: 'New scenario', targetId: chosen, definition: defaultDefinition() },
                  { onSuccess: (s) => navigate(`/scenarios/${s.id}`) },
                )
              }
            >
              New scenario
            </Button>
          </div>
        )}
        {create.isError ? <div className="mt-3"><Alert>{errorMessage(create.error)}</Alert></div> : null}
      </Card>
      <QueryState isPending={scenarios.isPending} error={scenarios.error} />
      {scenarios.data?.length === 0 ? <p className="text-sm text-slate-600">No scenarios yet.</p> : null}
      <ul className="divide-y divide-slate-200 overflow-hidden rounded-lg border border-slate-200 bg-white">
        {scenarios.data?.map((s) => (
          <li key={s.id}>
            <Link to={`/scenarios/${s.id}`} className="flex items-center justify-between px-5 py-3 hover:bg-slate-50">
              <span>
                <span className="font-medium">{s.name}</span>
                <span className="ml-2 font-mono text-xs text-slate-500">{s.targetOrigin}</span>
              </span>
              <span className="text-xs text-slate-500">v{s.version} · updated {formatDateTime(s.updatedAt)}</span>
            </Link>
          </li>
        ))}
      </ul>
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
    <div className="space-y-4">
      <QueryState isPending={runs.isPending} error={runs.error} />
      {data?.total === 0 ? <p className="text-sm text-slate-600">No runs yet. Open a scenario and start one.</p> : null}
      {data && data.items.length > 0 ? (
        <div className="overflow-x-auto rounded-lg border border-slate-200 bg-white">
          <table className="w-full text-sm">
            <caption className="sr-only">Runs of this project, newest first</caption>
            <thead className="text-xs text-slate-500">
              <tr className="border-b border-slate-200">
                <th scope="col" className="px-5 py-2 text-left font-medium">Scenario</th>
                <th scope="col" className="px-3 py-2 text-left font-medium">Status</th>
                <th scope="col" className="px-3 py-2 text-left font-medium">Verdict</th>
                <th scope="col" className="px-3 py-2 text-right font-medium">Duration</th>
                <th scope="col" className="px-3 py-2 text-left font-medium">Label</th>
                <th scope="col" className="px-5 py-2 text-right font-medium">Queued</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((run) => {
                // Ended runs only: a running one shows its live time on its own page.
                const duration = run.endedAt === null ? null : elapsedSeconds(run, 0)
                return (
                  <tr key={run.id} className="border-b border-slate-100 last:border-0 hover:bg-slate-50">
                    <th scope="row" className="px-5 py-2 text-left font-normal">
                      <Link to={`/runs/${run.id}`} className="font-medium text-slate-900 underline-offset-2 hover:underline">{run.scenarioName}</Link>
                      {run.trigger === 'CI' ? <span className="ml-2 rounded bg-slate-100 px-1.5 py-0.5 text-xs text-slate-600">CI</span> : null}
                      {run.isBaseline ? <span className="ml-2 rounded bg-indigo-100 px-1.5 py-0.5 text-xs text-indigo-800">Baseline</span> : null}
                    </th>
                    <td className="px-3 py-2"><RunStatusBadge status={run.status} /></td>
                    <td className="px-3 py-2"><VerdictBadge verdict={run.verdict} /></td>
                    <td className="px-3 py-2 text-right tabular-nums text-slate-600">{duration === null ? '—' : formatDuration(duration)}</td>
                    <td className="px-3 py-2 font-mono text-xs text-slate-600">{run.label ?? ''}</td>
                    <td className="px-5 py-2 text-right text-xs text-slate-500">{formatDateTime(run.queuedAt)}</td>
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
          <span className="text-slate-600">Page {page} of {pages}</span>
          <Button variant="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>Older</Button>
        </nav>
      ) : null}
    </div>
  )
}
