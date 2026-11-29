import type { CorrectiveAction, CorrectiveActionKind, CorrectiveActionStatus, Investigation, Pattern, ProductId } from '../types'
import { api } from './client'
import { boot } from './collections'

/**
 * Corrective actions and investigations on the backend's fix engine (29 Nov). The engine decides: who may act, the 5-working-day
 * approval window, the due date from the escalation matrix, the 60-day check, the second step, and the audit trail.
 *
 * The screens keep reading the same list in memory (`mock.MOCK_CORRECTIVE_ACTIONS`, filled from GET /fixes when the portal opens);
 * every button calls its endpoint and the engine's answer replaces the record in that list, so every view shows what the engine saved.
 */

/** The engine writes an empty field as null; the screens expect it to be absent. */
export function stripNulls<T>(v: T): T {
  if (Array.isArray(v)) return v.map(stripNulls) as T
  if (v && typeof v === 'object') return Object.fromEntries(Object.entries(v).filter(([, x]) => x !== null).map(([k, x]) => [k, stripNulls(x)])) as T
  return v
}

/** Puts the engine's copy in the list the screens read, in place (same array, same object), and returns it. */
export function applyRecord<T extends { id: string }>(list: T[], record: T): T {
  const clean = stripNulls(record)
  const i = list.findIndex((x) => x.id === clean.id)
  if (i < 0) {
    list.push(clean)
    return clean
  }
  const target = list[i] as Record<string, unknown>
  for (const k of Object.keys(target)) if (!(k in clean)) delete target[k]
  Object.assign(target, clean)
  return list[i]
}

/** Replaces the whole list with the engine's (after a step that may add records the screen did not ask for, e.g. Agent 5's fix). */
export async function reloadFixes(fixes: CorrectiveAction[]) {
  const fresh = await api.get<CorrectiveAction[]>('/fixes')
  fixes.splice(0, fixes.length, ...fresh.map(stripNulls))
}

export async function loadEngine() {
  const [fixes, investigations] = await Promise.all([
    api.get<CorrectiveAction[]>('/fixes').catch(() => [] as CorrectiveAction[]), // roles without the Actions page get nothing
    api.get<Investigation[]>('/investigations').catch(() => [] as Investigation[]),
  ])
  boot.fixes = fixes.map(stripNulls)
  boot.investigations = investigations.map(stripNulls)
}

const id = (s: string) => encodeURIComponent(s)

export const fixApi = {
  decide: (fixId: string, decision: 'approved' | 'modified' | 'rejected', reason?: string) =>
    api.post<CorrectiveAction>(`/fixes/${id(fixId)}/decision`, { decision, reason: reason || null, newOwner: null }),
  propose: (b: {
    kind: CorrectiveActionKind
    owner: string
    product: ProductId
    title: { en: string; ar: string }
    patternId?: string
    envId?: string
    fromInsight?: CorrectiveAction['fromInsight']
    proposedBy?: { en: string; ar: string }
  }) => api.post<CorrectiveAction>('/fixes', { patternId: null, envId: null, fromInsight: null, proposedBy: null, ...b }),
  /** The screen's status moves, each to its own step on the engine. */
  setStatus: (fixId: string, status: CorrectiveActionStatus, completion?: { note: string; doneOn: string; evidence?: string }) => {
    switch (status) {
      case 'approved':
        return fixApi.decide(fixId, 'approved')
      case 'in_progress':
        return api.post<CorrectiveAction>(`/fixes/${id(fixId)}/start`)
      case 'verification':
        return api.post<CorrectiveAction>(`/fixes/${id(fixId)}/done`, {
          note: completion?.note ?? '',
          doneOn: completion?.doneOn ?? new Date().toISOString().slice(0, 10),
          evidence: completion?.evidence ?? null,
        })
      case 'effective':
      case 'partial':
      case 'failed':
        return api.post<CorrectiveAction>(`/fixes/${id(fixId)}/verdict`, { verdict: status })
      default:
        throw new Error(`A fix does not move back to "${status}".`)
    }
  },
  secondStep: (parentId: string) => api.post<CorrectiveAction>(`/fixes/${id(parentId)}/second-step`),
  investigateFromFix: (fixId: string, environment?: string) => api.post<Investigation>(`/fixes/${id(fixId)}/investigation`, { environment: environment ?? null }),
  acceptAsIs: (fixId: string) => api.post<CorrectiveAction>(`/fixes/${id(fixId)}/accept-as-is`),
  investigateFirst: (fixId: string, environment?: string, reason?: string) =>
    api.post<{ fix: CorrectiveAction; investigation: Investigation | null }>(`/fixes/${id(fixId)}/investigate-first`, { environment: environment ?? null, reason: reason ?? null }),
  requestInvestigation: (b: { patternId?: string; kind: Investigation['kind']; requestedCount?: number; environment?: string; scenario?: string; lookFor?: string }) =>
    api.post<Investigation>('/investigations', { patternId: null, requestedCount: null, environment: null, scenario: null, lookFor: null, envId: null, ...b }),
  returnInvestigation: (invId: string, resultSummary: string) => api.post<Investigation>(`/investigations/${id(invId)}/return`, { resultSummary }),
  import: (fixes: CorrectiveAction[], investigations: Investigation[]) => api.post<number>('/fixes/import', { fixes, investigations }),
}

export type { Pattern }
