// @vitest-environment jsdom
// 30 Nov: a mystery shopper visit on the server, end to end. The Super admin invites a shopper; the CX manager publishes a checklist;
// the CX team sends visits (the place rules refuse a visit in person without its branch, or a branch of another environment); the
// shopper answers in My tasks with a critical failure; the server opens one case for the owner of the environment, with actions drafted
// by the agent, and the CX team edits one before the CX manager's review; the CX side approves the visit.
// Skipped unless PSICX_API=1.
import { describe, expect, it, vi } from 'vitest'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const { api } = await import('./client')
  const { msApi } = await import('./msAssignments')
  const { caseApi } = await import('./shopperCases')
  return { auth, api, msApi, caseApi }
}

const q = (id: string, type: string, weight: number, critical = false) => ({
  id, position: 0, textEn: id, textAr: id, type, options: null, weight, critical, required: true, showIf: null, accept: null, standardId: null,
})

run('mystery shopper visit place on the server', () => {
  it('sends, answers, opens the case with drafted actions, edits one and reviews', async () => {
    const stamp = Date.now().toString(36)

    // 1. the Super admin invites a shopper, who accepts the invitation
    let s = await as('admin@psi.sample')
    const invited = await s.api.post<{ user: { id: string }; inviteToken: string }>('/users/invite', { email: `shopper-${stamp}@psi.sample`, name: `Shopper ${stamp}`, roleId: 'shopper' })
    await s.auth.signOutOfApi()
    await s.auth.acceptInvitation(invited.inviteToken, `Shopper ${stamp}`)
    await s.auth.signOutOfApi()
    const shopperId = invited.user.id

    // 2. the CX manager publishes a branch-visit and a phone checklist
    s = await as('cx.manager@psi.sample')
    const make = async (id: string, channel: string) => {
      await s.api.post(`/ms/checklists?id=${id}`, { nameEn: `Visit ${id}`, nameAr: 'زيارة', product: 're', channel, questions: [q('greet', 'yesno', 50, true), q('tone', 'rating', 50)] })
      await s.api.post(`/ms/checklists/${id}/publish`)
    }
    await make(`clx-br-${stamp}`, 'branch')
    await make(`clx-ph-${stamp}`, 'phone')
    // the branch list reads the code defaults until the CX manager saves it; the shopper list has the new shopper
    s = await as('cx.team@psi.sample')
    expect((await s.api.get<{ id: string }[]>('/ms/shoppers')).map((x) => x.id)).toContain(shopperId)

    // 3. the place rules
    const due = new Date(Date.now() + 3 * 86_400_000).toISOString()
    const base = { checklistId: `clx-br-${stamp}`, scenarioId: null, shopperId, dueAt: due, delivery: 'portal' as const }
    await expect(s.msApi.send({ ...base, envId: 'auh' })).rejects.toThrow('A visit in person needs its branch or gallery.')
    await expect(s.msApi.send({ ...base, envId: 'auh', branchId: 'br-dub-marina' })).rejects.toThrow('The branch is in another environment.')
    const phone = await s.msApi.send({ ...base, checklistId: `clx-ph-${stamp}`, envId: 'auh' })
    expect([phone.assignment.envId, phone.assignment.product, phone.assignment.branchId ?? null]).toEqual(['auh', 're', null])
    const visit = await s.msApi.send({ ...base, envId: 'auh', branchId: 'br-auh-reem' })
    expect(visit.assignment.branchName?.en).toBe('Al Reem Island gallery')

    // 4. the shopper sees where to go (never the score), answers with a critical failure and submits
    await s.auth.signOutOfApi()
    s = await as(`shopper-${stamp}@psi.sample`)
    const mine = await s.msApi.mine()
    const row = mine.find((x) => x.id === visit.assignment.id)!
    expect(row.score ?? null).toBeNull()
    const view = await s.msApi.openMine(row.id)
    expect([view.envName?.en, view.branchName?.en]).toEqual(['Abu Dhabi', 'Al Reem Island gallery'])
    await s.msApi.saveMine(row.id, { greet: 'no', tone: 4 })
    expect((await s.msApi.submitMine(row.id)).severity).toBe('critical')

    // 5. one case for the Abu Dhabi owner, drafted by the agent, still with the CX side; the CX team edits an action
    s = await as('cx.team@psi.sample')
    const cases = await s.api.get<{ id: string; assignmentId: string; envId: string; actionsReady?: boolean; proposedActions: { n: number; proposedBy?: string }[]; visit?: { where: { en: string } } }[]>('/ms/cases')
    const sc = cases.find((c) => c.assignmentId === row.id)!
    expect([sc.envId, sc.actionsReady, sc.visit?.where.en, sc.proposedActions[0]?.proposedBy]).toEqual(['auh', false, 'Al Reem Island gallery', 'agent'])
    const edited = await s.caseApi.editAction(sc.id, 1, { text: { en: 'Greeting refresher for the gallery team', ar: 'تدريب الترحيب لفريق المعرض' } })
    expect((edited.proposedActions[0] as { editedBy?: string }).editedBy).toBe('CX team')

    // 6. the CX manager's review sends it to the owner; the actions are then fixed; the CX side approves the visit
    s = await as('cx.manager@psi.sample')
    await s.caseApi.review(sc.id, { approve: true, note: 'Evidence is clear' })
    await expect(s.caseApi.removeAction(sc.id, 1)).rejects.toThrow()
    const reviewed = await s.msApi.review(row.id, { approve: true })
    expect(reviewed.assignment.status).toBe('approved')
    await s.auth.signOutOfApi()
  })
})
