import { describe, expect, it } from 'vitest'
import { SEED_SURVEYS, audienceOf, canAnswer, validateSurvey } from './hrSurveys'

describe('HR employee surveys', () => {
  it('one answer per employee', () => {
    const r = [{ surveyId: 's1', employeeRef: 'E-1001', submittedAt: '2026-11-29', channel: 'odoo_links' as const, answers: {} }]
    expect(canAnswer('s1', 'E-1001', r)).toBe(false)
    expect(canAnswer('s1', 'E-1002', r)).toBe(true)
    expect(canAnswer('s2', 'E-1001', r)).toBe(true)
  })
  it('audience filters', () => {
    const all = audienceOf({ envs: [], departments: [], jobs: [], customerFacing: 'all', minTenureDays: 0 })
    const cf = audienceOf({ envs: [], departments: [], jobs: [], customerFacing: 'yes', minTenureDays: 0 })
    expect(cf.length).toBeGreaterThan(0)
    expect(cf.length).toBeLessThan(all.length)
  })
  it('validates', () => {
    expect(validateSurvey(SEED_SURVEYS[0])).toEqual([])
    expect(validateSurvey({ ...SEED_SURVEYS[0], channels: [], questions: [] })).toEqual(expect.arrayContaining(['channels', 'questions']))
    const bad = { ...SEED_SURVEYS[0], questions: [{ ...SEED_SURVEYS[0].questions[2] }, ...SEED_SURVEYS[0].questions] }
    expect(validateSurvey(bad)).toContain('condition')
  })
})

describe('employee sample data', () => {
  it('every employee has a name, email and phone', async () => {
    const { EMPLOYEES } = await import('./hrPeople')
    expect(EMPLOYEES.every((e) => e.name?.en && e.email && e.phone)).toBe(true)
  })
})
