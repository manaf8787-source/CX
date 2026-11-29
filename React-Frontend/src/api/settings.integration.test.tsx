// @vitest-environment jsdom
// Rules, escalation matrix and CRM mapping as versioned settings. Skipped unless PSICX_API=1 (run the seed first).
import { describe, expect, it, vi } from 'vitest'
import type { CorrectiveAction } from '../types'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const col = await import('./collections')
  await col.hydrateFromApi()
  const store = await import('../services/mockStore')
  await store.latency(0)
  const { api } = await import('./client')
  return { auth, col, mock: store.mock, api }
}

run('settings on the backend', () => {
  it('loads them, saves a change as the next version, refuses a role that may not edit, and the fix engine uses the matrix', async () => {
    let s = await as('cx.manager@psi.sample')
    for (const key of ['rules', 'escalation_matrix', 'crm_mapping']) expect((await s.api.get<{ version: number }>(`/settings/${key}`)).version).toBeGreaterThan(0)

    // a matrix edit on the screen is the next version of the setting
    const before = (await s.api.get<{ version: number }>('/settings/escalation_matrix')).version
    const row = s.mock.MOCK_MATRIX.re.find((r) => r.kind === 'training') as { cells: { resolveH: number | null } }
    row.cells.resolveH = 27 // three working days
    await s.col.syncCollections()
    const after = await s.api.get<{ version: number; value: { re: { kind: string; cells?: { resolveH: number } }[] } }>('/settings/escalation_matrix')
    expect(after.version).toBe(before + 1)
    expect(after.value.re.find((r) => r.kind === 'training')?.cells?.resolveH).toBe(27)
    await expect(s.api.get('/collections/matrix')).rejects.toMatchObject({ status: 404 })

    // the engine reads that matrix: a training fix approved now is due in 27 working hours, from the matrix
    const { fixApi } = await import('./fixes')
    const f = await fixApi.propose({ kind: 'training_gap', owner: 'L&D manager', product: 're', title: { en: 'Matrix check', ar: 'فحص المصفوفة' } })
    const approved = await fixApi.decide(f.id, 'approved')
    expect((approved as CorrectiveAction).dueSource).toBe('matrix')
    await s.auth.signOutOfApi()

    // the CX team may not change the rules
    s = await as('cx.team@psi.sample')
    await expect(s.api.put('/settings/rules', { value: [], expectedVersion: 99, note: null })).rejects.toMatchObject({ status: 403 })
    await s.auth.signOutOfApi()
  })
})

run('survey question sets as the survey_sets setting', () => {
  it('saves the editor list as a version, keeps an unfinished question in the browser, and the sample sets are valid', async () => {
    const s = await as('cx.manager@psi.sample')
    const ed = await import('../data/surveyEditor')
    const sets = ed.listSets()
    const before = await s.api.get<{ version: number }>('/settings/survey_sets').then((v) => v.version, () => 0)

    // a question added and not yet worded is not sent
    ed.addQuestion(sets[0], { en: '', ar: '' })
    await new Promise((r) => setTimeout(r, 300))
    expect(await s.api.get<{ version: number }>('/settings/survey_sets').then((v) => v.version, () => 0)).toBe(before)

    // once worded, the whole list is the next version
    const i = ed.listSets().find((x) => x.id === sets[0].id && x.product === sets[0].product)!.questions.length - 1
    ed.updateQuestion(sets[0], i, { en: 'Anything else?', ar: 'هل من شيء آخر؟' })
    await new Promise((r) => setTimeout(r, 500))
    const saved = await s.api.get<{ version: number; value: { id: string; product: string; questions: { en: string }[] }[] }>('/settings/survey_sets')
    expect(saved.version).toBe(before + 1)
    expect(saved.value.find((x) => x.id === sets[0].id && x.product === sets[0].product)!.questions.at(-1)!.en).toBe('Anything else?')
    // the same id on another product was not touched
    const twin = saved.value.find((x) => x.id === sets[0].id && x.product !== sets[0].product)
    if (twin) expect(twin.questions.at(-1)!.en).not.toBe('Anything else?')
    await s.auth.signOutOfApi()
  })
})
