// Fills an empty database with the same sample data the portal shows without the backend. Skipped unless PSICX_SEED=1.
// Start the API, then:  PSICX_SEED=1 VITE_API_URL=http://localhost:5209 npx vitest run -c vitest.api.config.ts seed
// Run it once. Without it the database stays empty and the screens show nothing until real data arrives.
import { describe, expect, it } from 'vitest'
import * as sample from '../services/mockData'
import { api, ApiError } from './client'
import { signInWith, signOutOfApi } from './auth'
import { collectionOfMock, SETTING_OF, type CollectionDoc } from './collections'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_SEED === '1' ? describe : describe.skip

/** Kept by the HR roles only (the CX manager may not write them). */
const HR = new Set(['hr-pool'])
/** Owned by the fix engine: imported there, not saved as collections. */
const ENGINE = new Set(['corrective-actions', 'investigations', 'shopper-cases', 'weekly-sample', 'supervisor-tests', 'detractor-call-items'])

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
      if (HR.has(name) || ENGINE.has(name)) continue
      if (SETTING_OF[name]) {
        // a versioned setting (first version only: a setting that already has one is left as it is)
        await api.put(`/settings/${SETTING_OF[name]}`, { value: all[key], expectedVersion: 0, note: 'Sample data' }).catch((e: ApiError) => {
          if (e.status !== 409) throw e
        })
        continue
      }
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
    // corrective actions and investigations: into the fix engine, once (refused when it already holds some)
    await api.post('/fixes/import', { fixes: sample.MOCK_CORRECTIVE_ACTIONS, investigations: sample.MOCK_INVESTIGATIONS }).catch((e: ApiError) => {
      if (e.status !== 409) throw e
    })
    // 29 Nov: the survey answers (built from the sample survey rows, as the screens show them), onto /surveys/responses once
    {
      const { buildSurveyResponses } = await import('../services/surveyResponses')
      const { answerToServer } = await import('./surveyAnswers')
      await api.post('/surveys/responses/import', { responses: buildSurveyResponses(sample.MOCK_VOC_DETAIL).map(answerToServer) }).catch((e: ApiError) => {
        if (e.status !== 409) throw e
      })
    }
    // 29 Nov: this week's sample of the AI team's work, onto /weekly-sample (refused once the week is being judged)
    await api.post('/weekly-sample/import', { items: sample.MOCK_WEEKLY_SAMPLE }).catch((e: ApiError) => {
      if (e.status !== 409) throw e
    })
    // 29 Nov: the close-the-loop call list, onto /close-the-loop once
    await api.post('/close-the-loop/import', { items: sample.MOCK_DETRACTOR_CALL_ITEMS }).catch((e: ApiError) => {
      if (e.status !== 409) throw e
    })
    // 29 Nov: the gift register, onto /gifts once
    const { GIFT_SAMPLE } = await import('../data/gifts')
    const { giftImportBody } = await import('./giftImport')
    await api.post('/gifts/import', giftImportBody(GIFT_SAMPLE)).catch((e: ApiError) => {
      if (e.status !== 409) throw e
    })
    // 29 Nov: the mystery shopper cases, onto /ms/cases once
    await api.post('/ms/cases/import', { cases: sample.MOCK_SHOPPER_CASES }).catch((e: ApiError) => {
      if (e.status !== 409) throw e
    })
    await signOutOfApi()

    await signInWith('hr.director@psi.sample')
    for (const key of keys) if (HR.has(collectionOfMock(key))) await put(collectionOfMock(key), all[key])
    await signOutOfApi()

    await signInWith('cx.manager@psi.sample')
    const stored = await api.get<CollectionDoc[]>('/collections')
    expect(stored.map((d) => d.name)).toEqual(expect.arrayContaining(done.filter((n) => !SETTING_OF[n])))
    expect((await api.get<unknown[]>('/fixes')).length).toBeGreaterThan(0)
    expect((await api.get<unknown[]>('/signals')).length).toBeGreaterThanOrEqual(added)
    await signOutOfApi()
    console.log(`seeded ${done.length + HR.size} collections and ${added} signals`)
  })
})
