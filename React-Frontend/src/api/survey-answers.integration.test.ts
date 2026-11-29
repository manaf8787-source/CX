// @vitest-environment jsdom
// 29 Nov: the survey answers on the server. After the seed the CX manager reads the same answers the screens built from the sample
// (count, groups, customers); a role outside CX gets none. Skipped unless PSICX_API=1.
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
  const store = await import('../services/mockStore')
  await store.latency(0)
  return { auth, mock: store.mock }
}

run('survey answers on the server', () => {
  it('serves the answers in the screens shape to CX, and none to others', async () => {
    let s = await as('cx.manager@psi.sample')
    const { buildSurveyResponses } = await import('../services/surveyResponses')
    const built = buildSurveyResponses(s.mock.MOCK_VOC_DETAIL)
    const { api } = await import('./client')
    const { answerFromServer } = await import('./surveyAnswers')
    const served = (await api.get<import('./surveyAnswers').ServerAnswer[]>('/surveys/responses')).map(answerFromServer)
    expect(served.length).toBe(built.length)
    const byId = new Map(served.map((r) => [r.id, r]))
    for (const b of built.slice(0, 200)) {
      const r = byId.get(b.id)!
      expect([r.group, r.score, r.customer.name, r.followUp, r.envId]).toEqual([b.group, b.score, b.customer.name, b.followUp, b.envId])
    }
    await s.auth.signOutOfApi()
    s = await as('env.manager@psi.sample')
    await expect(api.get('/surveys/responses')).rejects.toMatchObject({ status: 403 })
    await s.auth.signOutOfApi()
  })
})
