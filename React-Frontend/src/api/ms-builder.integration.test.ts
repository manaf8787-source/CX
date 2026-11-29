// @vitest-environment jsdom
// Mystery shopper checklists and scenarios on the server (29 Nov): the CX team drafts and sends for approval, the CX manager publishes,
// a new version keeps the family, a draft is deleted, and the server refuses what the role may not do. Skipped unless PSICX_API=1.
import { describe, expect, it, vi } from 'vitest'
import type { BuiltChecklist } from '../data/msBuilder'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const col = await import('./collections')
  await col.hydrateFromApi()
  const ms = await import('../data/msBuilder')
  const { api } = await import('./client')
  return { auth, col, ms, api }
}

run('mystery shopper builder on the server', () => {
  it('drafts, approves, versions and deletes', async () => {
    const stamp = Date.now().toString(36)
    const id = `clx-it-${stamp}`
    const c: BuiltChecklist = {
      id,
      familyId: `it-${stamp}`,
      version: 1,
      name: { en: `Branch visit ${stamp}`, ar: 'زيارة فرع' },
      product: 're',
      channel: 'branch',
      status: 'pending',
      createdBy: 'cx.team@psi.sample',
      updatedAt: new Date().toISOString(),
      questions: [
        { id: 'greet', text: { en: 'Greeted?', ar: 'رحب؟' }, type: 'yesno', weight: 60, critical: true, required: true },
        { id: 'why', text: { en: 'Why not?', ar: 'لماذا؟' }, type: 'text', weight: 0, critical: false, required: false, showIf: { questionId: 'greet', optionIds: ['no'] } },
        {
          id: 'tone',
          text: { en: 'Tone', ar: 'النبرة' },
          type: 'single',
          weight: 40,
          critical: false,
          required: true,
          options: [
            { id: 'warm', label: { en: 'Warm', ar: 'ودود' }, score: 100 },
            { id: 'cold', label: { en: 'Cold', ar: 'بارد' }, score: 0 },
          ],
        },
      ],
    }

    // 1. the CX team sends it for approval
    let s = await as('cx.team@psi.sample')
    s.ms.saveChecklist(c)
    await s.ms.msBuilderSettled()
    let onServer = await s.api.get<{ id: string; status: string; questions: { id: string; options?: unknown[] | null }[] }>(`/ms/checklists/${id}`)
    expect(onServer.status).toBe('pending')
    expect(onServer.questions.map((q) => q.id)).toEqual(['greet', 'why', 'tone'])
    expect(onServer.questions[2].options).toHaveLength(2)
    // the team cannot publish: the server refuses and the list goes back as the server has it
    s.ms.publishChecklist(id, 'cx.team@psi.sample')
    await s.ms.msBuilderSettled()
    expect((await s.api.get<{ status: string }>(`/ms/checklists/${id}`)).status).toBe('pending')
    await s.auth.signOutOfApi()

    // 2. the CX manager approves and publishes; the screen reads it back in the screen's shape
    s = await as('cx.manager@psi.sample')
    s.ms.publishChecklist(id, 'cx.manager@psi.sample')
    await s.ms.msBuilderSettled()
    onServer = await s.api.get(`/ms/checklists/${id}`)
    expect(onServer.status).toBe('published')
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    const back = s.ms.checklistFromServer(await s.api.get(`/ms/checklists/${id}`))
    expect(back.questions[1].showIf).toEqual({ questionId: 'greet', optionIds: ['no'] })
    expect(back.name.ar).toBe('زيارة فرع')

    // 3. editing a published one makes version 2 in the same family, under the screen's id; a draft can be deleted
    const v2: BuiltChecklist = { ...back, id: `${id}-v2`, version: 2, status: 'draft', name: { ...back.name, en: `${back.name.en} v2` } }
    s.ms.saveChecklist(v2)
    await s.ms.msBuilderSettled()
    const v2s = await s.api.get<{ version: number; familyId: string; status: string; nameEn: string }>(`/ms/checklists/${id}-v2`)
    expect([v2s.version, v2s.familyId, v2s.status, v2s.nameEn]).toEqual([2, back.familyId, 'draft', `${back.name.en} v2`])
    s.ms.deleteDraft(`${id}-v2`)
    await s.ms.msBuilderSettled()
    await expect(s.api.get(`/ms/checklists/${id}-v2`)).rejects.toMatchObject({ status: 404 })

    // 4. scenarios: the manager publishes directly
    const scId = `scx-it-${stamp}`
    s.ms.saveScenario({ id: scId, title: { en: 'Ask the price', ar: 'السؤال عن السعر' }, tests: { en: 'Disclosure', ar: 'الإفصاح' }, channel: 'phone', status: 'published', createdBy: 'cx.manager@psi.sample' })
    await s.ms.msBuilderSettled()
    expect((await s.api.get<{ status: string }>(`/ms/scenarios/${scId}`)).status).toBe('published')
    await s.auth.signOutOfApi()
  })
})
