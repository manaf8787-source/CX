// @vitest-environment jsdom
// 29 Nov: the close-the-loop call list on the server: a "no answer" and an interview from the CX team, kept for the next person, and
// the environment manager reads only their own rows and cannot call. Skipped unless PSICX_API=1. Run the seed first.
import { describe, expect, it, vi } from 'vitest'
import { renderHook } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactNode } from 'react'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const col = await import('./collections')
  await col.hydrateFromApi()
  const store = await import('../services/mockStore')
  await store.latency(0)
  const q = await import('../services/queries')
  const q40 = await import('../services/queriesV40')
  const qc = new QueryClient()
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>
  const { api } = await import('./client')
  return { auth, mock: store.mock, q, q40, wrapper, api }
}

run('close the loop on the server', () => {
  it('records a no answer and an interview', async () => {
    let s = await as('cx.team@psi.sample')
    const dncr = new Set(s.mock.MOCK_PERSONS.filter((p) => p.consent?.dncr).map((p) => p.id))
    const open = s.mock.MOCK_DETRACTOR_CALL_ITEMS.filter((d) => d.status !== 'done' && d.channel === 'human' && !dncr.has(d.personId))
    expect(open.length).toBeGreaterThan(0)
    const a = open[0]
    const b = a
    // 30 Nov: nobody calls a row that is not given to them; the team member takes it first
    await expect(s.api.post(`/close-the-loop/${a.id}/no-answer`, {})).rejects.toMatchObject({ status: 403 })
    const { assignCall } = await import('../data/callAssignments')
    await assignCall(a.id, 'u-cxteam', 'u-cxteam')
    const na = renderHook(() => s.q40.useRecordNoAnswer(), { wrapper: s.wrapper })
    const before = a.attempts
    await na.result.current.mutateAsync({ id: a.id })
    const iv = renderHook(() => s.q.useRecordInterview(), { wrapper: s.wrapper })
    await iv.result.current.mutateAsync({ id: b.id, reasonCode: 'slow_or_no_reply', outcome: 'reached', notes: 'Waited three weeks' })
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    const a2 = s.mock.MOCK_DETRACTOR_CALL_ITEMS.find((d) => d.id === a.id)!
    const b2 = s.mock.MOCK_DETRACTOR_CALL_ITEMS.find((d) => d.id === b.id)!
    expect(a2.attempts).toBe(before + 1) // the interview keeps the attempts already made
    expect([b2.status, b2.outcome, b2.notes]).toEqual(['done', 'reached', 'Waited three weeks'])
    // 30 Nov: the server wrote the interview on the person's timeline
    const line = s.mock.MOCK_INTERACTIONS.find((i) => i.sourceRef === `close-the-loop-${b.id}`)
    expect([line?.personKey, line?.channel, line?.outcome]).toEqual([b.personId, 'call', 'Slow or no reply · Reached'])
    await s.auth.signOutOfApi()

    s = await as('env.manager@psi.sample')
    expect(s.mock.MOCK_DETRACTOR_CALL_ITEMS.every((d) => d.envId === 'dub')).toBe(true)
    await expect(s.api.post(`/close-the-loop/${a.id}/no-answer`, {})).rejects.toMatchObject({ status: 403 })
    await s.auth.signOutOfApi()
  })

  it('the manager gives rows out and moves them; nobody else calls them', async () => {
    let s = await as('cx.manager@psi.sample')
    const dncr = new Set(s.mock.MOCK_PERSONS.filter((p) => p.consent?.dncr).map((p) => p.id))
    const c = s.mock.MOCK_DETRACTOR_CALL_ITEMS.find((d) => d.status !== 'done' && !d.outcome && !dncr.has(d.personId) && !d.assignment)
    expect(c).toBeDefined()
    const id = c!.id
    let ca = await import('../data/callAssignments')
    await expect(ca.assignCall(id, 'u-cxmgr', 'u-cxmgr')).rejects.toMatchObject({ status: 400 }) // only CX team members
    await ca.assignCall(id, 'u-cxteam', 'u-cxmgr', { note: 'Prefers Arabic' })
    await expect(s.api.post(`/close-the-loop/${id}/no-answer`, {})).rejects.toMatchObject({ status: 403 }) // the manager does not call
    await s.auth.signOutOfApi()

    s = await as('cx.team@psi.sample')
    const c2 = s.mock.MOCK_DETRACTOR_CALL_ITEMS.find((x) => x.id === id)!
    expect([c2.assignment?.userId, c2.assignment?.byUserId, c2.assignment?.note]).toEqual(['u-cxteam', 'u-cxmgr', 'Prefers Arabic'])
    const na = renderHook(() => s.q40.useRecordNoAnswer(), { wrapper: s.wrapper })
    await na.result.current.mutateAsync({ id })
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    ca = await import('../data/callAssignments')
    await ca.assignCall(id, 'u-cxteam', 'u-cxmgr', { askedAgain: true })
    expect(s.mock.MOCK_DETRACTOR_CALL_ITEMS.find((x) => x.id === id)?.assignment?.askedAgain).toBe(true)
    await ca.moveCalls([id], ['u-cxteam2'], 'u-cxmgr', 'manual')
    const moved = s.mock.MOCK_DETRACTOR_CALL_ITEMS.find((x) => x.id === id)!.assignment!
    expect([moved.userId, moved.movedFrom, moved.movedReason, moved.askedAgain]).toEqual(['u-cxteam2', 'u-cxteam', 'manual', true])
    await s.auth.signOutOfApi()

    s = await as('cx.team@psi.sample')
    await expect(s.api.post(`/close-the-loop/${id}/no-answer`, {})).rejects.toMatchObject({ status: 403 }) // given to someone else now
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    ca = await import('../data/callAssignments')
    await ca.unassignCall(id)
    expect(s.mock.MOCK_DETRACTOR_CALL_ITEMS.find((x) => x.id === id)?.assignment).toBeUndefined()
    await s.auth.signOutOfApi()
  })
})
