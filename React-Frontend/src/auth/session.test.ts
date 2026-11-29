import { describe, expect, it, vi } from 'vitest'
import { readSession, writeSession, type Session } from './session'

// 19 Nov: the session names who signed in (user id and email from the user directory); the role is never kept here.
const S: Session = { userId: 'u-cx-manager', email: 'cx.manager@psi.sample', displayName: 'Sample', signedInAt: '2026-11-17T10:00:00Z' }

describe('sample sign-in session', () => {
  it('round-trips through localStorage and stores no password', () => {
    writeSession(S)
    const raw = localStorage.getItem('psicx.session') ?? ''
    expect(raw).not.toMatch(/pass/i)
    expect(readSession()).toEqual(S)
  })
  it('sign-out clears it', () => {
    writeSession({ ...S, displayName: null })
    writeSession(null)
    expect(readSession()).toBeNull()
  })
  it('ignores corrupt or incomplete data, and a session from before the user directory', () => {
    localStorage.setItem('psicx.session', '{not json')
    expect(readSession()).toBeNull()
    localStorage.setItem('psicx.session', JSON.stringify({ displayName: 'x' }))
    expect(readSession()).toBeNull()
    // no user id or email: signed in before 19 Nov, signs in again
    localStorage.setItem('psicx.session', JSON.stringify({ displayName: 'x', signedInAt: 'now' }))
    expect(readSession()).toBeNull()
    localStorage.setItem('psicx.session', JSON.stringify({ userId: 'u-1', email: 'a@psi.sample', displayName: 5, signedInAt: 'now' }))
    expect(readSession()).toEqual({ userId: 'u-1', email: 'a@psi.sample', displayName: null, signedInAt: 'now' })
  })
  it('survives storage being unavailable', () => {
    const spy = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked')
    })
    expect(readSession()).toBeNull()
    spy.mockRestore()
    const set = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked')
    })
    expect(() => writeSession({ ...S, displayName: null, signedInAt: 'x' })).not.toThrow()
    set.mockRestore()
  })
})
