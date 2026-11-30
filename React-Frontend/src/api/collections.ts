import type { CorrectiveAction, DetractorCallItem, Investigation, MsAssignment, MsShopper, ShopperCase, Signal } from '../types'
import type { AuditEntry } from '../data/auditLog'
import { api, ApiError } from './client'
import { getToken } from './token'
import type { ApiUser } from './auth'

/**
 * The portal's data in the database (29 Nov).
 *
 * How it works, in three steps:
 *  1. When the portal opens, `hydrateFromApi()` loads everything this person may read in one call (GET /collections), plus who they
 *     are, the user directory and the signals. Nothing is filled in: an empty database gives empty screens.
 *  2. The screens work on that data in memory, exactly as they did on the sample data.
 *  3. After every change (a button that saves), `syncCollections()` sends back each collection that changed (PUT /collections/{name}).
 *
 * The backend keeps the list of collection names and who may read or change each (CollectionAccess.cs).
 */

export interface CollectionDoc {
  name: string
  value: unknown
  version: number
  savedAt: string
  savedBy: string
}

/** What the portal loaded when it opened. */
export const boot = {
  signedIn: false,
  me: null as ApiUser | null,
  directory: [] as ApiUser[],
  docs: new Map<string, CollectionDoc>(),
  signals: [] as Signal[],
  /** From the fix engine (GET /fixes, /investigations), see api/fixes.ts. */
  fixes: [] as CorrectiveAction[],
  investigations: [] as Investigation[],
  /** 29 Nov: the mystery shopper cases (GET /ms/cases), see api/shopperCases.ts. */
  shopperCases: [] as ShopperCase[],
  /** 30 Nov: mystery shopper visits and shoppers on the server (GET /ms/assignments or /ms/my-tasks, /ms/shoppers), see api/msAssignments.ts. */
  msAssignments: [] as MsAssignment[],
  msShoppers: [] as MsShopper[],
  /** 29 Nov: checklists and scenarios built in the portal, as the server keeps them (data/msBuilder.ts converts them). */
  msChecklists: [] as unknown[],
  msScenarios: [] as unknown[],
  /** 29 Nov: the survey contact policy (GET /surveys/contact-policy; data/contactPolicy.ts). */
  contactPolicy: null as unknown,
  /** 29 Nov: the gift register (GET /gifts/state; data/gifts.ts). */
  gifts: null as unknown,
  /** 30 Nov: the HR SLA rules (GET /hr/sla/rules); null for a role that cannot open the HR pages. */
  hrSlaRules: null as unknown,
  /** 29 Nov: this week's sample of the AI team's work and the supervisor tests (GET /weekly-sample). */
  weeklySample: [] as unknown[],
  supervisorTests: [] as unknown[],
  /** 29 Nov: the close-the-loop call list (GET /close-the-loop). */
  closeLoop: [] as DetractorCallItem[],
  /** 29 Nov: the custom roles from /custom-roles (all of them for the Users page readers, else only the person's own). */
  customRoles: [] as { id: string; name: string; screens: Record<string, 'view' | 'edit'> }[],
  /** The audit log, for the Super admin only (newest first, the last 500). */
  audit: [] as AuditEntry[],
}

/**
 * 29 Nov: the screens' settings that are versioned settings on the backend (history, validation, who may edit; the fix engine reads
 * the rules and the matrix from there). Same value, same shape; only where it is kept changes.
 */
export const SETTING_OF: Record<string, string> = {
  'rules-config': 'rules',
  matrix: 'escalation_matrix',
  mapping: 'crm_mapping',
  // the survey question editor (data/surveyEditor.ts) keeps its whole list here
  'store-surveysets': 'survey_sets',
  // 29 Nov: the shared stores that are settings on the backend (history, validation, who may edit; the engines read them)
  'store-callsurveyrule': 'call_survey_rule',
  'store-agentsettings': 'agent_settings',
  'store-replylibrary': 'reply_library',
  'store-brightcallmapping': 'brightcall_mapping',
  'store-campaignlinks': 'campaign_links',
  'store-hrstagemap': 'hr_stage_map',
  // 30 Nov: who is on leave (Team availability); the server checks it before giving anyone a close-the-loop row
  'store-away': 'cx_away',
  // 30 Nov: the mystery shopper workflow (the case service reads it), who is informed per product, who handles what per product, the
  // integrations list (the server refuses a secret in it)
  'store-shopperworkflow': 'shopper_workflow',
  'store-noticerecipients': 'notice_recipients',
  'store-productrouting': 'product_routing',
  'store-integrations': 'integrations',
  // 30 Nov: the branches and galleries a mystery shopper visit targets (CX manager)
  'store-msbranches': 'ms_branches',
}

/**
 * 29 Nov: a setting kept in another shape on the backend. The HR stage map is a list of rows on the screen ({ odooStage, model, event })
 * and an object (stage name to event) on the backend.
 */
const ADAPT: Record<string, { toSetting: (v: unknown) => unknown; fromSetting: (v: unknown) => unknown }> = {
  hr_stage_map: {
    toSetting: (v) => (Array.isArray(v) ? Object.fromEntries(v.map((r: { odooStage: string; event: string }) => [r.odooStage, r.event])) : v),
    fromSetting: (v) =>
      v && typeof v === 'object' && !Array.isArray(v)
        ? Object.entries(v as Record<string, string>).map(([odooStage, event]) => ({
            odooStage,
            model: /submit|approved|done|cancelled/i.test(odooStage) ? 'approval.request' : 'hr.applicant',
            event,
          }))
        : v,
  },
}
const fromSetting = (key: string, v: unknown) => (ADAPT[key] ? ADAPT[key].fromSetting(v) : v)
export const toSetting = (key: string, v: unknown) => (ADAPT[key] ? ADAPT[key].toSetting(v) : v)

/**
 * A value that is still being written and that the backend would refuse (a set or a question just added, wording not yet typed):
 * it stays in this browser until the next complete save, rather than showing "not saved" for a step that is not finished.
 */
const DRAFT: Record<string, (value: unknown) => boolean> = {
  survey_sets: (v) =>
    Array.isArray(v) && v.some((set) => Array.isArray(set?.questions) && set.questions.some((q: { en?: string; ar?: string }) => !q?.en?.trim() || !q?.ar?.trim())),
}

/** The version of each setting this browser last read or saved (0: never saved). */
const settingVersion = new Map<string, number>()

interface SettingVersionDoc {
  key: string
  version: number
  value: unknown
  at: string
  byUserId: string
}

/** The sample-data key MOCK_AGENT_DIRECTORY is the collection "agent-directory". */
export const collectionOfMock = (key: string) => key.replace(/^MOCK_/, '').toLowerCase().replace(/_/g, '-')

/** The browser key psicx.gifts is the collection "store-gifts". */
export const collectionOfStore = (key: string) => `store-${key.replace(/^psicx\./, '').toLowerCase()}`

/** Loads everything once, before the app starts. Without a session (the sign-in page) it loads nothing. */
export async function hydrateFromApi(): Promise<void> {
  if (!getToken()) return
  try {
    boot.me = await api.get<ApiUser>('/auth/me')
  } catch {
    return // the token is old: the client cleared it, the person signs in again
  }
  const me = boot.me
  boot.signedIn = true
  const [docs, directory, signals] = await Promise.all([
    api.get<CollectionDoc[]>('/collections').catch(() => [] as CollectionDoc[]),
    api.get<ApiUser[]>('/users').catch(() => [] as ApiUser[]), // only the roles that open the user list get it
    api.get<Signal[]>('/signals').catch(() => [] as Signal[]),
  ])
  for (const d of docs) boot.docs.set(d.name, d)
  // a saved setting wins over an older copy kept as a collection (before 29 Nov); without either the defaults apply
  await Promise.all(
    Object.entries(SETTING_OF).map(async ([name, key]) => {
      const v = await api.get<SettingVersionDoc>(`/settings/${key}`).catch(() => undefined)
      settingVersion.set(name, v?.version ?? 0)
      if (v) boot.docs.set(name, { name, value: fromSetting(key, v.value), version: v.version, savedAt: v.at, savedBy: v.byUserId })
    }),
  )
  boot.directory = directory.some((u) => u.id === me.id) ? directory : [...directory, me]
  boot.signals = signals.map(dropNulls)
  const roles = await api.get<typeof boot.customRoles>('/custom-roles').catch(() => undefined)
  const mine = roles ? undefined : await api.get<{ role: (typeof boot.customRoles)[number] | null }>('/custom-roles/mine').catch(() => undefined)
  boot.customRoles = roles ?? (mine?.role ? [mine.role] : [])
  const { loadEngine } = await import('./fixes')
  await loadEngine()
  const { loadShopperCases } = await import('./shopperCases')
  await loadShopperCases()
  const { loadMsAssignments } = await import('./msAssignments')
  await loadMsAssignments()
  // the builder is open to the CX side and to people given access; anyone else gets 403 and an empty list
  const [msChecklists, msScenarios] = await Promise.all([
    api.get<unknown[]>('/ms/checklists').catch(() => [] as unknown[]),
    api.get<unknown[]>('/ms/scenarios').catch(() => [] as unknown[]),
  ])
  boot.msChecklists = msChecklists
  boot.msScenarios = msScenarios
  boot.contactPolicy = await api.get<unknown>('/surveys/contact-policy').catch(() => null)
  boot.gifts = await api.get<unknown>('/gifts/state').catch(() => null)
  boot.hrSlaRules = await api.get<unknown>('/hr/sla/rules').catch(() => null)
  const ws = await api.get<{ items: unknown[]; tests: unknown[] }>('/weekly-sample').catch(() => ({ items: [], tests: [] }))
  // the verdict stays null until read (the screens count `verdict !== null`); other empty fields are dropped
  boot.weeklySample = ws.items.map((i) => ({ ...dropNulls(i as object), verdict: (i as { verdict?: boolean | null }).verdict ?? null }))
  boot.supervisorTests = ws.tests
  const { stripNulls } = await import('./fixes')
  boot.closeLoop = (await api.get<DetractorCallItem[]>('/close-the-loop').catch(() => [] as DetractorCallItem[])).map(stripNulls)
  if (me.roleId === 'admin') boot.audit = (await api.get<{ items: AuditEntry[] }>('/audit?take=500').catch(() => ({ items: [] }))).items
}

/** The backend writes an empty field as null; the screens expect it to be absent (`agentRef?: string`). */
function dropNulls<T extends object>(o: T): T {
  return Object.fromEntries(Object.entries(o).filter(([, v]) => v !== null)) as T
}

/** The stored value of a collection, or undefined when it was never saved. */
export function storedValue<T>(name: string): T | undefined {
  return boot.docs.get(name)?.value as T | undefined
}

// ---- saving -----------------------------------------------------------------------------------------------------------

const watched = new Map<string, () => unknown>()
const lastSent = new Map<string, string>()
const queue = new Map<string, Promise<void>>()

/** Fired when a save is refused (someone else saved first, or this role may not change it). The detail says which collection and why. */
export const SYNC_ERROR_EVENT = 'psicx:sync-error'

/** Keeps an eye on one collection: `syncCollections()` sends it when its content changed. */
export function watchCollection(name: string, read: () => unknown) {
  watched.set(name, read)
  lastSent.set(name, JSON.stringify(read() ?? null))
}

/**
 * 30 Nov: reads one collection again after the server wrote to it (the close-the-loop interview and re-survey add their line to
 * "interactions" there). Puts the fresh value in `into` (the list the screens read) and marks it as sent, so the browser does not send
 * its older copy back over the server's.
 */
export async function reloadCollection<T>(name: string, into: T[]): Promise<void> {
  const fresh = await api.get<CollectionDoc>(`/collections/${encodeURIComponent(name)}`).catch(() => undefined)
  if (!fresh) return
  boot.docs.set(name, fresh)
  into.splice(0, into.length, ...((Array.isArray(fresh.value) ? fresh.value : []) as T[]))
  lastSent.set(name, JSON.stringify(into))
}

/** Saves one value now (one save at a time per collection, in order, each with the version it was based on). */
export function saveCollection(name: string, value: unknown): Promise<void> {
  const json = JSON.stringify(value ?? null)
  lastSent.set(name, json)
  const run = (queue.get(name) ?? Promise.resolve()).then(async () => {
    const key = SETTING_OF[name]
    if (key) return saveSetting(name, key, json)
    try {
      const expectedVersion = boot.docs.get(name)?.version ?? 0
      const saved = await api.put<CollectionDoc>(`/collections/${encodeURIComponent(name)}`, { value: JSON.parse(json), expectedVersion })
      boot.docs.set(name, saved)
    } catch (e) {
      const status = e instanceof ApiError ? e.status : 0
      if (typeof window !== 'undefined') window.dispatchEvent(new CustomEvent(SYNC_ERROR_EVENT, { detail: { name, status, message: (e as Error).message } }))
      if (status === 409) {
        // someone saved first: take their version so the next save is based on it (this change is not applied)
        const fresh = await api.get<CollectionDoc>(`/collections/${encodeURIComponent(name)}`).catch(() => undefined)
        if (fresh) boot.docs.set(name, fresh)
      }
    }
  })
  queue.set(name, run)
  return run
}

/** A setting is saved as its next version; the backend checks who may edit it and whether the value is valid. */
async function saveSetting(name: string, key: string, json: string) {
  if (DRAFT[key]?.(JSON.parse(json))) return
  try {
    const saved = await api.put<SettingVersionDoc>(`/settings/${key}`, { value: toSetting(key, JSON.parse(json)), expectedVersion: settingVersion.get(name) ?? 0, note: null })
    settingVersion.set(name, saved.version)
    boot.docs.set(name, { name, value: fromSetting(key, saved.value), version: saved.version, savedAt: saved.at, savedBy: saved.byUserId })
  } catch (e) {
    const status = e instanceof ApiError ? e.status : 0
    if (typeof window !== 'undefined') window.dispatchEvent(new CustomEvent(SYNC_ERROR_EVENT, { detail: { name, status, message: (e as Error).message } }))
    if (status === 409) {
      const fresh = await api.get<SettingVersionDoc>(`/settings/${key}`).catch(() => undefined)
      if (fresh) settingVersion.set(name, fresh.version)
    }
  }
}

/** Sends every watched collection whose content changed since it was last sent. Called after each successful change. */
export async function syncCollections(): Promise<void> {
  // heads and C-level are informed only (the backend refuses their saves): nothing is sent for them
  if (!boot.signedIn || boot.me?.roleId === 'exec' || boot.me?.roleId === 'shopper') return
  const jobs: Promise<void>[] = []
  for (const [name, read] of watched) {
    const json = JSON.stringify(read() ?? null)
    if (json !== lastSent.get(name)) jobs.push(saveCollection(name, JSON.parse(json)))
  }
  await Promise.all(jobs)
}
