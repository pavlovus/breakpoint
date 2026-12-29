import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ApiError, apiFetch, deleteJson, postJson, putJson } from './client'
import { mergePoints } from '../runs/live'
import { isActive } from '../runs/status'
import type { CiToken, CiTokenCreated, Project, Run, RunComparison, RunPage, RunPoint, RunReport, Scenario, ScenarioDefinition, ScenarioSummary, SharedRun, ShareLinkCreated, Target, TrendPoint, VerificationMethod } from './types'

/** While a run is active, its REST data is re-read this often: the fallback when live updates are missed (ADR-036). */
export const ACTIVE_RUN_POLL_MS = 5000

// One place for query keys, so mutations invalidate exactly what they change.
export const keys = {
  projects: ['projects'] as const,
  project: (id: string) => ['projects', id] as const,
  targets: (projectId: string) => ['projects', projectId, 'targets'] as const,
  target: (id: string) => ['targets', id] as const,
  scenarios: (projectId: string) => ['projects', projectId, 'scenarios'] as const,
  scenario: (id: string) => ['scenarios', id] as const,
  scenarioTrend: (id: string) => ['scenarios', id, 'trend'] as const,
  /** Prefix of every runs page of a project. */
  projectRuns: (projectId: string) => ['projects', projectId, 'runs'] as const,
  runsPage: (projectId: string, page: number) => ['projects', projectId, 'runs', page] as const,
  // Run keys share the ['runs', id] prefix: invalidate them with `exact: true` to touch only one.
  run: (id: string) => ['runs', id] as const,
  runScenario: (id: string) => ['runs', id, 'scenario'] as const,
  runSeries: (id: string) => ['runs', id, 'series'] as const,
  runReport: (id: string) => ['runs', id, 'report'] as const,
  ciTokens: (projectId: string) => ['projects', projectId, 'ci-tokens'] as const,
  runBaseline: (id: string) => ['runs', id, 'baseline'] as const,
  runTelemetry: (id: string) => ['runs', id, 'telemetry'] as const,
  runShare: (id: string) => ['runs', id, 'share'] as const,
  shared: (token: string) => ['shared', token] as const,
  comparison: (baselineId: string, currentId: string) => ['comparisons', baselineId, currentId] as const,
}

export const useScenarioTrend = (id: string) =>
  useQuery({ queryKey: keys.scenarioTrend(id), queryFn: () => apiFetch<TrendPoint[]>(`/api/scenarios/${id}/trend`) })

export const useProjects = () => useQuery({ queryKey: keys.projects, queryFn: () => apiFetch<Project[]>('/api/projects') })

export const useProject = (id: string) =>
  useQuery({ queryKey: keys.project(id), queryFn: () => apiFetch<Project>(`/api/projects/${id}`) })

export function useCreateProject() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (name: string) => postJson<Project>('/api/projects', { name }),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.projects }),
  })
}

export const useTargets = (projectId: string) =>
  useQuery({ queryKey: keys.targets(projectId), queryFn: () => apiFetch<Target[]>(`/api/projects/${projectId}/targets`) })

export const useTarget = (id: string) =>
  useQuery({ queryKey: keys.target(id), queryFn: () => apiFetch<Target>(`/api/targets/${id}`) })

export function useCreateTarget(projectId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (origin: string) => postJson<Target>(`/api/projects/${projectId}/targets`, { origin }),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.targets(projectId) }),
  })
}

export function useVerifyTarget(id: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (method: VerificationMethod) => postJson<Target>(`/api/targets/${id}/verify`, { method }),
    onSuccess: (target) => {
      client.setQueryData(keys.target(id), target)
      return client.invalidateQueries({ queryKey: keys.targets(target.projectId) })
    },
  })
}

/** F-14: null or blank clears it. */
export function useSetAppInsights(id: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (resourceId: string | null) => putJson<Target>(`/api/targets/${id}/app-insights`, { resourceId }),
    onSuccess: (target) => {
      client.setQueryData(keys.target(id), target)
      // The link of every run against this target may have appeared or gone.
      return client.invalidateQueries({ predicate: (q) => q.queryKey[0] === 'runs' && q.queryKey[2] === 'telemetry' })
    },
  })
}

/** F-14: the portal link of the run's target telemetry; null when the target has no App Insights set. */
export const useTelemetryLink = (runId: string, enabled: boolean) =>
  useQuery({
    queryKey: keys.runTelemetry(runId),
    queryFn: () => apiFetch<{ url: string | null }>(`/api/runs/${runId}/telemetry`),
    enabled,
  })

export function useDeleteTarget(target: Target | undefined) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => deleteJson(`/api/targets/${target?.id}`),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.targets(target?.projectId ?? '') }),
  })
}

export const useScenarios = (projectId: string) =>
  useQuery({
    queryKey: keys.scenarios(projectId),
    queryFn: () => apiFetch<ScenarioSummary[]>(`/api/projects/${projectId}/scenarios`),
  })

export const useScenario = (id: string) =>
  useQuery({ queryKey: keys.scenario(id), queryFn: () => apiFetch<Scenario>(`/api/scenarios/${id}`) })

export interface ScenarioPayload {
  name: string
  targetId: string
  definition: ScenarioDefinition
  version?: number
}

export function useCreateScenario(projectId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (payload: ScenarioPayload) => postJson<Scenario>(`/api/projects/${projectId}/scenarios`, payload),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.scenarios(projectId) }),
  })
}

export function useUpdateScenario(id: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (payload: ScenarioPayload) => putJson<Scenario>(`/api/scenarios/${id}`, payload),
    onSuccess: (scenario) => {
      client.setQueryData(keys.scenario(id), scenario)
      return client.invalidateQueries({ queryKey: keys.scenarios(scenario.projectId) })
    },
  })
}

export function useDeleteScenario(scenario: Scenario | undefined) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => deleteJson(`/api/scenarios/${scenario?.id}`),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.scenarios(scenario?.projectId ?? '') }),
  })
}

export const useRuns = (projectId: string, page: number) =>
  useQuery({
    queryKey: keys.runsPage(projectId, page),
    queryFn: () => apiFetch<RunPage>(`/api/projects/${projectId}/runs?page=${page}&pageSize=20`),
    refetchInterval: (query) => (query.state.data?.items.some((r) => isActive(r.status)) ? ACTIVE_RUN_POLL_MS : false),
  })

export const useRun = (id: string) =>
  useQuery({
    queryKey: keys.run(id),
    queryFn: () => apiFetch<Run>(`/api/runs/${id}`),
    refetchInterval: (query) => (query.state.data && isActive(query.state.data.status) ? ACTIVE_RUN_POLL_MS : false),
  })

/** The scenario the run executed. Immutable (ADR-006), so it is read once. */
export const useRunScenario = (id: string) =>
  useQuery({
    queryKey: keys.runScenario(id),
    queryFn: () => apiFetch<ScenarioDefinition>(`/api/runs/${id}/scenario`),
    staleTime: Infinity,
  })

/**
 * Per-second points of the whole run. The fetched history is merged into what is cached, read after the answer
 * arrived, so points pushed live while the request was on its way are kept (join first, then fetch; ADR-036).
 * `poll` re-reads the history while live updates are not connected.
 */
export function useRunSeries(id: string, { poll }: { poll: boolean }) {
  const client = useQueryClient()
  return useQuery({
    queryKey: keys.runSeries(id),
    queryFn: async () => {
      const history = await apiFetch<RunPoint[]>(`/api/runs/${id}/series`)
      return mergePoints(client.getQueryData<RunPoint[]>(keys.runSeries(id)) ?? [], history)
    },
    refetchInterval: poll ? ACTIVE_RUN_POLL_MS : false,
  })
}

/** Only for an ended run: the API answers 409 before that. */
export const useRunReport = (id: string, enabled: boolean) =>
  useQuery({
    queryKey: keys.runReport(id),
    queryFn: () => apiFetch<RunReport>(`/api/runs/${id}/report`),
    enabled,
  })

export function useStartRun(scenarioId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (label: string | null) => postJson<Run>(`/api/scenarios/${scenarioId}/runs`, { label }),
    onSuccess: (run) => {
      client.setQueryData(keys.run(run.id), run)
      return client.invalidateQueries({ queryKey: keys.projectRuns(run.projectId) })
    },
  })
}

export function useCancelRun(id: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => postJson<Run>(`/api/runs/${id}/cancel`),
    onSuccess: (run) => {
      client.setQueryData(keys.run(id), run)
      return client.invalidateQueries({ queryKey: keys.projectRuns(run.projectId) })
    },
  })
}

export const useCiTokens = (projectId: string) =>
  useQuery({ queryKey: keys.ciTokens(projectId), queryFn: () => apiFetch<CiToken[]>(`/api/projects/${projectId}/ci-tokens`) })

export function useCreateCiToken(projectId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (name: string) => postJson<CiTokenCreated>(`/api/projects/${projectId}/ci-tokens`, { name }),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.ciTokens(projectId) }),
  })
}

export function useRevokeCiToken(projectId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => deleteJson(`/api/ci-tokens/${id}`),
    onSuccess: () => client.invalidateQueries({ queryKey: keys.ciTokens(projectId) }),
  })
}

/** The baseline of the run's scenario, or null when it has none (404). */
export const useBaseline = (runId: string, enabled: boolean) =>
  useQuery({
    queryKey: keys.runBaseline(runId),
    queryFn: async () => {
      try {
        return await apiFetch<Run>(`/api/runs/${runId}/baseline`)
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) return null
        throw error
      }
    },
    enabled,
  })

export function useMarkBaseline(runId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => postJson<Run>(`/api/runs/${runId}/baseline`),
    onSuccess: (run) => {
      client.setQueryData(keys.run(run.id), run)
      // The previous baseline lost its mark, and every run of the scenario now has a new baseline.
      return Promise.all([
        client.invalidateQueries({ predicate: (q) => q.queryKey[0] === 'runs' && q.queryKey[2] === 'baseline' }),
        client.invalidateQueries({ predicate: (q) => q.queryKey[0] === 'runs' && q.queryKey.length === 2 && q.queryKey[1] !== run.id }),
        client.invalidateQueries({ queryKey: keys.projectRuns(run.projectId) }),
      ])
    },
  })
}

export const useComparison = (baselineId: string, currentId: string) =>
  useQuery({
    queryKey: keys.comparison(baselineId, currentId),
    queryFn: () => apiFetch<RunComparison>(`/api/runs/${baselineId}/compare/${currentId}`),
  })

/** F-15: when the run's active share link was created; null when it has none. */
export const useShareLink = (runId: string, enabled: boolean) =>
  useQuery({
    queryKey: keys.runShare(runId),
    queryFn: async () => {
      try {
        return await apiFetch<{ createdAt: string }>(`/api/runs/${runId}/share`)
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) return null
        throw error
      }
    },
    enabled,
  })

/** F-15: a new link replaces the active one, whose token stops working. */
export function useCreateShareLink(runId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => postJson<ShareLinkCreated>(`/api/runs/${runId}/share`),
    onSuccess: (created) => client.setQueryData(keys.runShare(runId), { createdAt: created.createdAt }),
  })
}

export function useRevokeShareLink(runId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => deleteJson(`/api/runs/${runId}/share`),
    onSuccess: () => client.setQueryData(keys.runShare(runId), null),
  })
}

const SHARED_POLL_MS = 5000

/** F-15: the public, read-only view; no session needed. */
export const useSharedRun = (token: string) =>
  useQuery({
    queryKey: keys.shared(token),
    queryFn: () => apiFetch<SharedRun>(`/api/shared/${encodeURIComponent(token)}`),
    retry: false,
    // Live by asking again (ADR-058), until the run ended or the link stopped working.
    refetchInterval: ({ state }) =>
      state.data && isActive(state.data.status) && !(state.error instanceof ApiError && state.error.status === 404) ? SHARED_POLL_MS : false,
  })
