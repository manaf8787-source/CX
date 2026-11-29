import type { EnvId } from '../types'
import type { SlaRecord, SlaRule } from '../data/hrSla'

/**
 * The SLA engine (29 Nov, owner): for every active rule, read each Odoo record's start and end events and decide by itself whether it
 * met the target, breached it, or is still running (on track, at risk past the amber line, or already overdue). No developer per rule:
 * a new rule set in the portal is evaluated the same way. Time counts the working days set in Settings,
 * Rules (default Monday to Friday) and skips the holidays listed there.
 */
export type SlaStatus = 'met' | 'breached' | 'on_track' | 'at_risk' | 'overdue'

const DAY = 86_400_000
const HOUR = 3_600_000

/** The working calendar from Settings, Rules (backend: the rules setting): working weekdays (0 = Sunday) and holidays 'YYYY-MM-DD'. */
export interface SlaCalendar {
  days: readonly number[]
  holidays?: readonly string[]
}
export const MON_FRI_CAL: SlaCalendar = { days: [1, 2, 3, 4, 5], holidays: [] }

/** Milliseconds between two instants that fall on working days (Gulf time, UTC+4). */
export function workingMs(fromMs: number, toMs: number, cal: SlaCalendar = MON_FRI_CAL): number {
  const isOff = (d: Date) => !cal.days.includes(d.getUTCDay()) || (cal.holidays ?? []).includes(d.toISOString().slice(0, 10))
  if (toMs <= fromMs) return 0
  const OFF = 4 * HOUR
  let t = fromMs + OFF
  const end = toMs + OFF
  let total = 0
  while (t < end) {
    const d = new Date(t)
    const next = Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate()) + DAY
    const stop = Math.min(next, end)
    if (!isOff(d)) total += stop - t
    t = stop
  }
  return total
}

/** Elapsed time in the rule's unit: working days or hours (hours also skip the weekend). */
export function elapsed(rule: Pick<SlaRule, 'unit'>, fromMs: number, toMs: number, cal: SlaCalendar = MON_FRI_CAL): number {
  const ms = workingMs(fromMs, toMs, cal)
  return rule.unit === 'hours' ? ms / HOUR : ms / DAY
}

export interface SlaRow {
  record: SlaRecord
  status: SlaStatus
  /** In the rule's unit. */
  value: number
}

export function ruleApplies(rule: SlaRule, r: SlaRecord): boolean {
  if (r.area !== rule.area) return false
  if (rule.envs.length && !rule.envs.includes(r.envId)) return false
  if (rule.area === 'requests' && rule.requestTypes.length && !rule.requestTypes.includes(r.type ?? '')) return false
  return true
}

/** One record against one rule. `null` when the clock has not started (no start event). */
export function evaluate(rule: SlaRule, r: SlaRecord, now: number, cal: SlaCalendar = MON_FRI_CAL): SlaRow | null {
  const start = r.events[rule.startEvent]
  if (!start) return null
  const end = r.events[rule.endEvent]
  // refused, withdrawn or cancelled before the end: not measured
  if (!end && r.events.cancelled) return null
  const value = elapsed(rule, Date.parse(start), end ? Date.parse(end) : now, cal)
  let status: SlaStatus
  if (end) status = value <= rule.target ? 'met' : 'breached'
  else if (value > rule.target) status = 'overdue'
  else if (value >= (rule.target * rule.warnPct) / 100) status = 'at_risk'
  else status = 'on_track'
  return { record: r, status, value }
}

export interface SlaSummary {
  rule: SlaRule
  rows: SlaRow[]
  met: number
  breached: number
  onTrack: number
  atRisk: number
  overdue: number
  /** Met ÷ (met + breached), %. null with no closed records. */
  compliance: number | null
  /** Median of the closed records, in the rule's unit. */
  median: number | null
}

/**
 * Every record the rule applies to, in the environment and period chosen. A closed record counts in the period it closed; an open
 * one always counts (it is live work).
 */
export function summarizeRule(rule: SlaRule, records: SlaRecord[], now: number, opts: { env: EnvId | 'all'; since: number; cal?: SlaCalendar }): SlaSummary {
  const rows: SlaRow[] = []
  for (const r of records) {
    if (opts.env !== 'all' && r.envId !== opts.env) continue
    if (!ruleApplies(rule, r)) continue
    const row = evaluate(rule, r, now, opts.cal)
    if (!row) continue
    const end = r.events[rule.endEvent]
    if (end && Date.parse(end) < opts.since) continue
    rows.push(row)
  }
  const count = (s: SlaStatus) => rows.filter((x) => x.status === s).length
  const met = count('met')
  const breached = count('breached')
  const closed = rows
    .filter((x) => x.status === 'met' || x.status === 'breached')
    .map((x) => x.value)
    .sort((a, b) => a - b)
  const median = closed.length ? (closed.length % 2 ? closed[(closed.length - 1) / 2] : (closed[closed.length / 2 - 1] + closed[closed.length / 2]) / 2) : null
  return {
    rule,
    rows,
    met,
    breached,
    onTrack: count('on_track'),
    atRisk: count('at_risk'),
    overdue: count('overdue'),
    compliance: met + breached ? Math.round((met / (met + breached)) * 100) : null,
    median,
  }
}

/** Problems that stop a rule from being saved. */
export function validateRule(rule: SlaRule): string[] {
  const out: string[] = []
  if (!rule.name.en.trim()) out.push('name')
  if (rule.startEvent === rule.endEvent) out.push('events')
  if (!(rule.target > 0)) out.push('target')
  if (!(rule.warnPct >= 1 && rule.warnPct <= 100)) out.push('warn')
  return out
}
