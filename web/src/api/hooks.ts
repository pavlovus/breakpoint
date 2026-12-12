import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { apiFetch, deleteJson, postJson, putJson } from './client'
import type { Project, Scenario, ScenarioDefinition, ScenarioSummary, Target } from './types'

// One place for query keys, so mutations invalidate exactly what they change.
export const keys = {
  projects: ['projects'] as const,
  project: (id: string) => ['projects', id] as const,
  targets: (projectId: string) => ['projects', projectId, 'targets'] as const,
  target: (id: string) => ['targets', id] as const,
  scenarios: (projectId: string) => ['projects', projectId, 'scenarios'] as const,
  scenario: (id: string) => ['scenarios', id] as const,
}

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
    mutationFn: () => postJson<Target>(`/api/targets/${id}/verify`),
    onSuccess: (target) => {
      client.setQueryData(keys.target(id), target)
      return client.invalidateQueries({ queryKey: keys.targets(target.projectId) })
    },
  })
}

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
