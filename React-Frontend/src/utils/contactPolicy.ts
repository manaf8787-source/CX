import type { ContactPolicy, MomentId, PolicyProduct } from '../data/contactPolicy'

/**
 * The send decision for one survey invitation (29 Nov). Checked at send time, in this order:
 *   1. the re-survey after a closed complaint goes once, whatever the caps (when the policy says so);
 *   2. sampling for the product;
 *   3. global cap: invitations in the rolling window (exempt ones not counted);
 *   4. minimum gap since the last counted invitation;
 *   5. per product and instrument: CSAT/CES days, NPS days; brand NPS days.
 * When several candidates for the same person are due at once, `pickWinner` keeps the highest priority; the others wait in the
 * queue (`queueDays`) and are dropped after that.
 */
export type Instrument = 'csat_ces' | 'nps'
export interface PastInvite {
  at: number
  product: PolicyProduct
  instrument: Instrument
  moment: MomentId
  /** Reminder or a one-tap in-app rating: not counted when the policy exempts it. */
  kind?: 'invite' | 'reminder' | 'in_app'
}
export interface Candidate {
  product: PolicyProduct
  instrument: Instrument
  moment: MomentId
  kind?: 'invite' | 'in_app'
  /** 0..1, decides sampling (hash of the event id in the backend). */
  sampleRoll?: number
}
export type Decision = { send: true } | { send: false; reason: 'sampled_out' | 'global_cap' | 'min_gap' | 'product_cap' | 'brand_nps_cap' }

const DAY = 86_400_000

export function counts(p: ContactPolicy, i: PastInvite): boolean {
  if (i.kind === 'reminder' && p.exemptReminders) return false
  if (i.kind === 'in_app' && p.exemptInApp) return false
  return true
}

export function decide(p: ContactPolicy, c: Candidate, history: PastInvite[], now: number): Decision {
  if (c.moment === 'recovery_resurvey' && p.recoveryAlwaysOnce) return { send: true }
  const rule = p.products.find((r) => r.product === c.product)
  if (rule && c.sampleRoll !== undefined && c.sampleRoll * 100 >= rule.samplePct) return { send: false, reason: 'sampled_out' }
  const exemptNow = c.kind === 'in_app' && p.exemptInApp
  const counted = history.filter((h) => counts(p, h))
  if (!exemptNow) {
    const inWindow = counted.filter((h) => h.at > now - p.windowDays * DAY)
    if (inWindow.length >= p.maxInvites) return { send: false, reason: 'global_cap' }
    const last = Math.max(-Infinity, ...counted.map((h) => h.at))
    if (now - last < p.minGapDays * DAY) return { send: false, reason: 'min_gap' }
  }
  if (c.moment === 'brand_nps') {
    if (history.some((h) => h.moment === 'brand_nps' && h.at > now - p.brandNpsDays * DAY)) return { send: false, reason: 'brand_nps_cap' }
    return { send: true }
  }
  if (rule) {
    const days = c.instrument === 'nps' ? rule.npsDays : rule.csatCesDays
    const same = history.some((h) => h.product === c.product && h.instrument === c.instrument && h.moment !== 'recovery_resurvey' && h.at > now - days * DAY)
    if (same) return { send: false, reason: 'product_cap' }
  }
  return { send: true }
}

/** Of several candidates due at the same time for one person, the highest priority (lowest index). */
export function pickWinner<T extends { moment: MomentId }>(p: ContactPolicy, candidates: T[]): T | undefined {
  return [...candidates].sort((a, b) => p.priorities.indexOf(a.moment) - p.priorities.indexOf(b.moment))[0]
}
