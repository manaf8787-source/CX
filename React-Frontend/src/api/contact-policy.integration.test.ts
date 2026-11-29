// @vitest-environment jsdom
// Survey contact rules on the server (29 Nov): the Super admin saves a change (a new version, audited with the diff), the CX manager
// reads it and cannot change it. Skipped unless PSICX_API=1.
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
  const cp = await import('../data/contactPolicy')
  const { api } = await import('./client')
  return { auth, cp, api }
}

run('survey contact rules on the server', () => {
  it('saves a version as the Super admin, read-only for the CX manager', async () => {
    let s = await as('admin@psi.sample')
    const before = await s.api.get<{ version: number; policy: { maxInvites: number } }>('/surveys/contact-policy')
    const next = before.policy.maxInvites === 5 ? 6 : 5
    s.cp.saveContactPolicy({ ...s.cp.getContactPolicy(), maxInvites: next })
    await vi.waitFor(async () => expect((await s.api.get<{ version: number }>('/surveys/contact-policy')).version).toBe(before.version + 1))
    const log = (await s.api.get<{ items: { kind: string; detail: { en: string } }[] }>('/audit?take=20')).items
    expect(log.some((e) => e.kind === 'contact_policy_changed' && e.detail.en.includes(`maxInvites: ${before.policy.maxInvites} → ${next}`))).toBe(true)
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    expect(s.cp.getContactPolicy().maxInvites).toBe(next)
    await expect(s.api.put('/surveys/contact-policy', { policy: s.cp.getContactPolicy(), expectedVersion: before.version + 1 })).rejects.toMatchObject({ status: 403 })
    await s.auth.signOutOfApi()
  })
})
