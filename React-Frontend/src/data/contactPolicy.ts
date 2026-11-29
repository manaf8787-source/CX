import { useSyncExternalStore } from 'react'
import type { Bi } from '../types'
import { apiEnabled } from '../api/config'
import { boot, SYNC_ERROR_EVENT } from '../api/collections'
import { api } from '../api/client'

/**
 * Survey contact policy (29 Nov, owner): how often one person may be asked, across every PSI product. Replaces the old single
 * "CSAT/CES once in 30 days, NPS once in 90 days" caps, which let only one product ask a customer who uses several.
 *
 * Layers, as in Qualtrics' contact frequency rules (a global directory rule + custom rules per survey, the custom rule taking
 * priority): 1) a global cap per person across all products; 2) a cap per product and instrument; 3) a brand NPS cap;
 * 4) exemptions (reminders, one-tap in-app ratings, the re-survey after a closed complaint); 5) a priority order that decides
 * which survey goes when two compete; 6) sampling per product.
 *
 * Owned and edited by the Super admin and the Admin only (Admin > Survey contact rules); every change is audited. The CX side
 * sees it read-only in the Surveys hub. Backend: Survey-Contact-Policy-Backend-Spec.md.
 */
export type PolicyProduct = 're' | 'af' | 'pm' | 'cl' | 'to' | 'ev' | 'wl'
export const POLICY_PRODUCTS: { id: PolicyProduct; name: Bi }[] = [
  { id: 're', name: { en: 'PSI Real Estate (sales and leasing)', ar: 'PSI العقارية (البيع والتأجير)' } },
  { id: 'af', name: { en: 'After-Sales', ar: 'ما بعد البيع' } },
  { id: 'pm', name: { en: 'Property management and maintenance (PropX)', ar: 'إدارة العقارات والصيانة (PropX)' } },
  { id: 'cl', name: { en: 'PSI Club', ar: 'نادي PSI' } },
  { id: 'to', name: { en: 'Tour Estate', ar: 'تور إستيت' } },
  { id: 'ev', name: { en: 'PSI Events', ar: 'فعاليات PSI' } },
  { id: 'wl', name: { en: 'PSI Wallet', ar: 'محفظة PSI' } },
]
export const productName = (id: PolicyProduct) => POLICY_PRODUCTS.find((p) => p.id === id)!.name

/** A survey moment that can compete for a customer's attention; the order of `priorities` decides who wins. */
export type MomentId =
  | 'recovery_resurvey'
  | 'nps_milestone'
  | 'deposit_moveout'
  | 'owner_agreement'
  | 'maintenance_repair'
  | 'move_in'
  | 'lease_renewal'
  | 'tour_end'
  | 'call_survey'
  | 'digital_step'
  | 'amc_visit'
  | 'silence_why'
  | 'brand_nps'
export const MOMENTS: Record<MomentId, { name: Bi; example: Bi }> = {
  recovery_resurvey: {
    name: { en: 'Re-survey after a closed complaint', ar: 'إعادة الاستبيان بعد إغلاق شكوى' },
    example: { en: 'Close the loop, 7–14 days after resolution', ar: 'إغلاق الحلقة، بعد 7–14 يوماً من الحل' },
  },
  nps_milestone: {
    name: { en: 'NPS after a completed transaction', ar: 'NPS بعد معاملة مكتملة' },
    example: { en: 'Deal, lease signed, handover', ar: 'صفقة، توقيع عقد إيجار، تسليم' },
  },
  deposit_moveout: { name: { en: 'Move-out and deposit refund', ar: 'الإخلاء واسترداد التأمين' }, example: { en: 'PropX S5', ar: 'PropX S5' } },
  owner_agreement: {
    name: { en: 'Owner: management agreement', ar: 'المالك: اتفاقية الإدارة' },
    example: { en: 'PropX S6, start and renewal', ar: 'PropX S6، البداية والتجديد' },
  },
  maintenance_repair: { name: { en: 'Repair done', ar: 'إنجاز الصيانة' }, example: { en: 'PropX S1', ar: 'PropX S1' } },
  move_in: { name: { en: 'Move-in', ar: 'الاستلام' }, example: { en: 'PropX S3', ar: 'PropX S3' } },
  lease_renewal: { name: { en: 'Lease renewal', ar: 'تجديد عقد الإيجار' }, example: { en: 'PropX S4', ar: 'PropX S4' } },
  tour_end: {
    name: { en: 'End of a tour', ar: 'نهاية الجولة' },
    example: { en: 'Tour Estate: guide, car, schedule', ar: 'تور إستيت: المرشد والسيارة والجدول' },
  },
  call_survey: { name: { en: 'After a call', ar: 'بعد مكالمة' }, example: { en: 'AI call center: CSAT + CES', ar: 'مركز الاتصال الذكي: CSAT + CES' } },
  digital_step: {
    name: { en: 'After a digital step', ar: 'بعد خطوة رقمية' },
    example: { en: 'App or website, identified users only', ar: 'التطبيق أو الموقع، للمستخدمين المعرّفين فقط' },
  },
  amc_visit: { name: { en: 'Planned maintenance visit', ar: 'زيارة الصيانة الدورية' }, example: { en: 'PropX S2', ar: 'PropX S2' } },
  silence_why: {
    name: { en: '"What stopped you?"', ar: '«ما الذي أوقفك؟»' },
    example: { en: 'After days of silence on an enquiry', ar: 'بعد أيام من الصمت على استفسار' },
  },
  brand_nps: { name: { en: 'PSI brand NPS', ar: 'NPS عن PSI كشركة' }, example: { en: 'Relationship survey', ar: 'استبيان العلاقة' } },
}

export interface ProductRule {
  product: PolicyProduct
  /** CSAT or CES from this product at most once in this many days. */
  csatCesDays: number
  /** NPS from this product at most once in this many days. */
  npsDays: number
  /** Share of eligible moments that get a survey, %. 100 = everyone. */
  samplePct: number
}

export interface ContactPolicy {
  /** Global cap: at most `maxInvites` survey invitations per person in any `windowDays` rolling window, all products and channels. */
  maxInvites: number
  windowDays: number
  /** At least this many days between any two invitations to the same person. */
  minGapDays: number
  /** PSI brand NPS at most once in this many days. */
  brandNpsDays: number
  /** A survey that lost to a higher priority waits this many days for a free slot, then is dropped. */
  queueDays: number
  /** An event that arrives late (after an outage) still gets its survey within this many hours of the moment; later = dropped. */
  lateEventHours: number
  /** Exemptions: these do not count against the caps. */
  exemptReminders: boolean
  exemptInApp: boolean
  /** The re-survey after a closed complaint is always allowed once, even over the caps. */
  recoveryAlwaysOnce: boolean
  products: ProductRule[]
  /** Highest first. */
  priorities: MomentId[]
  updatedBy?: string
  updatedAt?: string
}

export const DEFAULT_POLICY: ContactPolicy = {
  maxInvites: 4,
  windowDays: 30,
  minGapDays: 7,
  brandNpsDays: 180,
  queueDays: 3,
  lateEventHours: 48,
  exemptReminders: true,
  exemptInApp: true,
  recoveryAlwaysOnce: true,
  products: [
    { product: 're', csatCesDays: 30, npsDays: 90, samplePct: 100 },
    { product: 'af', csatCesDays: 30, npsDays: 90, samplePct: 100 },
    { product: 'pm', csatCesDays: 30, npsDays: 90, samplePct: 100 },
    { product: 'cl', csatCesDays: 30, npsDays: 90, samplePct: 100 },
    { product: 'to', csatCesDays: 30, npsDays: 90, samplePct: 50 },
    { product: 'ev', csatCesDays: 30, npsDays: 90, samplePct: 50 },
    { product: 'wl', csatCesDays: 30, npsDays: 90, samplePct: 100 },
  ],
  priorities: [
    'recovery_resurvey',
    'nps_milestone',
    'deposit_moveout',
    'owner_agreement',
    'maintenance_repair',
    'lease_renewal',
    'move_in',
    'tour_end',
    'call_survey',
    'amc_visit',
    'digital_step',
    'silence_why',
    'brand_nps',
  ],
}

/** Problems that stop the policy from being saved. */
export function validatePolicy(p: ContactPolicy): string[] {
  const out: string[] = []
  if (!(p.maxInvites >= 1 && p.maxInvites <= 20)) out.push('maxInvites')
  if (!(p.windowDays >= 7 && p.windowDays <= 365)) out.push('windowDays')
  if (!(p.minGapDays >= 0 && p.minGapDays <= p.windowDays)) out.push('minGapDays')
  if (!(p.brandNpsDays >= 30 && p.brandNpsDays <= 730)) out.push('brandNpsDays')
  if (!(p.queueDays >= 0 && p.queueDays <= 14)) out.push('queueDays')
  if (!(p.lateEventHours >= 1 && p.lateEventHours <= 168)) out.push('lateEventHours')
  for (const r of p.products) {
    if (!(r.csatCesDays >= 1 && r.csatCesDays <= 365) || !(r.npsDays >= 30 && r.npsDays <= 365) || !(r.samplePct >= 1 && r.samplePct <= 100))
      out.push(`product:${r.product}`)
  }
  if (new Set(p.priorities).size !== Object.keys(MOMENTS).length) out.push('priorities')
  return out
}

const KEY = 'psicx.contactPolicy'
/** 29 Nov: with the backend on, the policy is the server's (GET/PUT /surveys/contact-policy, a version per save). */
export interface ServerPolicy {
  policy: ContactPolicy
  version: number
  updatedBy?: string | null
  updatedAt?: string | null
}
let version = 0
function fromServer(v: ServerPolicy | null): ContactPolicy {
  if (!v) return DEFAULT_POLICY
  version = v.version
  return { ...DEFAULT_POLICY, ...v.policy, updatedBy: v.updatedBy ?? undefined, updatedAt: v.updatedAt ?? undefined }
}
/** The policy as the screens hold it, from GET /surveys/contact-policy (checked by the API contract test). */
export const policyFromServer = fromServer
function read(): ContactPolicy {
  if (apiEnabled) return fromServer(boot.contactPolicy as ServerPolicy | null)
  try {
    const raw = localStorage.getItem(KEY)
    if (raw) return { ...DEFAULT_POLICY, ...(JSON.parse(raw) as Partial<ContactPolicy>) }
  } catch {
    /* storage unavailable */
  }
  return DEFAULT_POLICY
}
let policy = read()
const listeners = new Set<() => void>()
export function useContactPolicy(): ContactPolicy {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l)
      return () => listeners.delete(l)
    },
    () => policy,
    () => policy,
  )
}
export function getContactPolicy(): ContactPolicy {
  return policy
}
export function saveContactPolicy(next: ContactPolicy) {
  policy = next
  if (apiEnabled) {
    listeners.forEach((l) => l())
    const { updatedAt: _a, updatedBy: _b, ...body } = next
    void api
      .put<ServerPolicy>('/surveys/contact-policy', { policy: body, expectedVersion: version })
      .then((v) => {
        policy = fromServer(v)
        listeners.forEach((l) => l())
      })
      .catch(async (e: Error) => {
        window.dispatchEvent(new CustomEvent(SYNC_ERROR_EVENT, { detail: { name: 'survey contact rules', message: e.message } }))
        policy = fromServer(await api.get<ServerPolicy>('/surveys/contact-policy').catch(() => null))
        listeners.forEach((l) => l())
      })
    return
  }
  try {
    localStorage.setItem(KEY, JSON.stringify(next))
  } catch {
    /* ignore */
  }
  listeners.forEach((l) => l())
}
