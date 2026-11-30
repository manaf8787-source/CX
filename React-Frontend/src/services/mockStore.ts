import type * as MockData from './mockData'
import { sleep } from '../utils/random'
import { apiEnabled } from '../api/config'
import { boot, collectionOfMock, storedValue, watchCollection } from '../api/collections'

/**
 * Where the screens' data comes from.
 *
 * Without the backend (no VITE_API_URL): the generated sample data, as before, in its own chunk off the first-paint path.
 * With the backend: the same names, filled from the database when the portal opened (see api/collections.ts), and every change
 * sent back. Every repository call awaits `latency()` before touching `mock`, so the data is always loaded by then.
 */
export let mock: typeof MockData

/**
 * Settings and reference lists the portal needs to work (rules, matrix, CRM mapping options, question sets, access matrix,
 * glossary, feed list, survey moments). An empty database starts from these decided defaults; everything else starts empty.
 */
const DEFAULTS_WHEN_EMPTY = new Set([
  'MOCK_RULES_CONFIG',
  'MOCK_AI_ACCESS_MATRIX',
  'MOCK_MAPPING',
  'MOCK_MATRIX',
  'MOCK_QUESTION_SETS',
  'MOCK_WEEKLY_SAMPLE_SIZE',
  'MOCK_GLOSSARY_TERMS',
  'MOCK_SURVEY_TRIGGERS',
  'MOCK_PRODUCT_SURVEY_MOMENTS',
  'MOCK_FEEDS',
])

/**
 * Lists the backend's engines own (never saved as collections): signals (GET /signals; patterns are worked out from them in the
 * browser, as before), corrective actions and investigations (the fix engine, api/fixes.ts).
 */
const FROM_ENGINE: Record<string, () => unknown> = {
  MOCK_SIGNALS: () => boot.signals,
  MOCK_CORRECTIVE_ACTIONS: () => boot.fixes,
  MOCK_INVESTIGATIONS: () => boot.investigations,
  // 29 Nov: the mystery shopper cases, on /ms/cases (api/shopperCases.ts)
  MOCK_SHOPPER_CASES: () => boot.shopperCases,
  // 30 Nov: mystery shopper visits and shoppers, on /ms/assignments and /ms/shoppers (api/msAssignments.ts)
  MOCK_MS_ASSIGNMENTS: () => boot.msAssignments,
  MOCK_MS_SHOPPERS: () => boot.msShoppers,
  // 29 Nov: the weekly sample and its supervisor tests, on /weekly-sample
  MOCK_WEEKLY_SAMPLE: () => boot.weeklySample,
  MOCK_SUPERVISOR_TESTS: () => boot.supervisorTests,
  // 29 Nov: the close-the-loop call list, on /close-the-loop
  MOCK_DETRACTOR_CALL_ITEMS: () => boot.closeLoop,
}

function emptyLike(v: unknown): unknown {
  if (Array.isArray(v)) return []
  if (v && typeof v === 'object') return {}
  return v
}

function fromDatabase(sample: typeof MockData): typeof MockData {
  const source = sample as unknown as Record<string, unknown>
  const out: Record<string, unknown> = { ...source }
  for (const key of Object.keys(source)) {
    if (!key.startsWith('MOCK_')) continue
    if (key in FROM_ENGINE) {
      out[key] = FROM_ENGINE[key]()
      continue
    }
    const stored = storedValue<unknown>(collectionOfMock(key))
    out[key] = stored !== undefined && stored !== null ? stored : DEFAULTS_WHEN_EMPTY.has(key) ? source[key] : emptyLike(source[key])
  }
  // after a change, each collection that changed is sent back
  for (const key of Object.keys(out)) {
    if (key.startsWith('MOCK_') && !(key in FROM_ENGINE)) watchCollection(collectionOfMock(key), () => out[key])
  }
  return out as unknown as typeof MockData
}

const loaded = import('./mockData').then((m) => {
  mock = apiEnabled ? fromDatabase(m) : m
})

export async function latency(ms: number) {
  await Promise.all([loaded, sleep(apiEnabled ? 0 : ms)])
}
