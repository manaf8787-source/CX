// @vitest-environment jsdom
// 30 Nov: the invitation link carries the code the server made. inviteUserAndWait waits for the server before the link is shown, so the
// invited person can open it and set up their account; a new link (re-invite) replaces the code and the old one stops working.
// Skipped unless PSICX_API=1.
import { describe, expect, it, vi } from 'vitest'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function asAdmin() {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith('admin@psi.sample')
  const col = await import('./collections')
  await col.hydrateFromApi()
  const users = await import('../data/users')
  return { auth, users }
}

const codeOf = (link: string) => new URL(link).searchParams.get('invite') ?? ''

run('invitation links on the server', () => {
  it('the link shown is the server’s code: it opens the account; a re-invite replaces it and the old code is refused', async () => {
    const stamp = Date.now().toString(36)
    const email = `new-${stamp}@psi.sample`
    const s = await asAdmin()

    const res = await s.users.inviteUserAndWait({ email, name: 'New Person', roleId: 'cxteam' })
    expect(res.ok).toBe(true)
    if (!res.ok) return
    // the row in the directory is the server's (its id, its code), not one made on the screen
    const { api } = await import('./client')
    const onServer = (await api.get<{ id: string; email: string }[]>('/users')).find((u) => u.email === email)
    expect(res.user.id).toBe(onServer?.id)
    expect(s.users.findUserByEmail(email)?.inviteToken).toBe(res.user.inviteToken)
    const first = codeOf(s.users.inviteLink(res.user))
    expect(first.length).toBeGreaterThan(10)

    // the same email again is refused by the screen before it asks
    expect(await s.users.inviteUserAndWait({ email, name: 'Again', roleId: 'cxteam' })).toEqual({ ok: false, reason: 'exists' })

    // a new link: the server makes a new code, and the old one no longer opens the account
    const again = await s.users.reissueInviteAndWait(res.user.id)
    expect(again.ok).toBe(true)
    if (!again.ok) return
    const second = codeOf(s.users.inviteLink(again.user))
    expect(second).not.toBe(first)
    await s.auth.signOutOfApi()

    const err = await s.auth.acceptInvitation(first, 'New Person').catch((e: unknown) => e)
    expect(err).toBeInstanceOf(Error)
    const session = await s.auth.acceptInvitation(second, 'New Person')
    expect(session.user.email).toBe(email)
    expect(session.user.status).toBe('active')
    await s.auth.signOutOfApi()
  })
})
