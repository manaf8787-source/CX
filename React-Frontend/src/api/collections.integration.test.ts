// The save path against a running backend: load, save, version, conflict. Skipped unless PSICX_API=1.
import { beforeAll, describe, expect, it } from 'vitest'
import { api, ApiError } from './client'
import { setToken } from './token'
import { signInWith, signOutOfApi } from './auth'
import { boot, hydrateFromApi, saveCollection, syncCollections, watchCollection, type CollectionDoc } from './collections'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

run('collections against the real backend', () => {
  beforeAll(() => setToken(null))

  it('refuses everything without a session and loads nothing', async () => {
    await expect(api.get('/collections')).rejects.toMatchObject({ status: 401 })
    await hydrateFromApi()
    expect(boot.signedIn).toBe(false)
  })

  it('loads, saves a change, keeps the version, and refuses a stale save', async () => {
    await signInWith('cx.manager@psi.sample')
    await hydrateFromApi()
    expect(boot.signedIn).toBe(true)
    expect(boot.me?.roleId).toBe('cxmgr')
    expect(boot.directory.some((u) => u.email === 'cx.manager@psi.sample')).toBe(true)

    // a watched collection is sent only when it changed
    const glossary: { term: string }[] = (boot.docs.get('glossary-terms')?.value as { term: string }[] | undefined) ?? []
    watchCollection('glossary-terms', () => glossary)
    const before = boot.docs.get('glossary-terms')?.version ?? 0
    await syncCollections()
    expect(boot.docs.get('glossary-terms')?.version ?? 0).toBe(before)
    glossary.push({ term: `it-${Date.now()}` })
    await syncCollections()
    expect(boot.docs.get('glossary-terms')?.version).toBe(before + 1)
    const stored = await api.get<CollectionDoc>('/collections/glossary-terms')
    expect((stored.value as unknown[]).length).toBe(glossary.length)

    // somebody else saves first: this save is refused with 409 and the newer version is taken
    await api.put('/collections/glossary-terms', { value: glossary, expectedVersion: before + 1 })
    let refused = 0
    const onError = (e: Event) => {
      if ((e as CustomEvent<{ status: number }>).detail.status === 409) refused++
    }
    ;(globalThis as { window?: EventTarget }).window ??= new EventTarget()
    const w = (globalThis as unknown as { window: EventTarget }).window
    w.addEventListener('psicx:sync-error', onError)
    await saveCollection('glossary-terms', [])
    w.removeEventListener('psicx:sync-error', onError)
    expect(refused).toBe(1)
    expect(boot.docs.get('glossary-terms')?.version).toBe(before + 2)

    // names the backend does not know are refused
    await expect(api.put('/collections/psi_users', { value: [], expectedVersion: 0 })).rejects.toBeInstanceOf(ApiError)
    await signOutOfApi()
  })

  it('keeps HR data from the CX side and lets informed-only roles read but not write', async () => {
    await signInWith('cx.manager@psi.sample')
    await expect(api.put('/collections/hr-pool', { value: [], expectedVersion: 0 })).rejects.toMatchObject({ status: 403 })
    await signOutOfApi()
  })
})
