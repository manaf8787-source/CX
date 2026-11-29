import { describe, expect, it } from 'vitest'
import { DEFAULT_POLICY, validatePolicy } from '../data/contactPolicy'
import { decide, pickWinner, type PastInvite } from './contactPolicy'

const DAY = 86_400_000
const now = Date.parse('2026-11-29T08:00:00Z')
const p = DEFAULT_POLICY
const inv = (daysAgo: number, product: PastInvite['product'], instrument: PastInvite['instrument'] = 'csat_ces', kind?: PastInvite['kind']): PastInvite => ({
  at: now - daysAgo * DAY,
  product,
  instrument,
  moment: 'maintenance_repair',
  kind,
})

describe('survey contact policy', () => {
  it('lets a customer of several products be asked by each of them', () => {
    const h = [inv(25, 're'), inv(17, 'pm'), inv(9, 'cl')]
    expect(decide(p, { product: 'to', instrument: 'csat_ces', moment: 'tour_end' }, h, now)).toEqual({ send: true })
  })
  it('stops at the global cap', () => {
    const h = [inv(28, 're'), inv(20, 'pm'), inv(13, 'cl'), inv(8, 'af')]
    expect(decide(p, { product: 'wl', instrument: 'csat_ces', moment: 'digital_step' }, h, now)).toEqual({ send: false, reason: 'global_cap' })
  })
  it('keeps the minimum gap', () => {
    expect(decide(p, { product: 'to', instrument: 'csat_ces', moment: 'tour_end' }, [inv(3, 're')], now)).toEqual({ send: false, reason: 'min_gap' })
  })
  it('caps the same product and instrument', () => {
    expect(decide(p, { product: 'pm', instrument: 'csat_ces', moment: 'maintenance_repair' }, [inv(20, 'pm')], now)).toEqual({
      send: false,
      reason: 'product_cap',
    })
    expect(decide(p, { product: 'pm', instrument: 'nps', moment: 'lease_renewal' }, [inv(20, 'pm')], now)).toEqual({ send: true })
  })
  it('does not count reminders and in-app ratings', () => {
    const h = [inv(2, 're', 'csat_ces', 'reminder'), inv(1, 'to', 'csat_ces', 'in_app')]
    expect(decide(p, { product: 'pm', instrument: 'csat_ces', moment: 'maintenance_repair' }, h, now)).toEqual({ send: true })
  })
  it('always allows the re-survey after a closed complaint once', () => {
    const h = [inv(28, 're'), inv(20, 'pm'), inv(13, 'cl'), inv(1, 'af')]
    expect(decide(p, { product: 'pm', instrument: 'csat_ces', moment: 'recovery_resurvey' }, h, now)).toEqual({ send: true })
  })
  it('samples', () => {
    expect(decide(p, { product: 'to', instrument: 'csat_ces', moment: 'tour_end', sampleRoll: 0.7 }, [], now)).toEqual({ send: false, reason: 'sampled_out' })
  })
  it('picks the highest priority', () => {
    expect(pickWinner(p, [{ moment: 'tour_end' as const }, { moment: 'deposit_moveout' as const }])?.moment).toBe('deposit_moveout')
  })
  it('validates', () => {
    expect(validatePolicy(p)).toEqual([])
    expect(validatePolicy({ ...p, minGapDays: 40 })).toContain('minGapDays')
  })
})
