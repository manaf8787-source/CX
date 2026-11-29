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
    await s.auth.signOutOfApi()

    s = await as('env.manager@psi.sample')
    expect(s.mock.MOCK_DETRACTOR_CALL_ITEMS.every((d) => d.envId === 'dub')).toBe(true)
    await expect(s.api.post(`/close-the-loop/${a.id}/no-answer`, {})).rejects.toMatchObject({ status: 403 })
    await s.auth.signOutOfApi()
  })
})
