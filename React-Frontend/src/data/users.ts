import { useSyncExternalStore } from 'react'
import type { EnvId, RoleId } from '../types'
import { setPersonGrants } from '../auth/grants'
import { apiEnabled } from '../api/config'
import { api, ApiError } from '../api/client'
import { boot, SYNC_ERROR_EVENT } from '../api/collections'
import type { ApiUser } from '../api/auth'

/**
 * The user directory (owner's request, 19 Nov): nobody picks a role on the sign-in screen any more. A super admin invites people by
 * email and gives each one a role; the invited person opens the invitation, sets a password and is signed in with that role.
 *
 * Prototype only: the directory lives in this browser's localStorage, no email is sent (the admin copies the invitation link) and
 * the password is not stored or checked. In the real platform this is the company sign-in and the directory behind it.
 */
export type UserStatus = 'invited' | 'active' | 'disabled'

export interface PortalUser {
  id: string
  email: string
  name: string
  roleId: RoleId
  /** Set when `roleId` is 'custom': which custom role (data/customRoles.ts). */
  customRoleId?: string
  /** Set for an Environment manager: which of the three environments is theirs. */
  envId?: EnvId
  status: UserStatus
  /** ISO date of the invitation. */
  invitedAt: string
  /** ISO date the invitation was accepted (the first sign-in). */
  activatedAt?: string
  /** The invitation code in the link; cleared once accepted. */
  inviteToken?: string
  /** Who sent the invitation (a user id). */
  invitedBy?: string
  /**
   * 26 Nov (owner): "Export data" is a privilege of its own, given per person by the Super admin or an Admin, never by role.
   * The export buttons show on every page for everyone; only a person with this switch on can use them. Off by default.
   */
  canExport?: boolean
  /**
   * 29 Nov (owner): access to Mystery shopper, given per person by the CX manager (or the Super admin). On for the CX side by default;
   * the CX manager can take it from a CX team member or give it to anyone else (the Internal Audit and Marketing Lead, for example).
   * Unset means the default for the role.
   */
  msAccess?: boolean
}

/** Whether a person may open Mystery shopper: the CX manager always; others by their own switch, or the role's default. */
export function hasMsAccess(u: Pick<PortalUser, 'roleId' | 'msAccess'>): boolean {
  if (u.roleId === 'cxmgr' || u.roleId === 'shopper') return true
  return u.msAccess ?? u.roleId === 'cxteam'
}

const STORAGE_KEY = 'psicx.users'

/** The sample directory on first run: one super admin plus one account per main role, so the demo still works end to end. */
const SEED_DATE = '2026-11-19T07:00:00.000Z'
const ADDED_SEED_IDS = ['u-cxteam2', 'u-cxteam3', 'u-admin2', 'u-viewer', 'u-env2', 'u-env3', 'u-env4', 'u-salessupport', 'u-hrdir', 'u-hrspec', 'u-hrofficer']

export const SEED_USERS: PortalUser[] = [
  {
    id: 'u-admin',
    email: 'admin@psi.sample',
    name: 'Super admin',
    roleId: 'admin',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    canExport: true,
  },
  {
    id: 'u-admin2',
    email: 'admin2@psi.sample',
    name: 'Admin',
    roleId: 'useradmin',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-viewer',
    email: 'reporting.viewer@psi.sample',
    name: 'Reporting viewer',
    roleId: 'custom',
    customRoleId: 'cr-reporting-viewer',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-cxmgr',
    email: 'cx.manager@psi.sample',
    name: 'CX manager',
    roleId: 'cxmgr',
    status: 'active',
    canExport: true,
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-cxteam',
    email: 'cx.team@psi.sample',
    name: 'Abeer',
    roleId: 'cxteam',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-cxteam2',
    email: 'cx.team2@psi.sample',
    name: 'Muhannad',
    roleId: 'cxteam',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-cxteam3',
    email: 'cx.team3@psi.sample',
    name: 'Dina',
    roleId: 'cxteam',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-env',
    email: 'env.manager@psi.sample',
    name: 'Dubai CEO',
    roleId: 'envmgmt',
    envId: 'dub',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-env2',
    email: 'env.manager.auh@psi.sample',
    name: 'Firas',
    roleId: 'envmgmt',
    envId: 'auh',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-env3',
    email: 'env.manager.assets@psi.sample',
    name: 'Niveen',
    roleId: 'envmgmt',
    envId: 'ast',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  // 23 Nov: the fourth environment, PSI-AI; its CEO's name is still to come
  {
    id: 'u-env4',
    email: 'env.manager.ai@psi.sample',
    name: 'PSI-AI CEO',
    roleId: 'envmgmt',
    envId: 'ai',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-salessupport',
    email: 'sales.support@psi.sample',
    name: 'Sales support',
    roleId: 'custom',
    customRoleId: 'cr-sales-support',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-mkt',
    email: 'marketing@psi.sample',
    name: 'Marketing manager',
    roleId: 'marketing',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  // 22 Nov: the HR side, for the HR performance page (sample people until HR names them)
  {
    id: 'u-hrdir',
    email: 'hr.director@psi.sample',
    name: 'HR director',
    roleId: 'hrmgr',
    status: 'active',
    // 29 Nov (owner): the HR director extracts the HR data (still per person: the Super admin can switch it off in Users)
    canExport: true,
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-hrspec',
    email: 'hr.specialist@psi.sample',
    name: 'HR specialist',
    roleId: 'hrspec',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    // 29 Nov (owner): receives the HR referrals from mystery shopper cases
    id: 'u-hrofficer',
    email: 'hr.officer@psi.sample',
    name: 'HR officer',
    roleId: 'hrofficer',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-ld',
    email: 'ld@psi.sample',
    name: 'L&D manager',
    roleId: 'ld',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  {
    id: 'u-audit',
    email: 'audit@psi.sample',
    name: 'Internal Audit and Marketing Lead',
    roleId: 'auditmkt',
    status: 'active',
    invitedAt: SEED_DATE,
    activatedAt: SEED_DATE,
    invitedBy: 'u-admin',
  },
  // one open invitation, so the admin page shows what an invited (not yet active) person looks like
  {
    id: 'u-aslead',
    email: 'aftersales.lead@psi.sample',
    name: 'After-Sales team lead',
    roleId: 'aslead',
    status: 'invited',
    invitedAt: SEED_DATE,
    inviteToken: 'inv-sample-aslead',
    invitedBy: 'u-admin',
  },
]

let users: PortalUser[] = read()
const listeners = new Set<() => void>()

/** The backend's person in the directory's own shape. */
export function fromApiUser(u: ApiUser & { invitedAt?: string; activatedAt?: string | null; invitedBy?: string | null }): PortalUser {
  return {
    id: u.id,
    email: u.email,
    name: u.name,
    roleId: u.roleId,
    customRoleId: u.customRoleId ?? undefined,
    envId: u.envId ?? undefined,
    status: u.status,
    invitedAt: u.invitedAt ?? new Date(0).toISOString(),
    activatedAt: u.activatedAt ?? undefined,
    invitedBy: u.invitedBy ?? undefined,
    canExport: u.canExport,
    msAccess: u.msAccess ?? undefined,
  }
}

function read(): PortalUser[] {
  // With the backend on, the directory is the backend's (loaded when the portal opened); the sample directory is not used.
  if (apiEnabled) return boot.directory.map(fromApiUser)
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    if (raw) {
      const parsed = JSON.parse(raw) as PortalUser[]
      if (Array.isArray(parsed) && parsed.length > 0) {
        // sample people added after a browser first stored the directory (the extra CX team members for the call assignments)
        const extra = SEED_USERS.filter((u) => ADDED_SEED_IDS.includes(u.id) && !parsed.some((x) => x.id === u.id)).map((u) => ({ ...u }))
        // the three CX team members carry names now (they were "CX team member" in an earlier version of the sample directory)
        const NAMES: Record<string, [string, string]> = {
          'u-cxteam': ['CX team member', 'Abeer'],
          'u-cxteam2': ['Second CX team member', 'Muhannad'],
          'u-cxteam3': ['Third CX team member', 'Dina'],
          'u-env': ['Environment manager', 'Dubai CEO'],
          'u-env2': ['Abu Dhabi environment manager', 'Firas'],
          'u-env3': ['PSI Assets environment manager', 'Niveen'],
        }
        const renamed = parsed
          .map((u) => (NAMES[u.id] && u.name === NAMES[u.id][0] ? { ...u, name: NAMES[u.id][1] } : u))
          // a directory stored before the export privilege (26 Nov) takes the sample default for it once
          .map((u) => ('canExport' in u ? u : { ...u, canExport: SEED_USERS.find((x) => x.id === u.id)?.canExport ?? false }))
        return [...renamed, ...extra]
      }
    }
  } catch {
    /* storage unavailable: the seed lasts until reload */
  }
  return SEED_USERS.map((u) => ({ ...u }))
}

function write(next: PortalUser[]) {
  users = next
  if (apiEnabled) {
    listeners.forEach((l) => l())
    return
  }
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(next))
  } catch {
    /* ignore */
  }
  listeners.forEach((l) => l())
}

/**
 * With the backend on, a change to the directory is also sent to it. The screen changes at once; the backend's answer then replaces
 * the row (it is the one that decides), and a refusal puts the directory back as the backend has it.
 */
function send(call: () => Promise<unknown>, email?: string) {
  if (!apiEnabled) return
  // a role made in the same step is on the server before the person is invited with it
  void import('./customRoles')
    .then((m) => m.customRolesSettled())
    .then(call)
    .then((answer) => {
      const a = answer as ApiUser | { user: ApiUser; inviteToken: string } | undefined
      if (!a) return
      const row = 'user' in a ? { ...fromApiUser(a.user), inviteToken: a.inviteToken } : fromApiUser(a)
      write(users.map((u) => (u.id === row.id || (email && u.email === email) ? { ...u, ...row } : u)))
    })
    .catch(async (e: Error) => {
      window.dispatchEvent(new CustomEvent(SYNC_ERROR_EVENT, { detail: { name: 'users', message: e.message } }))
      const fresh = await api.get<ApiUser[]>('/users').catch(() => undefined)
      if (fresh) write(fresh.map(fromApiUser))
    })
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export function listUsers(): PortalUser[] {
  return users
}

export function normaliseEmail(email: string): string {
  return email.trim().toLowerCase()
}

export function findUserByEmail(email: string): PortalUser | undefined {
  const key = normaliseEmail(email)
  return users.find((u) => u.email === key)
}

export function findUserByToken(token: string): PortalUser | undefined {
  return users.find((u) => u.inviteToken === token)
}

export function findUserById(id: string): PortalUser | undefined {
  return users.find((u) => u.id === id)
}

function token(): string {
  const alphabet = 'abcdefghjkmnpqrstuvwxyz23456789'
  let out = 'inv-'
  for (let i = 0; i < 10; i++) out += alphabet[Math.floor(Math.random() * alphabet.length)]
  return out
}

export type InviteResult = { ok: true; user: PortalUser } | { ok: false; reason: 'exists' | 'invalid' | 'failed'; message?: string }

/** Creates an invited user. The email must be new. */
export function inviteUser(input: { email: string; name: string; roleId: RoleId; customRoleId?: string; envId?: EnvId; invitedBy?: string }): InviteResult {
  const email = normaliseEmail(input.email)
  if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) return { ok: false, reason: 'invalid' }
  if (users.some((u) => u.email === email)) return { ok: false, reason: 'exists' }
  const user: PortalUser = {
    id: `u-${Date.now().toString(36)}`,
    email,
    name: input.name.trim(),
    roleId: input.roleId,
    customRoleId: input.customRoleId,
    envId: input.roleId === 'envmgmt' ? (input.envId ?? 'dub') : undefined,
    status: 'invited',
    invitedAt: new Date().toISOString(),
    inviteToken: token(),
    invitedBy: input.invitedBy,
  }
  write([...users, user])
  send(() => api.post('/users/invite', { email, name: user.name, roleId: user.roleId, customRoleId: user.customRoleId ?? null, envId: user.envId ?? null }), email)
  return { ok: true, user }
}

/** The server's answer to an invitation: the person as it saved them, and the one-time code (only its hash is kept there). */
type InviteAnswer = { user: ApiUser; inviteToken: string }

/** Puts the server's row in the directory (by id, or by email for a row the screen made first) and returns it with its code. */
function keepAnswer(a: InviteAnswer, email: string, invitedBy?: string): PortalUser {
  const server = fromApiUser(a.user)
  const row: PortalUser = { ...server, inviteToken: a.inviteToken, invitedBy: server.invitedBy ?? invitedBy }
  const rest = users.filter((u) => u.id !== row.id && u.email !== email)
  write([...rest, row])
  return row
}

function refusal(e: unknown): InviteResult {
  if (e instanceof ApiError && e.status === 409) return { ok: false, reason: 'exists' }
  if (e instanceof ApiError && e.status === 400) return { ok: false, reason: 'invalid', message: e.message }
  return { ok: false, reason: 'failed', message: e instanceof Error ? e.message : String(e) }
}

/**
 * 30 Nov: with the backend on, the invitation link must carry the code the server made, so this waits for the server before it says
 * the invitation exists (inviteUser shows a code made on the screen, which the server does not know). Without the backend it is
 * inviteUser.
 */
export async function inviteUserAndWait(input: Parameters<typeof inviteUser>[0]): Promise<InviteResult> {
  if (!apiEnabled) return inviteUser(input)
  const email = normaliseEmail(input.email)
  if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) return { ok: false, reason: 'invalid' }
  if (users.some((u) => u.email === email)) return { ok: false, reason: 'exists' }
  const envId = input.roleId === 'envmgmt' ? (input.envId ?? 'dub') : undefined
  try {
    // a role made in the same step is on the server before the person is invited with it
    await (await import('./customRoles')).customRolesSettled()
    const a = await api.post<InviteAnswer>('/users/invite', { email, name: input.name.trim(), roleId: input.roleId, customRoleId: input.customRoleId ?? null, envId: envId ?? null })
    return { ok: true, user: keepAnswer(a, email, input.invitedBy) }
  } catch (e) {
    return refusal(e)
  }
}

/** The same for a new code (30 Nov): with the backend on, waits for the server's code before the new link is shown. */
export async function reissueInviteAndWait(id: string): Promise<InviteResult> {
  if (!apiEnabled) {
    const u = reissueInvite(id)
    return u ? { ok: true, user: u } : { ok: false, reason: 'invalid' }
  }
  const current = users.find((u) => u.id === id)
  if (!current || current.status === 'active') return { ok: false, reason: 'invalid' }
  try {
    const a = await api.post<InviteAnswer>(`/users/${encodeURIComponent(id)}/reinvite`)
    return { ok: true, user: keepAnswer(a, current.email, current.invitedBy) }
  } catch (e) {
    return refusal(e)
  }
}

/** A new invitation code for someone who has not accepted yet (the old link stops working). */
export function reissueInvite(id: string): PortalUser | undefined {
  let out: PortalUser | undefined
  write(
    users.map((u) => {
      if (u.id !== id || u.status === 'active') return u
      out = { ...u, status: 'invited', inviteToken: token(), invitedAt: new Date().toISOString() }
      return out
    }),
  )
  if (out) send(() => api.post(`/users/${encodeURIComponent(id)}/reinvite`))
  return out
}

export function setUserRole(id: string, roleId: RoleId, customRoleId?: string, envId?: EnvId) {
  write(
    users.map((u) =>
      u.id === id
        ? { ...u, roleId, customRoleId: roleId === 'custom' ? customRoleId : undefined, envId: roleId === 'envmgmt' ? (envId ?? u.envId ?? 'dub') : undefined }
        : u,
    ),
  )
  const row = users.find((u) => u.id === id)
  send(() => api.post(`/users/${encodeURIComponent(id)}/role`, { roleId, customRoleId: row?.customRoleId ?? null, envId: row?.envId ?? null }))
}

/** Gives or takes away the "Export data" privilege of one person (Super admin or Admin; recorded in the audit log by the page). */
export function setUserExport(id: string, on: boolean) {
  write(users.map((u) => (u.id === id ? { ...u, canExport: on } : u)))
  send(() => api.put(`/users/${encodeURIComponent(id)}/export`, { on }))
}

/** Gives or takes away Mystery shopper access (CX manager or Super admin; recorded in the audit log by the page). */
export function setUserMsAccess(id: string, on: boolean) {
  write(users.map((u) => (u.id === id ? { ...u, msAccess: on } : u)))
  send(() => api.put(`/users/${encodeURIComponent(id)}/ms-access`, { on }))
}

export function setUserStatus(id: string, status: 'active' | 'disabled') {
  write(users.map((u) => (u.id === id ? { ...u, status } : u)))
  send(() => api.post(`/users/${encodeURIComponent(id)}/${status === 'active' ? 'reactivate' : 'deactivate'}`))
}

/** The invited person accepted: active from now on, the invitation code is spent. */
export function acceptInvite(id: string, name?: string): PortalUser | undefined {
  let out: PortalUser | undefined
  write(
    users.map((u) => {
      if (u.id !== id) return u
      out = { ...u, status: 'active', activatedAt: new Date().toISOString(), inviteToken: undefined, name: name?.trim() || u.name }
      return out
    }),
  )
  return out
}

export function removeUser(id: string) {
  write(users.filter((u) => u.id !== id))
  send(() => api.del(`/users/${encodeURIComponent(id)}/invitation`))
}

/** Back to the sample directory (the admin page's "Reset sample users"). */
export function resetUsers() {
  if (apiEnabled) return // the real directory is never reset to the sample one
  write(SEED_USERS.map((u) => ({ ...u })))
}

/** The invitation link for an invited user, on this origin. */
export function inviteLink(user: PortalUser): string {
  const origin = typeof window !== 'undefined' ? window.location.origin : ''
  return `${origin}/login?invite=${user.inviteToken ?? ''}`
}

/** Live view of the directory for components. */
export function useUsers(): PortalUser[] {
  return useSyncExternalStore(subscribe, listUsers, listUsers)
}

// 29 Nov (owner): per-person page grants (Mystery shopper) read by the access rules for the signed-in person
const MS_PAGE = '/settings/mystery-shopper'
setPersonGrants(() => {
  try {
    const raw = localStorage.getItem('psicx.session')
    const id = raw ? (JSON.parse(raw) as { userId?: string }).userId : undefined
    const me = id ? users.find((u) => u.id === id) : undefined
    if (!me) return { allow: [], deny: [] }
    return hasMsAccess(me) ? { allow: [MS_PAGE], deny: [] } : { allow: [], deny: [MS_PAGE] }
  } catch {
    return { allow: [], deny: [] }
  }
})
