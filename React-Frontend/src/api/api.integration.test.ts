// Talks to a real running backend. Skipped unless PSICX_API=1 (see src/api/README.md).
// Start the API, then:  PSICX_API=1 VITE_API_URL=http://localhost:5080 npm test -- api.integration
import { beforeAll, describe, expect, it } from 'vitest'
import { ApiError, api, listFixes, listInvestigations, listPatterns, listSignals, setToken, signInWith, signOutOfApi, whoAmI } from './index'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

run('the portal talking to the real backend', () => {
  beforeAll(() => setToken(null))

  it('refuses a call with no session', async () => {
    await expect(listSignals('all')).rejects.toMatchObject({ status: 401 })
  })

  it('does not sign in an unknown person', async () => {
    await expect(signInWith('nobody@example.com')).rejects.toBeInstanceOf(ApiError)
  })

  it('signs in, knows who it is, reads the lists, and signs out', async () => {
    const s = await signInWith('cx.manager@psi.sample')
    expect(s.user.roleId).toBe('cxmgr')
    expect((await whoAmI()).email).toBe('cx.manager@psi.sample')

    // one signal goes in (as the backend would receive it from the CRM feed) and comes out in the shape the screens expect
    await api.post('/signals', { id: 'sg-it-1', kind: 'complaint', product: 're', environment: 'Abu Dhabi', envId: 'auh', category: 'Delay', occurredAt: new Date().toISOString(), isPublic: false, personId: 'p-1', agentRef: null, eventIds: ['ev-1'] }).catch((e: ApiError) => {
      if (e.status !== 403 && e.status !== 409) throw e // 409: already added by an earlier run
    })
    const signals = await listSignals('all')
    expect(Array.isArray(signals)).toBe(true)
    if (signals.length) {
      expect(signals[0]).toMatchObject({ id: expect.any(String), kind: expect.any(String), envId: expect.any(String), occurredAt: expect.any(String) })
      expect((await listSignals('dub')).every((x) => x.envId === 'dub')).toBe(true)
    }
    expect(Array.isArray(await listPatterns('all'))).toBe(true)
    expect(Array.isArray(await listFixes('all'))).toBe(true)
    expect(Array.isArray(await listInvestigations())).toBe(true)

    await signOutOfApi()
    await expect(whoAmI()).rejects.toMatchObject({ status: 401 })
  })
})
