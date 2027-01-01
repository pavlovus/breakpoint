import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { apiFetch, postJson } from '../api/client'
import type { AdminUser, Agent, AgentCredentials, AuditPage, Me, PasswordResetLink } from '../api/types'

/** Agents report every 10 s, so an open page is never much older than what the server knows. */
export const AGENTS_POLL_MS = 10_000

export const adminKeys = {
  agents: ['admin', 'agents'] as const,
  users: ['admin', 'users'] as const,
  killSwitch: ['admin', 'kill-switch'] as const,
  /** Prefix of every audit page. */
  audit: ['admin', 'audit'] as const,
  auditPage: (page: number) => ['admin', 'audit', page] as const,
}

export const useAgents = () =>
  useQuery({ queryKey: adminKeys.agents, queryFn: () => apiFetch<Agent[]>('/api/admin/agents'), refetchInterval: AGENTS_POLL_MS })

/** Every admin action also adds an audit entry, so the cached audit pages are stale after it. */
function useAdminMutation<TInput, TResult>(mutationFn: (input: TInput) => Promise<TResult>, changed: readonly string[]) {
  const client = useQueryClient()
  return useMutation({
    mutationFn,
    onSuccess: () => Promise.all([client.invalidateQueries({ queryKey: changed }), client.invalidateQueries({ queryKey: adminKeys.audit })]),
  })
}

export const useRegisterAgent = () =>
  useAdminMutation((input: { name: string; region: string | null }) => postJson<AgentCredentials>('/api/admin/agents', input), adminKeys.agents)

export const useRotateAgent = () =>
  useAdminMutation((id: string) => postJson<AgentCredentials>(`/api/admin/agents/${id}/rotate`), adminKeys.agents)

export const useSetAgentEnabled = () =>
  useAdminMutation(
    ({ id, enabled }: { id: string; enabled: boolean }) => postJson<Agent>(`/api/admin/agents/${id}/${enabled ? 'enable' : 'disable'}`),
    adminKeys.agents,
  )

export const useUsers = () => useQuery({ queryKey: adminKeys.users, queryFn: () => apiFetch<AdminUser[]>('/api/admin/users') })

export const useSetUserEnabled = () =>
  useAdminMutation(({ id, enabled }: { id: string; enabled: boolean }) => postJson<void>(`/api/admin/users/${id}/${enabled ? 'enable' : 'disable'}`), adminKeys.users)

export const useCreatePasswordResetLink = () =>
  useAdminMutation((user: AdminUser) => postJson<PasswordResetLink>(`/api/admin/users/${user.id}/password-reset-link`), adminKeys.users)

export interface NewUser {
  email: string
  displayName: string
  password: string
  isAdmin: boolean
}

export const useCreateUser = () => useAdminMutation((user: NewUser) => postJson<Me>('/api/admin/users', user), adminKeys.users)

export const useAudit = (page: number) =>
  useQuery({ queryKey: adminKeys.auditPage(page), queryFn: () => apiFetch<AuditPage>(`/api/admin/audit?page=${page}&pageSize=50`) })

export const useKillSwitch = () =>
  useQuery({ queryKey: adminKeys.killSwitch, queryFn: () => apiFetch<{ enabled: boolean }>('/api/admin/kill-switch') })

export function useSetKillSwitch() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (enabled: boolean) => postJson<{ enabled: boolean }>('/api/admin/kill-switch', { enabled }),
    onSuccess: (state) => {
      client.setQueryData(adminKeys.killSwitch, state)
      // Runs were stopped, agents became free: whatever is on screen is out of date.
      return client.invalidateQueries({ predicate: (q) => q.queryKey[0] !== 'me' && q.queryKey[1] !== 'kill-switch' })
    },
  })
}
