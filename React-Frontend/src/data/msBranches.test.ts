import { describe, expect, it } from 'vitest'
import { DEFAULT_BRANCHES, needsBranch, validateBranch, validateVisitPlace } from './msBranches'

describe('mystery shopper visit place (30 Nov)', () => {
  it('in-person channels need a branch', () => {
    expect(needsBranch('branch')).toBe(true)
    expect(needsBranch('viewing')).toBe(true)
    expect(needsBranch('phone')).toBe(false)
    expect(needsBranch(undefined)).toBe(false)
  })
  it('environment and product are always required', () => {
    expect(validateVisitPlace({ channel: 'phone' }, DEFAULT_BRANCHES)).toEqual(['env', 'product'])
    expect(validateVisitPlace({ envId: 'dub', product: 're', channel: 'phone' }, DEFAULT_BRANCHES)).toEqual([])
  })
  it('a branch visit needs a branch in the same environment', () => {
    expect(validateVisitPlace({ envId: 'auh', product: 're', channel: 'branch' }, DEFAULT_BRANCHES)).toEqual(['branch'])
    expect(validateVisitPlace({ envId: 'auh', product: 're', channel: 'branch', branchId: 'br-dub-marina' }, DEFAULT_BRANCHES)).toEqual(['branch_env'])
    expect(validateVisitPlace({ envId: 'auh', product: 're', channel: 'branch', branchId: 'br-auh-reem' }, DEFAULT_BRANCHES)).toEqual([])
  })
  it('validates a new branch', () => {
    expect(validateBranch({ envId: 'dub', name: { en: '', ar: ' ' } }, DEFAULT_BRANCHES)).toContain('name')
    expect(validateBranch({ envId: 'dub', name: { en: 'Dubai Marina gallery', ar: '' } }, DEFAULT_BRANCHES)).toContain('duplicate')
    expect(validateBranch({ envId: 'auh', name: { en: 'Dubai Marina gallery', ar: '' } }, DEFAULT_BRANCHES)).toEqual([])
  })
})
