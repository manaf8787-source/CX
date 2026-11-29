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

/** First sign-in with the invitation link. */
export async function acceptInvitation(code: string, name?: string): Promise<ApiSession> {
  const s = await api.post<ApiSession>('/auth/accept', { code, name })
  setToken(s.token)
  return s
}

/** Later sign-ins: the credential is the company sign-in token (SSO) once it exists; in development it is the email. */
export async function signInWith(credential: string): Promise<ApiSession> {
  const s = await api.post<ApiSession>('/auth/sign-in', { credential })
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
