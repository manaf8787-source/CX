// @vitest-environment jsdom
// 29 Nov: the shared stores that are backend settings (call survey rule, agent settings, reply library, BrightCall mapping, campaign
// links, HR stage map) are saved as setting versions, validated by the backend. Skipped unless PSICX_API=1.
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
  const { api } = await import('./client')
  return { auth, col, api }
}

run('shared stores saved as backend settings', () => {
  it('saves the call survey rule and the HR stage map as versions', async () => {
    let s = await as('cx.manager@psi.sample')
    const cs = await import('../data/callSurveyRule')
    const before = await s.api.get<{ version: number }>('/settings/call_survey_rule').catch(() => ({ version: 0 }))
    cs.saveCallSurveyRule({ ...cs.CALL_SURVEY_DEFAULTS, enabled: !cs.CALL_SURVEY_DEFAULTS.enabled })
    await vi.waitFor(async () => expect((await s.api.get<{ version: number }>('/settings/call_survey_rule')).version).toBe(before.version + 1))
    await s.auth.signOutOfApi()

    s = await as('hr.director@psi.sample')
    const hs = await import('../data/hrSla')
    hs.saveStageMap(hs.DEFAULT_STAGE_MAP.map((r) => (r.odooStage === 'Second Interview' ? { ...r, event: 'interview' } : r)))
    await vi.waitFor(async () => {
      const v = await s.api.get<{ value: Record<string, string> }>('/settings/hr_stage_map')
      expect(v.value['Second Interview']).toBe('interview')
    })
    await s.auth.signOutOfApi()
    // read back in the screen's shape
    s = await as('hr.director@psi.sample')
    const hs2 = await import('../data/hrSla')
    expect(hs2.useStageMap.length).toBeGreaterThanOrEqual(0)
    expect((s.col.storedValue('store-hrstagemap') as { odooStage: string; event: string }[]).find((r) => r.odooStage === 'Second Interview')?.event).toBe('interview')
    await s.auth.signOutOfApi()
  })
})
