// One-time move of what a database kept as collections before 29 Nov: corrective actions and investigations go into the fix engine
// (ids, statuses and history kept); the rules, the escalation matrix and the CRM mapping become versioned settings. Skipped unless PSICX_MIGRATE=1. Start the API, then:
//   PSICX_MIGRATE=1 VITE_API_URL=http://localhost:5209 npx vitest run -c vitest.api.config.ts --mode apitest migrate-fixes
// The engine refuses a second run (it imports into an empty engine only), so running it twice changes nothing.
import { describe, expect, it } from 'vitest'
import { api, ApiError } from './client'
import { signInWith, signOutOfApi } from './auth'
import { SETTING_OF, type CollectionDoc } from './collections'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_MIGRATE === '1' ? describe : describe.skip

run('move corrective actions and investigations into the fix engine', () => {
  it('imports the collections once', async () => {
    await signInWith('cx.manager@psi.sample')
    const read = (name: string) =>
      api.get<CollectionDoc>(`/collections/${name}`).then(
        (d) => (Array.isArray(d.value) ? d.value : []),
        (e: ApiError) => {
          if (e.status === 404) return []
          throw e
        },
      )
    const fixes = await read('corrective-actions')
    const investigations = await read('investigations')
    const before = (await api.get<unknown[]>('/fixes')).length
    if (before === 0) await api.post('/fixes/import', { fixes, investigations })
    const after = await api.get<{ id: string }[]>('/fixes')
    expect(after.length).toBeGreaterThanOrEqual(Math.min(fixes.length, 1))
    console.log(before === 0 ? `moved ${fixes.length} fixes and ${investigations.length} investigations into the engine` : `the engine already held ${before} fixes: nothing moved`)

    // 29 Nov: the rules, the escalation matrix and the CRM mapping become versioned settings (version 1 = what the screens kept)
    for (const [name, key] of Object.entries(SETTING_OF)) {
      const has = await api.get(`/settings/${key}`).then(
        () => true,
        () => false,
      )
      const kept = await api.get<CollectionDoc>(`/collections/${name}`).catch(() => undefined)
      if (!has && kept) await api.put(`/settings/${key}`, { value: kept.value, expectedVersion: 0, note: 'Moved from the screens (29 Nov)' })
    }
    // 29 Nov: the mystery shopper cases (decisions, HR referrals and L&D plans kept) move to /ms/cases, once
    const cases = await read('shopper-cases')
    const onServerCases = (await api.get<unknown[]>('/ms/cases')).length
    if (onServerCases === 0 && cases.length) await api.post('/ms/cases/import', { cases })
    console.log(onServerCases === 0 ? `moved ${cases.length} mystery shopper cases` : `the server already held mystery shopper cases: nothing moved`)
    await signOutOfApi()

    // 29 Nov: custom roles saved by the Users screen move to /custom-roles, keeping their ids (people given them keep pointing at them).
    // The Super admin moves them, because only the Super admin may move a role that opens administration screens.
    await signInWith('admin@psi.sample')
    const kept = await api.get<CollectionDoc>('/collections/store-customroles').catch(() => undefined)
    const savedRoles = (Array.isArray(kept?.value) ? kept!.value : []) as { id: string; name: string; screens: Record<string, string> }[]
    const onServer = new Set((await api.get<{ id: string }[]>('/custom-roles')).map((r) => r.id))
    let moved = 0
    for (const r of savedRoles) {
      if (onServer.has(r.id)) continue
      await api.post('/custom-roles', { id: r.id, name: r.name, screens: r.screens })
      moved++
    }
    console.log(`moved ${moved} custom roles (${savedRoles.length - moved} were already on the server)`)
    await signOutOfApi()
  })
})
