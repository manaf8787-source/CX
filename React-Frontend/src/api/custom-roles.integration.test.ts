// @vitest-environment jsdom
// Custom roles on the server (29 Nov): the Super admin makes a role and invites someone with it in one step; the CX manager reads it
// by name; a person with a custom role reads only their own. Skipped unless PSICX_API=1.
import { describe, expect, it, vi } from 'vitest'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const col = await import('./collections')
  await col.hydrateFromApi()
  const roles = await import('../data/customRoles')
  const users = await import('../data/users')
  const { api } = await import('./client')
  return { auth, col, roles, users, api }
}

run('custom roles on the server', () => {
  it('makes, gives, reads and deletes a role', async () => {
    const stamp = Date.now().toString(36)
    let s = await as('admin@psi.sample')
    expect(s.roles.listCustomRoles().map((r) => r.id)).toContain('cr-reporting-viewer')

    // a new role and an invitation with it, straight after each other (the invitation waits for the role)
    const made = s.roles.saveCustomRole({ name: `Auditor ${stamp}`, screens: { '/reports': 'view', '/home': 'view' } })
    const invite = s.users.inviteUser({ email: `aud-${stamp}@psi.sample`, name: 'Auditor', roleId: 'custom', customRoleId: made.id })
    expect(invite.ok).toBe(true)
    await s.roles.customRolesSettled()
    await vi.waitFor(async () => {
      const list = await s.api.get<{ email: string; customRoleId?: string }[]>('/users')
      expect(list.find((u) => u.email === `aud-${stamp}@psi.sample`)?.customRoleId).toBe(made.id)
    })
    const onServer = await s.api.get<{ id: string; name: string }[]>('/custom-roles')
    expect(onServer.find((r) => r.id === made.id)?.name).toBe(`Auditor ${stamp}`)

    // a change is saved; deleting is refused while the role is given (the list goes back as the server has it)
    s.roles.saveCustomRole({ id: made.id, name: `Auditor ${stamp} v2`, screens: { '/reports': 'edit' } })
    await s.roles.customRolesSettled()
    expect((await s.api.get<{ id: string; name: string }[]>('/custom-roles')).find((r) => r.id === made.id)?.name).toBe(`Auditor ${stamp} v2`)
    s.roles.deleteCustomRole(made.id)
    await s.roles.customRolesSettled()
    expect(s.roles.listCustomRoles().some((r) => r.id === made.id)).toBe(true)
    await s.auth.signOutOfApi()

    // the CX manager reads the roles by name
    s = await as('cx.manager@psi.sample')
    expect(s.roles.customRoleLabel(made.id)).toBe(`Auditor ${stamp} v2`)
    await s.auth.signOutOfApi()

    // the Reporting viewer gets only their own role, and their screens come from it
    s = await as('reporting.viewer@psi.sample')
    expect(s.roles.listCustomRoles().map((r) => r.id)).toEqual(['cr-reporting-viewer'])
    s.roles.setActiveCustomRole('cr-reporting-viewer')
    expect(s.roles.customLevel('/reports')).toBe('view')
    expect(s.roles.customLevel('/inbox')).toBe('none')
    await s.auth.signOutOfApi()
  })
})
