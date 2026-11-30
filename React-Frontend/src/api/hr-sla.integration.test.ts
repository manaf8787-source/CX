// @vitest-environment jsdom
// 30 Nov: the HR SLA rules are the server's: it starts with the eleven rules the HR page shows, the page adds, changes and switches a
// rule there (the server gives the id, checks the events and re-measures), and the CX side cannot open them. Skipped unless PSICX_API=1.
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
  const sla = await import('../data/hrSla')
  const { api } = await import('./client')
  return { auth, col, sla, api }
}

run('HR SLA rules on the server', () => {
  it('starts with the page defaults, then adds, changes and switches a rule', async () => {
    let s = await as('hr.director@psi.sample')
    const ids = (s.col.boot.hrSlaRules as { id: string }[]).map((r) => r.id)
    for (const d of s.sla.DEFAULT_RULES) expect(ids).toContain(d.id)

    const draft = { ...s.sla.DEFAULT_RULES[0], id: 'sla-draft', name: { en: 'Callback in 2 hours', ar: 'معاودة الاتصال خلال ساعتين' }, target: 2 }
    const added = await s.sla.saveSlaRule(draft)
    expect(added.id).not.toBe('sla-draft') // the server gives the id
    await expect(s.sla.saveSlaRule({ ...added, endEvent: added.startEvent })).rejects.toMatchObject({ status: 400 })
    const changed = await s.sla.saveSlaRule({ ...added, target: 3 })
    expect(changed.target).toBe(3)
    await s.sla.switchSlaRule(changed, false)
    await s.auth.signOutOfApi()

    s = await as('hr.director@psi.sample')
    const kept = (s.col.boot.hrSlaRules as { id: string; target: number; active: boolean }[]).find((r) => r.id === added.id)
    expect([kept?.target, kept?.active]).toEqual([3, false])
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    expect(s.col.boot.hrSlaRules).toBeNull()
    await s.auth.signOutOfApi()
  })
})
