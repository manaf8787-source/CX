import type { Bi, EnvId, MsAssignment, MsShopper, ProductId } from '../types'
import type { BuiltChecklist, DeliveryMode } from '../data/msBuilder'
import { api } from './client'
import { boot } from './collections'

/**
 * 30 Nov: mystery shopper visits on the server (/ms/assignments). Distribution, the CX review of a submitted visit, the shopper's own
 * tasks (/ms/my-tasks) and the shopper list (/ms/shoppers: active portal users with the Shopper role). The screens keep reading
 * `mock.MOCK_MS_ASSIGNMENTS` and `mock.MOCK_MS_SHOPPERS`; each answer replaces the row there. The server scores the visit, opens the case
 * of a critical one and keeps the place (environment, branch, product). Only checklists built in the portal (on the server) are sent.
 */
export interface ServerAssignment {
  id: string
  checklistId: string
  scenarioId?: string | null
  shopperId: string
  dueAt: string
  delivery: DeliveryMode
  status: 'sent' | 'in_progress' | 'submitted' | 'approved' | 'returned'
  createdAt: string
  submittedAt?: string | null
  score?: number | null
  criticalFailure?: boolean
  criticalQuestionIds?: string[] | null
  envId?: string
  product?: string
  branchId?: string | null
  branchName?: Bi | null
  reviewNote?: string | null
}

export interface ServerShopper {
  id: string
  name: string
  email: string
  active: boolean
  sent: number
  completed: number
  onTime: number
}

export interface ServerTaskView {
  assignmentId: string
  nameEn: string
  nameAr: string
  channel: string
  scenario?: { titleEn: string; titleAr: string } | null
  dueAt: string
  status: ServerAssignment['status']
  questions: {
    id: string
    position: number
    textEn: string
    textAr: string
    type: 'single' | 'multi' | 'dropdown' | 'yesno' | 'rating' | 'text' | 'file'
    options?: { id: string; labelEn: string; labelAr: string }[] | null
    required: boolean
    showIf?: { questionId: string; optionIds: string[] } | null
    accept?: ('photo' | 'document' | 'audio')[] | null
  }[]
  answers: Record<string, unknown>
  envName?: Bi | null
  branchName?: Bi | null
  returnNote?: string | null
}

const STATUS: Record<ServerAssignment['status'], MsAssignment['status']> = {
  sent: 'sent',
  in_progress: 'progress',
  submitted: 'submitted',
  approved: 'approved',
  returned: 'returned',
}

const viaOf = (d: DeliveryMode): MsAssignment['via'] => (d.startsWith('wa') ? 'wa' : d === 'sms_link' ? 'sms' : 'email')

export function assignmentFromServer(a: ServerAssignment): MsAssignment {
  const row: MsAssignment = {
    id: a.id,
    checklistId: a.checklistId,
    scenarioId: a.scenarioId ?? '',
    shopperId: a.shopperId,
    via: viaOf(a.delivery),
    delivery: a.delivery,
    sentAt: a.createdAt,
    dueAt: a.dueAt,
    status: STATUS[a.status] ?? 'sent',
  }
  if (a.envId) row.envId = a.envId as EnvId
  if (a.product) row.product = a.product as ProductId
  if (a.branchId) row.branchId = a.branchId
  if (a.score != null) row.score = a.score
  if (a.criticalQuestionIds) row.criticalFails = a.criticalQuestionIds.length
  if (a.reviewNote) row.reviewNote = a.reviewNote
  return row
}

export function shopperFromServer(s: ServerShopper): MsShopper {
  // reliability: the share of completed visits handed in by their due date
  return {
    id: s.id,
    name: s.name,
    type: 'internal',
    email: s.email,
    shopsCompleted: s.completed,
    reliability: s.completed ? Math.round((100 * s.onTime) / s.completed) : 100,
    active: s.active,
  }
}

/** The shopper reads their own tasks; the CX side reads every visit (an environment manager, their environment's). Anyone else: none. */
export async function loadMsAssignments() {
  const mine = boot.me?.roleId === 'shopper'
  const rows = await (mine ? api.get<ServerAssignment[]>('/ms/my-tasks') : api.get<ServerAssignment[]>('/ms/assignments')).catch(() => [] as ServerAssignment[])
  boot.msAssignments = rows.map(assignmentFromServer)
  boot.msShoppers = mine ? [] : (await api.get<ServerShopper[]>('/ms/shoppers').catch(() => [] as ServerShopper[])).map(shopperFromServer)
}

const id = (s: string) => encodeURIComponent(s)

export const msApi = {
  mine: () => api.get<ServerAssignment[]>('/ms/my-tasks'),
  send: (b: { checklistId: string; scenarioId: string | null; shopperId: string; dueAt: string; delivery: DeliveryMode; envId?: string; product?: string; branchId?: string }) =>
    api.post<{ assignment: ServerAssignment; token: string | null }>('/ms/assignments', { envId: null, product: null, branchId: null, ...b }),
  review: (assignmentId: string, b: { approve: boolean; note?: string }) =>
    api.post<{ assignment: ServerAssignment; token: string | null }>(`/ms/assignments/${id(assignmentId)}/review`, { note: null, ...b }),
  openMine: (assignmentId: string) => api.get<ServerTaskView>(`/ms/my-tasks/${id(assignmentId)}`),
  saveMine: (assignmentId: string, answers: Record<string, unknown>) => api.put<ServerTaskView>(`/ms/my-tasks/${id(assignmentId)}/answers`, answers),
  submitMine: (assignmentId: string) => api.post<{ score: number | null; criticalFailure: boolean; severity: string }>(`/ms/my-tasks/${id(assignmentId)}/submit`),
  openByLink: (token: string) => api.get<ServerTaskView>(`/ms/t/${id(token)}`),
  saveByLink: (token: string, answers: Record<string, unknown>) => api.put<ServerTaskView>(`/ms/t/${id(token)}/answers`, answers),
  submitByLink: (token: string) => api.post<{ score: number | null; criticalFailure: boolean; severity: string }>(`/ms/t/${id(token)}/submit`),
}

/** The address of the task page a link delivery sends to the shopper (no sign-in). */
export const taskLink = (token: string) => `${typeof window === 'undefined' ? '' : window.location.origin}/task/${encodeURIComponent(token)}`

/** The shopper's task as a checklist the form can show: no weights, no critical flags, no scores (the shopper never sees them). */
export function checklistFromTask(v: ServerTaskView): BuiltChecklist {
  return {
    id: v.assignmentId,
    familyId: v.assignmentId,
    version: 1,
    name: { en: v.nameEn, ar: v.nameAr },
    product: 're',
    channel: v.channel as BuiltChecklist['channel'],
    status: 'published',
    createdBy: '',
    updatedAt: v.dueAt,
    questions: [...v.questions]
      .sort((a, b) => a.position - b.position)
      .map((q) => ({
        id: q.id,
        text: { en: q.textEn, ar: q.textAr },
        type: q.type,
        options: q.options ? q.options.map((o) => ({ id: o.id, label: { en: o.labelEn, ar: o.labelAr }, score: 0 })) : undefined,
        weight: 0,
        critical: false,
        required: q.required,
        ...(q.showIf ? { showIf: q.showIf } : {}),
        ...(q.accept ? { accept: q.accept } : {}),
      })),
  }
}

/** The answers worth sending: an empty one is left out (the server keeps what the shopper filled in). */
export function cleanAnswers(a: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(a).filter(([, v]) => v !== undefined && v !== null && v !== '' && !(Array.isArray(v) && v.length === 0)))
}
