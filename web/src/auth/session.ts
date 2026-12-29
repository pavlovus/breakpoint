import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { apiFetch, postJson } from '../api/client'
import type { Me } from '../api/types'

export function useLogin() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (credentials: { email: string; password: string }) => postJson<Me>('/api/auth/login', credentials),
    onSuccess: (me) => client.setQueryData(['me'], me),
  })
}

/** F-22: whether people can create accounts themselves. */
export const useRegistration = () =>
  useQuery({ queryKey: ['registration'], queryFn: () => apiFetch<{ enabled: boolean }>('/api/auth/register'), staleTime: 60_000, retry: false })

export const useAskToRegister = () => useMutation({ mutationFn: (email: string) => postJson<void>('/api/auth/register', { email }) })

export function useCompleteRegistration() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (account: { token: string; displayName: string; password: string }) => postJson<Me>('/api/auth/register/complete', account),
    onSuccess: (me) => {
      // Whoever was signed in here before is not any more.
      client.clear()
      client.setQueryData(['me'], me)
    },
  })
}

/** ADR-064: whether people can ask for a reset link by email themselves. */
export const usePasswordReset = () =>
  useQuery({ queryKey: ['password-reset'], queryFn: () => apiFetch<{ byEmail: boolean }>('/api/auth/password-reset'), staleTime: 60_000, retry: false })

export const useAskToResetPassword = () => useMutation({ mutationFn: (email: string) => postJson<void>('/api/auth/password-reset', { email }) })

export const useSetNewPassword = () =>
  useMutation({ mutationFn: (reset: { token: string; password: string }) => postJson<void>('/api/auth/password-reset/complete', reset) })

export function useLogout() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => postJson<void>('/api/auth/logout'),
    // Drop every cached response of the previous user, then let the guard send us to /login.
    onSuccess: () => {
      client.clear()
      client.setQueryData(['me'], null)
    },
  })
}
