import type { Signal } from '../types'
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
  /** The audit log, for the Super admin only (newest first, the last 500). */
  audit: [] as AuditEntry[],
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
  boot.directory = directory.some((u) => u.id === me.id) ? directory : [...directory, me]
  boot.signals = signals.map(dropNulls)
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

/** Saves one value now (one save at a time per collection, in order, each with the version it was based on). */
export function saveCollection(name: string, value: unknown): Promise<void> {
  const json = JSON.stringify(value ?? null)
  lastSent.set(name, json)
  const run = (queue.get(name) ?? Promise.resolve()).then(async () => {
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
