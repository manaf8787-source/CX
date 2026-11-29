import { describe, expect, it } from 'vitest'
import { evaluate, summarizeRule, validateRule, workingMs } from './hrSla'
import type { SlaRecord, SlaRule } from '../data/hrSla'

const H = 3_600_000
const rule: SlaRule = {
  id: 'r',
  name: { en: 'Test', ar: 'اختبار' },
  area: 'requests',
  startEvent: 'submitted',
  endEvent: 'closed',
  target: 2,
  unit: 'working_days',
  warnPct: 50,
  envs: [],
  requestTypes: [],
  active: true,
}
// Thursday 26 Nov 2026 08:00 Gulf = 04:00Z
const thu = Date.parse('2026-11-26T04:00:00Z')
const rec = (events: Record<string, number>, envId: SlaRecord['envId'] = 'dub'): SlaRecord => ({
  id: 'x',
  area: 'requests',
  envId,
  events: Object.fromEntries(Object.entries(events).map(([k, v]) => [k, new Date(v).toISOString()])),
})

describe('hr SLA engine', () => {
  it('skips the weekend', () => {
    // Thursday 08:00 to Monday 08:00 = Thu 16h + Fri 24h + Mon 8h = 48h
    expect(workingMs(thu, thu + 4 * 24 * H) / H).toBe(48)
  })
  it('met, breached, at risk, overdue', () => {
    expect(evaluate(rule, rec({ submitted: thu, closed: thu + 24 * H }), thu)?.status).toBe('met')
    expect(evaluate(rule, rec({ submitted: thu, closed: thu + 5 * 24 * H }), thu)?.status).toBe('breached')
    expect(evaluate(rule, rec({ submitted: thu }), thu + 4 * 24 * H)?.status).toBe('at_risk')
    expect(evaluate(rule, rec({ submitted: thu }), thu + 6 * 24 * H)?.status).toBe('overdue')
    expect(evaluate(rule, rec({}), thu)).toBeNull()
  })
  it('filters by environment and gives compliance', () => {
    const s = summarizeRule(
      rule,
      [rec({ submitted: thu, closed: thu + H }, 'dub'), rec({ submitted: thu, closed: thu + 6 * 24 * H }, 'auh')],
      thu + 7 * 24 * H,
      { env: 'dub', since: 0 },
    )
    expect(s.rows).toHaveLength(1)
    expect(s.compliance).toBe(100)
  })
  it('validates', () => {
    expect(validateRule({ ...rule, endEvent: 'submitted', target: 0 })).toEqual(['events', 'target'])
  })
})

describe('cancelled records', () => {
  it('are not measured', () => {
    const r: SlaRecord = { id: 'c', area: 'requests', envId: 'dub', events: { submitted: '2026-11-02T04:00:00Z', cancelled: '2026-11-03T04:00:00Z' } }
    expect(evaluate(rule, r, Date.parse('2026-11-29T04:00:00Z'))).toBeNull()
  })
})
