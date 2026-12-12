import { useMutation, useQueryClient } from '@tanstack/react-query'
import { postJson } from '../api/client'
import type { Me } from './me'

export function useLogin() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (credentials: { email: string; password: string }) => postJson<Me>('/api/auth/login', credentials),
    onSuccess: (me) => client.setQueryData(['me'], me),
  })
}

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
