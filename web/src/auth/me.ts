import { useQuery } from '@tanstack/react-query'
import { ApiError, apiFetch } from '../api/client'

export interface Me {
  id: string
  email: string
  displayName: string
  roles: string[]
}

/** The signed-in user, or `null` when the API says 401 (not signed in). Other errors propagate. */
export async function getMe(): Promise<Me | null> {
  try {
    return await apiFetch<Me>('/api/auth/me')
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) {
      return null
    }
    throw error
  }
}

export function useMe() {
  return useQuery({ queryKey: ['me'], queryFn: getMe, staleTime: 60_000, retry: false })
}

/** Decides what the UI offers; every admin endpoint checks the role itself. */
export const isAdmin = (me: Me | null | undefined) => me?.roles.includes('Admin') ?? false
