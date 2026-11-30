import type { ShopperCase, ShopperProposedAction } from '../types'
import { api } from './client'
import { boot } from './collections'
import { stripNulls } from './fixes'

/**
 * Mystery shopper cases on the server (29 Nov): GET /ms/cases, one endpoint per workflow step. The server decides who may act, needs
 * a comment on every decision and on every "done", sends HR referrals (and escalations) to the HR officer and writes the audit log.
 * The screens keep reading `mock.MOCK_SHOPPER_CASES`; each step's answer replaces the case there (applyRecord).
 */
export async function loadShopperCases() {
  boot.shopperCases = (await api.get<ShopperCase[]>('/ms/cases').catch(() => [] as ShopperCase[])).map(stripNulls)
}

const id = (s: string) => encodeURIComponent(s)

export const caseApi = {
  review: (caseId: string, b: { approve: boolean; note?: string; by?: string }) =>
    api.post<ShopperCase>(`/ms/cases/${id(caseId)}/review`, { note: null, by: null, ...b }),
  decide: (
    caseId: string,
    n: number,
    b: { decision: 'confirmed' | 'modified' | 'rejected'; note?: string; plannedFor?: string; deliveredBy?: 'owner' | 'ld'; toHr?: boolean; by?: string },
  ) => api.post<ShopperCase>(`/ms/cases/${id(caseId)}/actions/${n}/decision`, { note: null, plannedFor: null, deliveredBy: null, toHr: false, by: null, ...b }),
  done: (caseId: string, n: number, b: { note: string; by?: string }) => api.post<ShopperCase>(`/ms/cases/${id(caseId)}/actions/${n}/done`, { by: null, ...b }),
  planLd: (caseId: string, n: number, b: { date: string; note: string; by: string }) => api.post<ShopperCase>(`/ms/cases/${id(caseId)}/actions/${n}/ld-plan`, b),
  status: (caseId: string, status: ShopperCase['status']) => api.post<ShopperCase>(`/ms/cases/${id(caseId)}/status`, { status }),
  // 30 Nov: the proposed actions while the case is with the CX side
  addAction: (caseId: string, b: ActionInput) => api.post<ShopperCase>(`/ms/cases/${id(caseId)}/actions`, { why: null, ...b }),
  editAction: (caseId: string, n: number, b: Partial<ActionInput>) => api.put<ShopperCase>(`/ms/cases/${id(caseId)}/actions/${n}`, { kind: null, text: null, why: null, ...b }),
  removeAction: (caseId: string, n: number) => api.del<ShopperCase>(`/ms/cases/${id(caseId)}/actions/${n}`),
  confirmActions: (caseId: string) => api.post<ShopperCase>(`/ms/cases/${id(caseId)}/actions/confirm`),
}

export interface ActionInput {
  kind: NonNullable<ShopperProposedAction['kind']>
  text: { en: string; ar: string }
  why?: { en: string; ar: string }
}
