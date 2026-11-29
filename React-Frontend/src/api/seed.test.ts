// Fills an empty database with the same sample data the portal shows without the backend. Skipped unless PSICX_SEED=1.
// Start the API, then:  PSICX_SEED=1 VITE_API_URL=http://localhost:5209 npx vitest run -c vitest.api.config.ts seed
// Run it once. Without it the database stays empty and the screens show nothing until real data arrives.
import { describe, expect, it } from 'vitest'
import * as sample from '../services/mockData'
import { api, ApiError } from './client'
import { signInWith, signOutOfApi } from './auth'
import { collectionOfMock, type CollectionDoc } from './collections'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_SEED === '1' ? describe : describe.skip

/** Kept by the HR roles only (the CX manager may not write them). */
const HR = new Set(['hr-pool'])

async function put(name: string, value: unknown) {
  const current = await api.get<CollectionDoc>(`/collections/${name}`).catch((e: ApiError) => {
    if (e.status === 404) return undefined
    throw e
  })
  await api.put(`/collections/${name}`, { value, expectedVersion: current?.version ?? 0 })
}

run('seed the database with the sample data', () => {
  it('saves every sample collection and adds the sample signals', async () => {
    const all = sample as unknown as Record<string, unknown>
    const keys = Object.keys(all).filter((k) => k.startsWith('MOCK_') && k !== 'MOCK_SIGNALS')

    await signInWith('cx.manager@psi.sample')
    const done: string[] = []
    for (const key of keys) {
      const name = collectionOfMock(key)
      if (HR.has(name)) continue
      await put(name, all[key])
      done.push(name)
    }
    // signals go through the signal engine, one by one, as the CRM feed will send them (a repeat is counted once)
    let added = 0
    for (const s of sample.MOCK_SIGNALS) {
      await api
        .post('/signals', s)
        .then(() => added++)
        .catch((e: ApiError) => {
          if (e.status !== 409) throw e
        })
    }
    await signOutOfApi()

    await signInWith('hr.director@psi.sample')
    for (const key of keys) if (HR.has(collectionOfMock(key))) await put(collectionOfMock(key), all[key])
    await signOutOfApi()

    await signInWith('cx.manager@psi.sample')
    const stored = await api.get<CollectionDoc[]>('/collections')
    expect(stored.map((d) => d.name)).toEqual(expect.arrayContaining(done))
    expect((await api.get<unknown[]>('/signals')).length).toBeGreaterThanOrEqual(added)
    await signOutOfApi()
    console.log(`seeded ${done.length + HR.size} collections and ${added} signals`)
  })
})
