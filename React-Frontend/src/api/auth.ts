import type { RoleId } from '../types'
import { api } from './client'
import { setToken } from './token'

/** The person as the backend sends them (same fields as the directory the portal already shows). */
export interface ApiUser {
  id: string
  email: string
  name: string
  roleId: RoleId
  customRoleId: string | null
  envId: 'dub' | 'auh' | 'ast' | 'ai' | null
  status: 'invited' | 'active' | 'disabled'
  canExport: boolean
  msAccess: boolean | null
  hasMsAccess: boolean
}

export interface ApiSession {
  token: string
  expiresAt: string
  user: ApiUser
}

/** First sign-in with the invitation link. 1 Dec (owner): the person sets their own password here (the server stores only a hash). */
export async function acceptInvitation(code: string, name?: string, password?: string): Promise<ApiSession> {
  const s = await api.post<ApiSession>('/auth/accept', { code, name, password })
  setToken(s.token)
  return s
}

/**
 * Later sign-ins. 1 Dec (owner): email and password (Login-New-Domain-Backend-Spec.md). `credential` is still sent as the email so a
 * development backend that reads only `credential` keeps working; a company sign-in token (SSO) can use the same field later.
 */
export async function signInWith(email: string, password?: string): Promise<ApiSession> {
  const s = await api.post<ApiSession>('/auth/sign-in', { credential: email, email, password })
  setToken(s.token)
  return s
}

/** Who the stored token belongs to (restores the session when the page reloads). */
export const whoAmI = () => api.get<ApiUser>('/auth/me')

export async function signOutOfApi() {
  try {
    await api.post<void>('/auth/sign-out')
  } finally {
    setToken(null)
  }
}
