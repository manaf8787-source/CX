import { describe, expect, it } from 'vitest'
import { personaOf } from './employeePersona'

describe('employee persona', () => {
  it('follows the rule order', () => {
    expect(personaOf({ results: null, skills: 120, trend: 20 })).toBe('no_data')
    expect(personaOf({ results: 95, skills: 105, trend: -20 })).toBe('star')
    expect(personaOf({ results: 60, skills: 80, trend: 15 })).toBe('support')
    expect(personaOf({ results: 75, skills: 90, trend: 10 })).toBe('rising')
    expect(personaOf({ results: 85, skills: 90, trend: -9 })).toBe('slipping')
    expect(personaOf({ results: 93, skills: 85, trend: 0 })).toBe('numbers')
    expect(personaOf({ results: 72, skills: 110, trend: 0 })).toBe('relationship')
    expect(personaOf({ results: 84, skills: 95, trend: 2 })).toBe('steady')
    // backend: no skills counts as below target for "needs support"
    expect(personaOf({ results: 60, skills: null, trend: 0 })).toBe('support')
    expect(personaOf({ results: 92, skills: null, trend: 0 })).toBe('star')
    // thresholds are adjustable
    expect(personaOf({ results: 86, skills: 105, trend: 0 }, { high: 85, low: 70, gap: 80, trend: 8, skills: 100 })).toBe('star')
  })
})
